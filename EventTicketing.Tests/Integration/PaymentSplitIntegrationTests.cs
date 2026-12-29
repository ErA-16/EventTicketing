using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using EventTicketing.Application.Common;
using EventTicketing.Application.DTOs;
using EventTicketing.Domain.Entities;
using EventTicketing.Domain.Enums;
using EventTicketing.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace EventTicketing.Tests.Integration
{
    public sealed class PaymentSplitIntegrationTests
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            Converters = { new JsonStringEnumConverter() }
        };

        private readonly HttpClient _client;

        public PaymentSplitIntegrationTests(ApiFixture fixture)
        {
            _client = fixture.Client;
        }

        private async Task<Event> CreateEventAsync(
            TestSession organizer,
            string title,
            TicketTypeSpec[] tiers)
        {
            return await TestData.CreateEventAsync(
                Guid.Parse(organizer.UserId),
                title,
                EventStatus.Published,
                startsAt: DateTime.UtcNow.AddDays(5),
                ticketTypes: tiers,
                cancellationToken: TestContext.Current.CancellationToken);
        }

        private static TicketType Tier(Event eventEntity, string? name = null)
        {
            return name is null
                ? eventEntity.TicketTypes.First()
                : eventEntity.TicketTypes.Single(item => item.Name == name);
        }

        private async Task FundAsync(TestSession attendee, decimal amount)
        {
            var response = await AuthHelper.SendJsonAsync(
                _client,
                HttpMethod.Post,
                "/api/v1/wallet/fund",
                new { amount },
                attendee.AccessToken);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        private async Task<ReservationResponse> ReserveAsync(
            TestSession attendee,
            Event eventEntity,
            TicketType tier)
        {
            var response = await AuthHelper.SendJsonAsync(
                _client,
                HttpMethod.Post,
                $"/api/v1/events/{eventEntity.Id}/reservations",
                new { ticketTypeId = tier.Id },
                attendee.AccessToken);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<ReservationResponse>(
                JsonOptions,
                TestContext.Current.CancellationToken))!;
        }

        private async Task<HttpResponseMessage> PayAsync(Guid reservationId, string token, string key)
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Post,
                $"/api/v1/reservations/{reservationId}/payment");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Headers.Add("X-Forwarded-For", TestRun.NextIp());
            request.Headers.TryAddWithoutValidation("Idempotency-Key", key);
            return await _client.SendAsync(request, TestContext.Current.CancellationToken);
        }

        private async Task<HttpResponseMessage> BuyNowAsync(
            Guid eventId,
            Guid ticketTypeId,
            string token,
            string key)
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Post,
                $"/api/v1/events/{eventId}/purchase");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Headers.Add("X-Forwarded-For", TestRun.NextIp());
            request.Headers.TryAddWithoutValidation("Idempotency-Key", key);
            request.Content = JsonContent.Create(new { ticketTypeId });
            return await _client.SendAsync(request, TestContext.Current.CancellationToken);
        }

        private static async Task<PaymentResponse> ReadPaymentAsync(HttpResponseMessage response)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<PaymentResponse>(
                JsonOptions,
                TestContext.Current.CancellationToken))!;
        }

        private static async Task<decimal> GetWalletBalanceOrZeroAsync(Guid userId)
        {
            await using var db = TestDatabase.CreateDbContext();
            return await db.Wallets
                .AsNoTracking()
                .Where(wallet => wallet.UserId == userId)
                .Select(wallet => (decimal?)wallet.Balance)
                .SingleOrDefaultAsync(TestContext.Current.CancellationToken) ?? 0m;
        }

        private static async Task<decimal> GetCurrentRateAsync()
        {
            await using var db = TestDatabase.CreateDbContext();
            return await db.PlatformSettings.AsNoTracking()
                .Where(settings => settings.Id == PlatformSettings.SingletonId)
                .Select(settings => settings.CommissionPercent)
                .SingleAsync(TestContext.Current.CancellationToken);
        }

        private static async Task<Guid> GetMainAdminIdAsync()
        {
            await using var db = TestDatabase.CreateDbContext();
            return await db.Users.AsNoTracking()
                .Where(user => user.IsMainAdmin)
                .Select(user => user.Id)
                .SingleAsync(TestContext.Current.CancellationToken);
        }

        private static async Task SetCommissionRateAsync(decimal percent)
        {
            await using var db = TestDatabase.CreateDbContext();
            await db.PlatformSettings
                .Where(settings => settings.Id == PlatformSettings.SingletonId)
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(settings => settings.CommissionPercent, percent),
                    TestContext.Current.CancellationToken);
        }

        private static async Task<decimal> GetCommissionSumAsync(Guid mainAdminId)
        {
            await using var db = TestDatabase.CreateDbContext();
            return await db.WalletTransactions.AsNoTracking()
                .Where(item => item.UserId == mainAdminId && item.Type == WalletTransactionType.PlatformCommission)
                .SumAsync(item => (decimal?)item.Amount, TestContext.Current.CancellationToken) ?? 0m;
        }

        [Fact]
        public async Task PaidTicket_SplitsPriceCreditsBothWalletsAndReplaysWithoutRecrediting()
        {
            var cancellationToken = TestContext.Current.CancellationToken;
            var rate = await GetCurrentRateAsync();
            var mainAdminId = await GetMainAdminIdAsync();
            var mainAdminBefore = await GetWalletBalanceOrZeroAsync(mainAdminId);

            var organizer = await AuthHelper.RegisterOrganizerAsync(_client);
            var attendee = await AuthHelper.RegisterAttendeeAsync(_client);
            var eventEntity = await CreateEventAsync(
                organizer,
                TestRun.NewTitle("split-basic"),
                new[] { new TicketTypeSpec("General", 100m, 2, SalesOpenAt: DateTime.UtcNow.AddHours(-1)) });
            var tier = Tier(eventEntity);

            await FundAsync(attendee, 500m);
            var reservation = await ReserveAsync(attendee, eventEntity, tier);
            var payment = await ReadPaymentAsync(await PayAsync(
                reservation.Id,
                attendee.AccessToken,
                TestRun.Prefix + "split-key-1"));

            var (expectedCommission, expectedNet) = CommissionRules.Split(100m, rate);
            var organizerId = Guid.Parse(organizer.UserId);
            Assert.Equal(400m, await GetWalletBalanceOrZeroAsync(Guid.Parse(attendee.UserId)));
            Assert.Equal(expectedNet, await GetWalletBalanceOrZeroAsync(organizerId));
            Assert.Equal(mainAdminBefore + expectedCommission, await GetWalletBalanceOrZeroAsync(mainAdminId));

            await using (var db = TestDatabase.CreateDbContext())
            {
                var rows = await db.WalletTransactions.AsNoTracking()
                    .Where(item => item.Reference == payment.Code)
                    .ToListAsync(cancellationToken);
                Assert.Equal(3, rows.Count);
                Assert.Equal(0m, rows.Sum(item => item.Amount));
                Assert.Contains(rows, item =>
                    item.UserId == Guid.Parse(attendee.UserId)
                    && item.Type == WalletTransactionType.Purchase
                    && item.Amount == -100m);
                Assert.Contains(rows, item =>
                    item.UserId == organizerId
                    && item.Type == WalletTransactionType.TicketSale
                    && item.Amount == expectedNet);
                Assert.Contains(rows, item =>
                    item.UserId == mainAdminId
                    && item.Type == WalletTransactionType.PlatformCommission
                    && item.Amount == expectedCommission);
            }

            var organizerGet = await AuthHelper.GetAsync(_client, "/api/v1/wallet", organizer.AccessToken);
            Assert.Equal(HttpStatusCode.OK, organizerGet.StatusCode);
            var organizerWallet = await organizerGet.Content.ReadFromJsonAsync<WalletResponse>(
                JsonOptions,
                cancellationToken);
            Assert.Equal(expectedNet, organizerWallet!.Balance);
            Assert.Contains(organizerWallet.Transactions, item =>
                item.Type == WalletTransactionType.TicketSale
                && item.Reference == payment.Code
                && item.Amount == expectedNet);

            var replay = await PayAsync(reservation.Id, attendee.AccessToken, TestRun.Prefix + "split-key-1");
            var replayPayment = await ReadPaymentAsync(replay);
            Assert.Equal(payment.Code, replayPayment.Code);
            Assert.Equal(expectedNet, await GetWalletBalanceOrZeroAsync(organizerId));
            Assert.Equal(mainAdminBefore + expectedCommission, await GetWalletBalanceOrZeroAsync(mainAdminId));

            await using (var db = TestDatabase.CreateDbContext())
            {
                Assert.Equal(3, await db.WalletTransactions.CountAsync(
                    item => item.Reference == payment.Code,
                    cancellationToken));
            }
        }

        [Fact]
        public async Task PaidTicket_RoundsHalfAwayFromZeroAndSkipsZeroCommissionCredit()
        {
            var cancellationToken = TestContext.Current.CancellationToken;
            var originalRate = await GetCurrentRateAsync();
            await SetCommissionRateAsync(10m);

            try
            {
                var mainAdminId = await GetMainAdminIdAsync();
                var mainAdminBefore = await GetWalletBalanceOrZeroAsync(mainAdminId);
                var organizer = await AuthHelper.RegisterOrganizerAsync(_client);
                var attendee = await AuthHelper.RegisterAttendeeAsync(_client);

                var eventA = await CreateEventAsync(
                    organizer,
                    TestRun.NewTitle("split-round-a"),
                    new[] { new TicketTypeSpec("General", 333.35m, 1, SalesOpenAt: DateTime.UtcNow.AddHours(-1)) });
                var eventB = await CreateEventAsync(
                    organizer,
                    TestRun.NewTitle("split-round-b"),
                    new[] { new TicketTypeSpec("General", 0.01m, 1, SalesOpenAt: DateTime.UtcNow.AddHours(-1)) });

                await FundAsync(attendee, 400m);

                var reservationA = await ReserveAsync(attendee, eventA, Tier(eventA));
                var paymentA = await ReadPaymentAsync(await PayAsync(
                    reservationA.Id,
                    attendee.AccessToken,
                    TestRun.Prefix + "round-key-a"));

                var organizerId = Guid.Parse(organizer.UserId);
                Assert.Equal(300.01m, await GetWalletBalanceOrZeroAsync(organizerId));
                Assert.Equal(mainAdminBefore + 33.34m, await GetWalletBalanceOrZeroAsync(mainAdminId));
                Assert.Equal(400m - 333.35m, await GetWalletBalanceOrZeroAsync(Guid.Parse(attendee.UserId)));

                var reservationB = await ReserveAsync(attendee, eventB, Tier(eventB));
                var paymentB = await ReadPaymentAsync(await PayAsync(
                    reservationB.Id,
                    attendee.AccessToken,
                    TestRun.Prefix + "round-key-b"));

                Assert.Equal(300.02m, await GetWalletBalanceOrZeroAsync(organizerId));
                Assert.Equal(mainAdminBefore + 33.34m, await GetWalletBalanceOrZeroAsync(mainAdminId));
                Assert.Equal(66.64m, await GetWalletBalanceOrZeroAsync(Guid.Parse(attendee.UserId)));

                await using var db = TestDatabase.CreateDbContext();
                var rowsA = await db.WalletTransactions.AsNoTracking()
                    .Where(item => item.Reference == paymentA.Code)
                    .ToListAsync(cancellationToken);
                Assert.Equal(3, rowsA.Count);
                Assert.Equal(0m, rowsA.Sum(item => item.Amount));

                var rowsB = await db.WalletTransactions.AsNoTracking()
                    .Where(item => item.Reference == paymentB.Code)
                    .ToListAsync(cancellationToken);
                Assert.Equal(2, rowsB.Count);
                Assert.Equal(0m, rowsB.Sum(item => item.Amount));
                Assert.DoesNotContain(rowsB, item => item.Type == WalletTransactionType.PlatformCommission);
                Assert.Contains(rowsB, item => item.Type == WalletTransactionType.TicketSale && item.Amount == 0.01m);
            }
            finally
            {
                await SetCommissionRateAsync(originalRate);
            }
        }

        [Fact]
        public async Task FreeTicket_MovesNoMoneyAndWritesNoLedgerRows()
        {
            var cancellationToken = TestContext.Current.CancellationToken;
            var mainAdminId = await GetMainAdminIdAsync();
            var mainAdminCommissionBefore = await GetCommissionSumAsync(mainAdminId);

            var organizer = await AuthHelper.RegisterOrganizerAsync(_client);
            var attendee = await AuthHelper.RegisterAttendeeAsync(_client);
            var eventEntity = await CreateEventAsync(
                organizer,
                TestRun.NewTitle("split-free"),
                new[] { new TicketTypeSpec("Free", 0m, 3, SalesOpenAt: DateTime.UtcNow.AddHours(-1)) });

            await FundAsync(attendee, 100m);
            var reservation = await ReserveAsync(attendee, eventEntity, Tier(eventEntity));
            Assert.Equal(0m, reservation.PriceAtReservation);

            var payment = await ReadPaymentAsync(await PayAsync(
                reservation.Id,
                attendee.AccessToken,
                TestRun.Prefix + "free-key"));

            Assert.Equal(0m, payment.PricePaid);
            Assert.Equal(100m, await GetWalletBalanceOrZeroAsync(Guid.Parse(attendee.UserId)));
            Assert.Equal(0m, await GetWalletBalanceOrZeroAsync(Guid.Parse(organizer.UserId)));
            Assert.Equal(mainAdminCommissionBefore, await GetCommissionSumAsync(mainAdminId));

            await using var db = TestDatabase.CreateDbContext();
            Assert.Equal(0m, await db.Wallets.AsNoTracking()
                .Where(wallet => wallet.UserId == Guid.Parse(organizer.UserId))
                .Select(wallet => wallet.Balance)
                .SingleAsync(cancellationToken));
            Assert.Equal(0, await db.WalletTransactions.CountAsync(
                item => item.Reference == payment.Code,
                cancellationToken));
            Assert.Equal(1, await db.WalletTransactions.CountAsync(
                item => item.UserId == Guid.Parse(attendee.UserId),
                cancellationToken));
        }

        [Fact]
        public async Task CommissionRateChange_AffectsOnlyFuturePaymentsNotReplays()
        {
            var cancellationToken = TestContext.Current.CancellationToken;
            var originalRate = await GetCurrentRateAsync();
            await SetCommissionRateAsync(10m);

            try
            {
                var mainAdminId = await GetMainAdminIdAsync();
                var mainAdminBefore = await GetWalletBalanceOrZeroAsync(mainAdminId);
                var organizer = await AuthHelper.RegisterOrganizerAsync(_client);
                var buyerOne = await AuthHelper.RegisterAttendeeAsync(_client);
                var buyerTwo = await AuthHelper.RegisterAttendeeAsync(_client);

                var eventEntity = await CreateEventAsync(
                    organizer,
                    TestRun.NewTitle("split-rate-change"),
                    new[] { new TicketTypeSpec("General", 100m, 5, SalesOpenAt: DateTime.UtcNow.AddHours(-1)) });
                var tier = Tier(eventEntity);

                await FundAsync(buyerOne, 200m);
                await FundAsync(buyerTwo, 200m);

                var reservationOne = await ReserveAsync(buyerOne, eventEntity, tier);
                var keyOne = TestRun.Prefix + "rate-key-1";
                var paymentOne = await ReadPaymentAsync(await PayAsync(
                    reservationOne.Id,
                    buyerOne.AccessToken,
                    keyOne));

                var organizerId = Guid.Parse(organizer.UserId);
                Assert.Equal(90m, await GetWalletBalanceOrZeroAsync(organizerId));

                await SetCommissionRateAsync(25m);

                var replay = await PayAsync(reservationOne.Id, buyerOne.AccessToken, keyOne);
                var replayPayment = await ReadPaymentAsync(replay);
                Assert.Equal(paymentOne.Code, replayPayment.Code);
                Assert.Equal(90m, await GetWalletBalanceOrZeroAsync(organizerId));

                var reservationTwo = await ReserveAsync(buyerTwo, eventEntity, tier);
                var paymentTwo = await ReadPaymentAsync(await PayAsync(
                    reservationTwo.Id,
                    buyerTwo.AccessToken,
                    TestRun.Prefix + "rate-key-2"));

                Assert.Equal(165m, await GetWalletBalanceOrZeroAsync(organizerId));
                Assert.Equal(mainAdminBefore + 35m, await GetWalletBalanceOrZeroAsync(mainAdminId));

                await using var db = TestDatabase.CreateDbContext();
                var rowsOne = await db.WalletTransactions.AsNoTracking()
                    .Where(item => item.Reference == paymentOne.Code)
                    .ToListAsync(cancellationToken);
                Assert.Equal(3, rowsOne.Count);
                Assert.Contains(rowsOne, item => item.Type == WalletTransactionType.TicketSale && item.Amount == 90m);
                Assert.Contains(rowsOne, item => item.Type == WalletTransactionType.PlatformCommission && item.Amount == 10m);

                var rowsTwo = await db.WalletTransactions.AsNoTracking()
                    .Where(item => item.Reference == paymentTwo.Code)
                    .ToListAsync(cancellationToken);
                Assert.Equal(3, rowsTwo.Count);
                Assert.Contains(rowsTwo, item => item.Type == WalletTransactionType.TicketSale && item.Amount == 75m);
                Assert.Contains(rowsTwo, item => item.Type == WalletTransactionType.PlatformCommission && item.Amount == 25m);
            }
            finally
            {
                await SetCommissionRateAsync(originalRate);
            }
        }

        [Fact]
        public async Task HeldEarlyBirdPurchase_SplitsLockedReservationPriceEvenAfterPriceChanges()
        {
            var rate = await GetCurrentRateAsync();
            var organizer = await AuthHelper.RegisterOrganizerAsync(_client);
            var attendee = await AuthHelper.RegisterAttendeeAsync(_client);

            var eventEntity = await CreateEventAsync(
                organizer,
                TestRun.NewTitle("split-earlybird"),
                new[]
                {
                    new TicketTypeSpec(
                        "General",
                        200m,
                        3,
                        EarlyBirdPrice: 120m,
                        EarlyBirdEndsAt: DateTime.UtcNow.AddHours(2),
                        SalesOpenAt: DateTime.UtcNow.AddHours(-1))
                });
            var tier = Tier(eventEntity);

            await FundAsync(attendee, 200m);
            var reservation = await ReserveAsync(attendee, eventEntity, tier);
            Assert.Equal(120m, reservation.PriceAtReservation);

            await using (var db = TestDatabase.CreateDbContext())
            {
                await db.TicketTypes
                    .Where(item => item.Id == tier.Id)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(item => item.Price, 500m)
                        .SetProperty(item => item.EarlyBirdPrice, (decimal?)null)
                        .SetProperty(item => item.EarlyBirdEndsAt, (DateTime?)null),
                        TestContext.Current.CancellationToken);
            }

            var payment = await ReadPaymentAsync(await PayAsync(
                reservation.Id,
                attendee.AccessToken,
                TestRun.Prefix + "earlybird-key"));
            Assert.Equal(120m, payment.PricePaid);

            var (expectedCommission, expectedNet) = CommissionRules.Split(120m, rate);
            Assert.Equal(expectedNet, await GetWalletBalanceOrZeroAsync(Guid.Parse(organizer.UserId)));
            Assert.Equal(80m, await GetWalletBalanceOrZeroAsync(Guid.Parse(attendee.UserId)));

            await using var verifyDb = TestDatabase.CreateDbContext();
            var rows = await verifyDb.WalletTransactions.AsNoTracking()
                .Where(item => item.Reference == payment.Code)
                .ToListAsync(TestContext.Current.CancellationToken);
            Assert.Equal(3, rows.Count);
            Assert.Equal(0m, rows.Sum(item => item.Amount));
            Assert.Contains(rows, item => item.Type == WalletTransactionType.PlatformCommission && item.Amount == expectedCommission);
        }

        [Fact]
        public async Task BuyNowAndInsufficientFundsFailures_CreditNeitherOrganizerNorMainAdmin()
        {
            var mainAdminId = await GetMainAdminIdAsync();
            var mainAdminCommissionBefore = await GetCommissionSumAsync(mainAdminId);

            var organizer = await AuthHelper.RegisterOrganizerAsync(_client);
            var poorBuyer = await AuthHelper.RegisterAttendeeAsync(_client);
            var richBuyer = await AuthHelper.RegisterAttendeeAsync(_client);
            var eventEntity = await CreateEventAsync(
                organizer,
                TestRun.NewTitle("split-buy-now"),
                new[] { new TicketTypeSpec("General", 100m, 2, SalesOpenAt: DateTime.UtcNow.AddHours(-1)) });
            var tier = Tier(eventEntity);

            await FundAsync(poorBuyer, 50m);
            var insufficient = await BuyNowAsync(
                eventEntity.Id,
                tier.Id,
                poorBuyer.AccessToken,
                TestRun.Prefix + "poor-key");
            Assert.Equal(HttpStatusCode.Conflict, insufficient.StatusCode);
            Assert.Equal(0m, await GetWalletBalanceOrZeroAsync(Guid.Parse(organizer.UserId)));

            await FundAsync(richBuyer, 100m);
            var buyResponse = await BuyNowAsync(
                eventEntity.Id,
                tier.Id,
                richBuyer.AccessToken,
                TestRun.Prefix + "rich-key");
            Assert.Equal(HttpStatusCode.Created, buyResponse.StatusCode);
            var payment = (await buyResponse.Content.ReadFromJsonAsync<PaymentResponse>(
                JsonOptions,
                TestContext.Current.CancellationToken))!;
            Assert.Equal(100m, payment.PricePaid);

            var rate = await GetCurrentRateAsync();
            var (expectedCommission, expectedNet) = CommissionRules.Split(100m, rate);
            Assert.Equal(expectedNet, await GetWalletBalanceOrZeroAsync(Guid.Parse(organizer.UserId)));
            Assert.Equal(mainAdminCommissionBefore + expectedCommission, await GetCommissionSumAsync(mainAdminId));
            Assert.Equal(0m, await GetWalletBalanceOrZeroAsync(Guid.Parse(richBuyer.UserId)));
            Assert.Equal(50m, await GetWalletBalanceOrZeroAsync(Guid.Parse(poorBuyer.UserId)));
        }
    }
}
