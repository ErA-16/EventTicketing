using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using EventTicketing.Application.DTOs;
using EventTicketing.Domain.Entities;
using EventTicketing.Domain.Enums;
using EventTicketing.Infrastructure.Persistence;
using EventTicketing.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace EventTicketing.Tests.Integration
{
    public sealed class PaymentLifecycleIntegrationTests
    {
        private const decimal FundedBalance = 200m;

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            Converters = { new JsonStringEnumConverter() }
        };

        private readonly HttpClient _client;

        public PaymentLifecycleIntegrationTests(ApiFixture fixture)
        {
            _client = fixture.Client;
        }

        private static CancellationToken Ct => TestContext.Current.CancellationToken;

        private static string NewKey(string label)
        {
            return $"{TestRun.Prefix}{label}-{Guid.NewGuid():N}";
        }

        private static TicketTypeSpec DefaultTier(decimal price = 100m)
        {
            return new TicketTypeSpec("General", price, 5, SalesOpenAt: DateTime.UtcNow.AddHours(-1));
        }

        private async Task<Event> CreateEventAsync(
            TestSession organizer,
            string label,
            EventStatus status = EventStatus.Published,
            DateTime? startsAt = null,
            TicketTypeSpec[]? tiers = null)
        {
            return await TestData.CreateEventAsync(
                Guid.Parse(organizer.UserId),
                TestRun.NewTitle(label),
                status,
                startsAt: startsAt ?? DateTime.UtcNow.AddDays(5),
                ticketTypes: tiers ?? new[] { DefaultTier() },
                cancellationToken: Ct);
        }

        private async Task SetBalanceAsync(TestSession attendee, decimal balance)
        {
            var userId = Guid.Parse(attendee.UserId);
            await using var db = TestDatabase.CreateDbContext();
            var updated = await db.Wallets
                .Where(w => w.UserId == userId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(w => w.Balance, balance), Ct);

            if (updated == 0)
            {
                db.Wallets.Add(new Wallet
                {
                    Id = Guid.NewGuid(),
                    UserId = userId,
                    Balance = balance
                });
                await db.SaveChangesAsync(Ct);
            }
        }

        private async Task<HttpResponseMessage> SendWithKeyAsync(
            HttpMethod method,
            string path,
            string token,
            object? body = null,
            string? idempotencyKey = null,
            CancellationToken cancellationToken = default)
        {
            using var request = new HttpRequestMessage(method, path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Headers.Add("X-Forwarded-For", TestRun.NextIp());

            if (idempotencyKey is not null)
            {
                request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
            }

            if (body is not null)
            {
                request.Content = JsonContent.Create(body);
            }

            return await _client.SendAsync(request, cancellationToken);
        }

        private Task<HttpResponseMessage> PayAsync(
            Guid reservationId,
            string token,
            string idempotencyKey,
            CancellationToken cancellationToken = default)
        {
            return SendWithKeyAsync(
                HttpMethod.Post,
                $"/api/v1/reservations/{reservationId}/payment",
                token,
                idempotencyKey: idempotencyKey,
                cancellationToken: cancellationToken);
        }

        private Task<HttpResponseMessage> BuyNowAsync(
            Guid eventId,
            Guid ticketTypeId,
            string token,
            string idempotencyKey,
            CancellationToken cancellationToken = default)
        {
            return SendWithKeyAsync(
                HttpMethod.Post,
                $"/api/v1/events/{eventId}/purchase",
                token,
                new { ticketTypeId },
                idempotencyKey,
                cancellationToken);
        }

        private async Task<HttpResponseMessage> ReserveAsync(
            Guid eventId,
            Guid ticketTypeId,
            string token,
            CancellationToken cancellationToken = default)
        {
            return await SendWithKeyAsync(
                HttpMethod.Post,
                $"/api/v1/events/{eventId}/reservations",
                token,
                new { ticketTypeId },
                cancellationToken: cancellationToken);
        }

        private static async Task<PaymentResponse> ReadPaymentAsync(HttpResponseMessage response)
        {
            return (await response.Content.ReadFromJsonAsync<PaymentResponse>(
                JsonOptions,
                TestContext.Current.CancellationToken))!;
        }

        private static async Task SetEventStatusAsync(Guid eventId, EventStatus status)
        {
            await using var db = TestDatabase.CreateDbContext();
            await db.Events
                .Where(e => e.Id == eventId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(e => e.Status, status), Ct);
        }

        private static async Task SetEventStartsAtAsync(Guid eventId, DateTime startsAt)
        {
            await using var db = TestDatabase.CreateDbContext();
            await db.Events
                .Where(e => e.Id == eventId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(e => e.StartsAt, startsAt), Ct);
        }

        private static async Task SetSalesOpenAtAsync(Guid ticketTypeId, DateTime salesOpenAt)
        {
            await using var db = TestDatabase.CreateDbContext();
            await db.TicketTypes
                .Where(t => t.Id == ticketTypeId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(t => t.SalesOpenAt, salesOpenAt), Ct);
        }

        private static async Task SetOrganizerSuspendedAsync(Guid organizerId, bool suspended)
        {
            await using var db = TestDatabase.CreateDbContext();
            await db.Users
                .Where(u => u.Id == organizerId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(u => u.IsSuspended, suspended), Ct);
        }

        private static async Task<decimal> GetBalanceAsync(Guid userId)
        {
            await using var db = TestDatabase.CreateDbContext();
            return await db.Wallets
                .AsNoTracking()
                .Where(w => w.UserId == userId)
                .Select(w => w.Balance)
                .SingleAsync(Ct);
        }

        private sealed record HeldContext(
            TestSession Organizer,
            TestSession Attendee,
            Event Event,
            TicketType Tier,
            Guid ReservationId);

        private async Task<HeldContext> CreateHeldContextAsync(string label)
        {
            var organizer = await AuthHelper.RegisterOrganizerAsync(_client);
            var attendee = await AuthHelper.RegisterAttendeeAsync(_client);
            var eventEntity = await CreateEventAsync(organizer, label);
            var tier = eventEntity.TicketTypes.Single();
            await SetBalanceAsync(attendee, FundedBalance);

            var response = await ReserveAsync(eventEntity.Id, tier.Id, attendee.AccessToken, Ct);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            var reservation = (await response.Content.ReadFromJsonAsync<ReservationResponse>(
                JsonOptions,
                Ct))!;
            Assert.Equal(ReservationStatus.Held, reservation.Status);

            return new HeldContext(organizer, attendee, eventEntity, tier, reservation.Id);
        }

        private static async Task AssertRejectedWithoutSideEffectsAsync(
            HeldContext context,
            HttpResponseMessage response,
            HttpStatusCode expectedStatus,
            string expectedMessage)
        {
            Assert.Equal(expectedStatus, response.StatusCode);
            var error = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
            Assert.Equal(expectedMessage, error.GetProperty("message").GetString());

            await using var db = TestDatabase.CreateDbContext();
            var reservation = await db.Reservations
                .AsNoTracking()
                .SingleAsync(r => r.Id == context.ReservationId, Ct);

            Assert.Equal(ReservationStatus.Held, reservation.Status);
            Assert.Null(reservation.PaymentIdempotencyKey);
            Assert.Equal(1, await db.Reservations.CountAsync(
                r => r.EventId == context.Event.Id,
                Ct));
            Assert.Equal(0, await db.Tickets.CountAsync(
                t => t.EventId == context.Event.Id,
                Ct));
            Assert.Equal(0, await db.WalletTransactions.CountAsync(
                t => t.UserId == Guid.Parse(context.Attendee.UserId)
                    && t.Type == WalletTransactionType.Purchase,
                Ct));
            Assert.Equal(FundedBalance, await GetBalanceAsync(Guid.Parse(context.Attendee.UserId)));
            Assert.Equal(0m, await GetBalanceAsync(Guid.Parse(context.Organizer.UserId)));
        }

        private async Task AssertHeldRejectedAsync(
            bool useBuyNow,
            Func<HeldContext, Task> change,
            HttpStatusCode expectedStatus,
            string expectedMessage)
        {
            var context = await CreateHeldContextAsync("held-state-change");
            await change(context);

            var response = useBuyNow
                ? await BuyNowAsync(
                    context.Event.Id,
                    context.Tier.Id,
                    context.Attendee.AccessToken,
                    NewKey("buy-held-reject"),
                    Ct)
                : await PayAsync(
                    context.ReservationId,
                    context.Attendee.AccessToken,
                    NewKey("pay-held-reject"),
                    Ct);

            await AssertRejectedWithoutSideEffectsAsync(context, response, expectedStatus, expectedMessage);
        }

        [Fact]
        public async Task Pay_HeldReservation_RejectsChangedSaleStateBeforeDebit()
        {
            await AssertHeldRejectedAsync(
                useBuyNow: false,
                change: context => SetEventStatusAsync(context.Event.Id, EventStatus.Suspended),
                HttpStatusCode.NotFound,
                "Event not found.");

            await AssertHeldRejectedAsync(
                useBuyNow: false,
                change: context => SetEventStatusAsync(context.Event.Id, EventStatus.Approved),
                HttpStatusCode.NotFound,
                "Event not found.");

            await AssertHeldRejectedAsync(
                useBuyNow: false,
                change: context => SetOrganizerSuspendedAsync(Guid.Parse(context.Organizer.UserId), true),
                HttpStatusCode.NotFound,
                "Event not found.");

            await AssertHeldRejectedAsync(
                useBuyNow: false,
                change: context => SetEventStartsAtAsync(context.Event.Id, DateTime.UtcNow.AddMinutes(-5)),
                HttpStatusCode.Conflict,
                "Ticket sales have closed.");

            await AssertHeldRejectedAsync(
                useBuyNow: false,
                change: context => SetSalesOpenAtAsync(context.Tier.Id, DateTime.UtcNow.AddHours(1)),
                HttpStatusCode.Conflict,
                "Ticket sales have not opened yet.");
        }

        [Fact]
        public async Task BuyNow_HeldReservation_RejectsChangedSaleStateBeforeDebit()
        {
            await AssertHeldRejectedAsync(
                useBuyNow: true,
                change: context => SetEventStatusAsync(context.Event.Id, EventStatus.Suspended),
                HttpStatusCode.NotFound,
                "Event not found.");

            await AssertHeldRejectedAsync(
                useBuyNow: true,
                change: context => SetOrganizerSuspendedAsync(Guid.Parse(context.Organizer.UserId), true),
                HttpStatusCode.NotFound,
                "Event not found.");

            await AssertHeldRejectedAsync(
                useBuyNow: true,
                change: context => SetEventStartsAtAsync(context.Event.Id, DateTime.UtcNow.AddMinutes(-5)),
                HttpStatusCode.Conflict,
                "Ticket sales have closed.");

            await AssertHeldRejectedAsync(
                useBuyNow: true,
                change: context => SetSalesOpenAtAsync(context.Tier.Id, DateTime.UtcNow.AddHours(1)),
                HttpStatusCode.Conflict,
                "Ticket sales have not opened yet.");
        }

        [Fact]
        public async Task BuyNow_DirectPurchase_RejectsUnavailableSaleBeforeDebit()
        {
            var organizer = await AuthHelper.RegisterOrganizerAsync(_client);
            var suspendedOrganizer = await AuthHelper.RegisterOrganizerAsync(_client);

            var suspendedEvent = await CreateEventAsync(organizer, "direct-suspended-event", EventStatus.Suspended);
            var suspendedOrgEvent = await CreateEventAsync(suspendedOrganizer, "direct-suspended-organizer");
            await SetOrganizerSuspendedAsync(Guid.Parse(suspendedOrganizer.UserId), true);

            var startedEvent = await CreateEventAsync(
                organizer,
                "direct-started-event",
                startsAt: DateTime.UtcNow.AddMinutes(-10));
            var unopenedEvent = await CreateEventAsync(
                organizer,
                "direct-unopened-event",
                tiers: new[]
                {
                    new TicketTypeSpec("General", 100m, 5, SalesOpenAt: DateTime.UtcNow.AddHours(2))
                });
            var validEvent = await CreateEventAsync(organizer, "direct-valid-event");
            var otherEvent = await CreateEventAsync(organizer, "direct-other-event");

            var cases = new (Guid EventId, Guid TicketTypeId, HttpStatusCode Status, string Message)[]
            {
                (Guid.NewGuid(), Guid.NewGuid(), HttpStatusCode.NotFound, "Event not found."),
                (suspendedEvent.Id, suspendedEvent.TicketTypes.Single().Id, HttpStatusCode.NotFound, "Event not found."),
                (suspendedOrgEvent.Id, suspendedOrgEvent.TicketTypes.Single().Id, HttpStatusCode.NotFound, "Event not found."),
                (startedEvent.Id, startedEvent.TicketTypes.Single().Id, HttpStatusCode.Conflict, "Ticket sales have closed."),
                (unopenedEvent.Id, unopenedEvent.TicketTypes.Single().Id, HttpStatusCode.Conflict, "Ticket sales have not opened yet."),
                (validEvent.Id, otherEvent.TicketTypes.Single().Id, HttpStatusCode.NotFound, "Ticket type not found.")
            };

            var attendeeIds = new System.Collections.Generic.List<Guid>();
            foreach (var item in cases)
            {
                var attendee = await AuthHelper.RegisterAttendeeAsync(_client);
                await SetBalanceAsync(attendee, FundedBalance);
                attendeeIds.Add(Guid.Parse(attendee.UserId));

                var response = await BuyNowAsync(
                    item.EventId,
                    item.TicketTypeId,
                    attendee.AccessToken,
                    NewKey("direct-reject"),
                    Ct);

                Assert.Equal(item.Status, response.StatusCode);
                var error = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
                Assert.Equal(item.Message, error.GetProperty("message").GetString());
            }

            await using var db = TestDatabase.CreateDbContext();
            foreach (var userId in attendeeIds)
            {
                Assert.Equal(FundedBalance, await GetBalanceAsync(userId));
            }

            Assert.Equal(0, await db.WalletTransactions.CountAsync(
                t => attendeeIds.Contains(t.UserId) && t.Type == WalletTransactionType.Purchase,
                Ct));
            Assert.Equal(0, await db.Reservations.CountAsync(
                r => attendeeIds.Contains(r.UserId) && r.Status == ReservationStatus.Paid,
                Ct));
        }

        [Fact]
        public async Task PaidReplay_StillReturnsTicketAfterSaleBecomesUnavailable()
        {
            var payContext = await CreateHeldContextAsync("replay-pay");
            var payBuyerId = Guid.Parse(payContext.Attendee.UserId);
            await SetBalanceAsync(payContext.Attendee, 300m);

            var initialPay = await PayAsync(payContext.ReservationId, payContext.Attendee.AccessToken, "lifecycle-pay-key", Ct);
            Assert.Equal(HttpStatusCode.OK, initialPay.StatusCode);
            var initialPayment = await ReadPaymentAsync(initialPay);

            await SetEventStatusAsync(payContext.Event.Id, EventStatus.Suspended);

            var replayPay = await PayAsync(payContext.ReservationId, payContext.Attendee.AccessToken, "lifecycle-pay-key", Ct);
            Assert.Equal(HttpStatusCode.OK, replayPay.StatusCode);
            var replayPayment = await ReadPaymentAsync(replayPay);
            Assert.Equal(initialPayment.TicketId, replayPayment.TicketId);
            Assert.Equal(initialPayment.Code, replayPayment.Code);
            Assert.Equal(initialPayment.ReservationId, replayPayment.ReservationId);

            var differentKeyPay = await PayAsync(payContext.ReservationId, payContext.Attendee.AccessToken, "lifecycle-pay-other-key", Ct);
            Assert.Equal(HttpStatusCode.Conflict, differentKeyPay.StatusCode);
            Assert.Equal(200m, await GetBalanceAsync(payBuyerId));

            var buyOrganizer = await AuthHelper.RegisterOrganizerAsync(_client);
            var buyAttendee = await AuthHelper.RegisterAttendeeAsync(_client);
            var buyEvent = await CreateEventAsync(buyOrganizer, "replay-buy");
            var buyTier = buyEvent.TicketTypes.Single();
            await SetBalanceAsync(buyAttendee, 300m);

            var initialBuy = await BuyNowAsync(buyEvent.Id, buyTier.Id, buyAttendee.AccessToken, "lifecycle-buy-key", Ct);
            Assert.Equal(HttpStatusCode.Created, initialBuy.StatusCode);
            var initialBuyPayment = await ReadPaymentAsync(initialBuy);

            await SetEventStatusAsync(buyEvent.Id, EventStatus.Suspended);
            await SetEventStartsAtAsync(buyEvent.Id, DateTime.UtcNow.AddMinutes(-5));
            await SetOrganizerSuspendedAsync(Guid.Parse(buyOrganizer.UserId), true);

            var replayBuy = await BuyNowAsync(buyEvent.Id, buyTier.Id, buyAttendee.AccessToken, "lifecycle-buy-key", Ct);
            Assert.Equal(HttpStatusCode.Created, replayBuy.StatusCode);
            var replayBuyPayment = await ReadPaymentAsync(replayBuy);
            Assert.Equal(initialBuyPayment.TicketId, replayBuyPayment.TicketId);
            Assert.Equal(initialBuyPayment.Code, replayBuyPayment.Code);
            Assert.Equal(initialBuyPayment.ReservationId, replayBuyPayment.ReservationId);

            var differentKeyBuy = await BuyNowAsync(buyEvent.Id, buyTier.Id, buyAttendee.AccessToken, "lifecycle-buy-other-key", Ct);
            Assert.Equal(HttpStatusCode.Conflict, differentKeyBuy.StatusCode);
            Assert.Equal(200m, await GetBalanceAsync(Guid.Parse(buyAttendee.UserId)));

            await using var db = TestDatabase.CreateDbContext();
            Assert.Equal(1, await db.Tickets.CountAsync(t => t.EventId == payContext.Event.Id, Ct));
            Assert.Equal(1, await db.Tickets.CountAsync(t => t.EventId == buyEvent.Id, Ct));
        }

        [Fact]
        public async Task BuyNow_DirectPurchase_ReadsPriceUnderTicketTypeLock()
        {
            var organizer = await AuthHelper.RegisterOrganizerAsync(_client);
            var attendee = await AuthHelper.RegisterAttendeeAsync(_client);
            var eventEntity = await CreateEventAsync(
                organizer,
                "direct-price-lock",
                tiers: new[]
                {
                    new TicketTypeSpec(
                        "General",
                        500m,
                        3,
                        EarlyBirdPrice: 100m,
                        EarlyBirdEndsAt: DateTime.UtcNow.AddHours(2),
                        SalesOpenAt: DateTime.UtcNow.AddHours(-1))
                });
            var tier = eventEntity.TicketTypes.Single();
            await SetBalanceAsync(attendee, 500m);

            await using var lockDb = CreateUnpooledDbContext();
            await using var lockTx = await lockDb.Database.BeginTransactionAsync(Ct);

            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            Task<HttpResponseMessage>? pending = null;

            try
            {
                await lockDb.TicketTypes
                    .Where(t => t.Id == tier.Id)
                    .ExecuteUpdateAsync(
                        setters => setters
                            .SetProperty(t => t.Price, 500m)
                            .SetProperty(t => t.EarlyBirdPrice, (decimal?)null)
                            .SetProperty(t => t.EarlyBirdEndsAt, (DateTime?)null),
                        Ct);

                pending = BuyNowAsync(
                    eventEntity.Id,
                    tier.Id,
                    attendee.AccessToken,
                    "price-under-lock-key",
                    timeoutCts.Token);

                await WaitForDatabaseLockWaitAsync(pending, timeoutCts.Token);
                Assert.False(pending.IsCompleted);
                await lockTx.CommitAsync(Ct);
                await lockDb.DisposeAsync();
            }
            catch
            {
                await CleanupPendingAsync(lockTx, lockDb, pending, timeoutCts);
                throw;
            }

            var response = await pending;
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            var payment = await ReadPaymentAsync(response);
            Assert.Equal(500m, payment.PricePaid);
            Assert.Equal(0m, await GetBalanceAsync(Guid.Parse(attendee.UserId)));

            await using var db = TestDatabase.CreateDbContext();
            var saleRows = await db.WalletTransactions
                .AsNoTracking()
                .Where(t => t.Reference == payment.Code)
                .ToListAsync(Ct);
            Assert.Equal(3, saleRows.Count);
            Assert.Equal(0m, saleRows.Sum(t => t.Amount));
            Assert.Contains(saleRows, t => t.UserId == Guid.Parse(attendee.UserId) && t.Amount == -500m);
        }

        [Fact]
        public async Task UncommittedSaleChangesBlockHeldPaymentUntilCommitted()
        {
            await AssertBlockedPayAfterUncommittedChangeAsync(
                async (context, lockDb) =>
                {
                    await lockDb.Events
                        .Where(e => e.Id == context.Event.Id)
                        .ExecuteUpdateAsync(setters => setters.SetProperty(e => e.Status, EventStatus.Suspended), Ct);
                },
                HttpStatusCode.NotFound,
                "Event not found.");

            await AssertBlockedPayAfterUncommittedChangeAsync(
                async (context, lockDb) =>
                {
                    await lockDb.Events
                        .Where(e => e.Id == context.Event.Id)
                        .ExecuteUpdateAsync(
                            setters => setters.SetProperty(e => e.StartsAt, DateTime.UtcNow.AddMinutes(-5)),
                            Ct);
                },
                HttpStatusCode.Conflict,
                "Ticket sales have closed.");

            await AssertBlockedPayAfterUncommittedChangeAsync(
                async (context, lockDb) =>
                {
                    await lockDb.TicketTypes
                        .Where(t => t.Id == context.Tier.Id)
                        .ExecuteUpdateAsync(
                            setters => setters.SetProperty(t => t.SalesOpenAt, DateTime.UtcNow.AddHours(1)),
                            Ct);
                },
                HttpStatusCode.Conflict,
                "Ticket sales have not opened yet.");

            await AssertBlockedPayAfterUncommittedChangeAsync(
                async (context, lockDb) =>
                {
                    await lockDb.Users
                        .Where(u => u.Id == Guid.Parse(context.Organizer.UserId))
                        .ExecuteUpdateAsync(setters => setters.SetProperty(u => u.IsSuspended, true), Ct);
                },
                HttpStatusCode.NotFound,
                "Event not found.");
        }

        [Fact]
        public async Task HoldExpiryDuringLockWait_RejectsPayAndLetsBuyNowFallThrough()
        {
            var payContext = await CreateHeldContextAsync("expiry-wait-pay");
            var expiresAt = DateTime.UtcNow.AddSeconds(25);
            await SetReservationExpiryAsync(payContext.ReservationId, expiresAt);

            var payResponse = await SendBuyOrPayWhileEventLockedAsync(payContext, expiresAt, useBuyNow: false);
            await AssertRejectedWithoutSideEffectsAsync(payContext, payResponse, HttpStatusCode.Gone, "Reservation has expired.");

            var buyContext = await CreateHeldContextAsync("expiry-wait-buy");
            var buyExpiresAt = DateTime.UtcNow.AddSeconds(25);
            await SetReservationExpiryAsync(buyContext.ReservationId, buyExpiresAt);

            var buyResponse = await SendBuyOrPayWhileEventLockedAsync(buyContext, buyExpiresAt, useBuyNow: true);
            Assert.Equal(HttpStatusCode.Created, buyResponse.StatusCode);
            var payment = await ReadPaymentAsync(buyResponse);
            Assert.NotEqual(buyContext.ReservationId, payment.ReservationId);
            Assert.Equal(ReservationStatus.Paid, payment.Status);
            Assert.Equal(100m, payment.PricePaid);
            Assert.Equal(100m, await GetBalanceAsync(Guid.Parse(buyContext.Attendee.UserId)));

            await using var db = TestDatabase.CreateDbContext();
            Assert.Equal(ReservationStatus.Expired, await db.Reservations
                .Where(r => r.Id == buyContext.ReservationId)
                .Select(r => r.Status)
                .SingleAsync(Ct));
            Assert.Equal(1, await db.Tickets.CountAsync(t => t.EventId == buyContext.Event.Id, Ct));
            Assert.Equal(1, await db.WalletTransactions.CountAsync(
                t => t.UserId == Guid.Parse(buyContext.Attendee.UserId)
                    && t.Type == WalletTransactionType.Purchase,
                Ct));
        }

        [Fact]
        public async Task Reserve_WaitsForEventSuspensionAndRejectsWithoutHold()
        {
            var organizer = await AuthHelper.RegisterOrganizerAsync(_client);
            var attendee = await AuthHelper.RegisterAttendeeAsync(_client);
            var eventEntity = await CreateEventAsync(organizer, "reserve-race-suspend");
            var tier = eventEntity.TicketTypes.Single();

            await using var lockDb = CreateUnpooledDbContext();
            await using var lockTx = await lockDb.Database.BeginTransactionAsync(Ct);

            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            Task<HttpResponseMessage>? pending = null;

            try
            {
                await lockDb.Events
                    .Where(e => e.Id == eventEntity.Id)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(e => e.Status, EventStatus.Suspended), Ct);

                pending = ReserveAsync(eventEntity.Id, tier.Id, attendee.AccessToken, timeoutCts.Token);
                await WaitForDatabaseLockWaitAsync(pending, timeoutCts.Token);
                Assert.False(pending.IsCompleted);
                await lockTx.CommitAsync(Ct);
                await lockDb.DisposeAsync();
            }
            catch
            {
                await CleanupPendingAsync(lockTx, lockDb, pending, timeoutCts);
                throw;
            }

            var response = await pending;
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);

            await using var db = TestDatabase.CreateDbContext();
            Assert.Equal(0, await db.Reservations.CountAsync(r => r.EventId == eventEntity.Id, Ct));
        }

        private async Task AssertBlockedPayAfterUncommittedChangeAsync(
            Func<HeldContext, AppDbContext, Task> changeInsideTransaction,
            HttpStatusCode expectedStatus,
            string expectedMessage)
        {
            var context = await CreateHeldContextAsync("uncommitted-pay");
            await using var lockDb = CreateUnpooledDbContext();
            await using var lockTx = await lockDb.Database.BeginTransactionAsync(Ct);

            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            Task<HttpResponseMessage>? pending = null;

            try
            {
                await changeInsideTransaction(context, lockDb);
                pending = PayAsync(
                    context.ReservationId,
                    context.Attendee.AccessToken,
                    NewKey("blocked-pay"),
                    timeoutCts.Token);

                await WaitForDatabaseLockWaitAsync(pending, timeoutCts.Token);
                Assert.False(pending.IsCompleted);
                await lockTx.CommitAsync(Ct);
                await lockDb.DisposeAsync();
            }
            catch
            {
                await CleanupPendingAsync(lockTx, lockDb, pending, timeoutCts);
                throw;
            }

            var response = await pending;
            await AssertRejectedWithoutSideEffectsAsync(context, response, expectedStatus, expectedMessage);
        }

        private async Task<HttpResponseMessage> SendBuyOrPayWhileEventLockedAsync(
            HeldContext context,
            DateTime expiresAt,
            bool useBuyNow)
        {
            await using var lockDb = CreateUnpooledDbContext();
            await using var lockTx = await lockDb.Database.BeginTransactionAsync(Ct);

            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            Task<HttpResponseMessage>? pending = null;

            try
            {
                await lockDb.Database.ExecuteSqlInterpolatedAsync(
                    $"""UPDATE "Events" SET "Title" = "Title" WHERE "Id" = {context.Event.Id}""",
                    Ct);

                pending = useBuyNow
                    ? BuyNowAsync(context.Event.Id, context.Tier.Id, context.Attendee.AccessToken, NewKey("expiry-buy"), timeoutCts.Token)
                    : PayAsync(context.ReservationId, context.Attendee.AccessToken, NewKey("expiry-pay"), timeoutCts.Token);

                await WaitForDatabaseLockWaitAsync(pending, timeoutCts.Token);
                while (DateTime.UtcNow < expiresAt.AddMilliseconds(200))
                {
                    await Task.Delay(50, timeoutCts.Token);
                }

                Assert.False(pending.IsCompleted);
                await lockTx.CommitAsync(Ct);
                await lockDb.DisposeAsync();
            }
            catch
            {
                await CleanupPendingAsync(lockTx, lockDb, pending, timeoutCts);
                throw;
            }

            return await pending;
        }

        private static async Task SetReservationExpiryAsync(Guid reservationId, DateTime expiresAt)
        {
            await using var db = TestDatabase.CreateDbContext();
            await db.Reservations
                .Where(r => r.Id == reservationId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(r => r.ExpiresAt, expiresAt), Ct);
        }

        private static AppDbContext CreateUnpooledDbContext()
        {
            var builder = new NpgsqlConnectionStringBuilder(TestDatabase.ConnectionString)
            {
                Pooling = false
            };
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(builder.ConnectionString)
                .Options;
            return new AppDbContext(options);
        }

        private static bool IsTransientConnectionError(Exception exception)
        {
            if (exception is OperationCanceledException)
            {
                return false;
            }

            if (exception is TimeoutException)
            {
                return true;
            }

            if (exception is NpgsqlException npgsqlException)
            {
                return npgsqlException.IsTransient
                    || npgsqlException.InnerException is TimeoutException or SocketException;
            }

            return exception.InnerException is not null
                && IsTransientConnectionError(exception.InnerException);
        }

        private static async Task WaitForDatabaseLockWaitAsync(
            Task<HttpResponseMessage>? pending,
            CancellationToken cancellationToken)
        {
            var monitorDb = TestDatabase.CreateDbContext();
            var deadline = DateTime.UtcNow.AddSeconds(20);

            try
            {
                while (DateTime.UtcNow < deadline)
                {
                    if (pending is not null && pending.IsCompleted)
                    {
                        if (pending.IsFaulted)
                        {
                            await pending;
                        }

                        var completed = await pending;
                        var body = await completed.Content.ReadAsStringAsync(cancellationToken);
                        throw new InvalidOperationException(
                            $"Request completed before waiting on a lock: {(int)completed.StatusCode}. Body: {body}");
                    }

                    try
                    {
                        var waiters = await monitorDb.Database
                            .SqlQuery<int>($"""SELECT COUNT(*)::int AS "Value" FROM pg_locks WHERE NOT granted AND (database = (SELECT oid FROM pg_database WHERE datname = current_database()) OR locktype IN ('transactionid', 'virtualxid'))""")
                            .SingleAsync(cancellationToken);

                        if (waiters > 0)
                        {
                            await Task.Delay(150, cancellationToken);
                            return;
                        }
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex) when (IsTransientConnectionError(ex))
                    {
                        await monitorDb.DisposeAsync();
                        monitorDb = TestDatabase.CreateDbContext();
                    }

                    await Task.Delay(150, cancellationToken);
                }
            }
            finally
            {
                await monitorDb.DisposeAsync();
            }

            throw new TimeoutException("Request did not begin waiting on a database lock.");
        }

        private static async Task CleanupPendingAsync(
            Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction,
            AppDbContext lockDb,
            Task<HttpResponseMessage>? pending,
            CancellationTokenSource timeoutCts)
        {
            timeoutCts.Cancel();

            using var rollbackCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try
            {
                await transaction.RollbackAsync(rollbackCts.Token);
            }
            catch
            {
            }

            try
            {
                await transaction.DisposeAsync();
            }
            catch
            {
            }

            try
            {
                await lockDb.DisposeAsync();
            }
            catch
            {
            }

            if (pending is not null)
            {
                try
                {
                    await Task.WhenAny(pending, Task.Delay(TimeSpan.FromSeconds(10), CancellationToken.None));
                    if (pending.IsCompleted)
                    {
                        _ = await pending;
                    }
                }
                catch
                {
                }
            }
        }
    }
}
