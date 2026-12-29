using System;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using EventTicketing.Application.Common.Pagination;
using EventTicketing.Application.DTOs;
using EventTicketing.Domain.Enums;
using EventTicketing.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace EventTicketing.Tests.Integration
{
    public sealed class AdminSettingsIntegrationTests
    {
        private readonly HttpClient _client;

        public AdminSettingsIntegrationTests(ApiFixture fixture)
        {
            _client = fixture.Client;
        }

        private static async Task<(Guid Id, string Email)> GetMainAdminAsync()
        {
            await using var db = TestDatabase.CreateDbContext();
            return await db.Users
                .AsNoTracking()
                .Where(user => user.IsMainAdmin)
                .Select(user => new ValueTuple<Guid, string>(user.Id, user.Email!))
                .SingleAsync(TestContext.Current.CancellationToken);
        }

        private async Task<TestSession> CreateNonMainAdminAsync(string label)
        {
            var attendee = await AuthHelper.RegisterAttendeeAsync(_client, TestRun.NewEmail(label));
            var seedAdmin = await AuthHelper.CreateAdminAsync(_client);
            var promote = await AuthHelper.SendJsonAsync(
                _client,
                HttpMethod.Post,
                $"/api/v1/admin/users/{attendee.UserId}/promote-admin",
                token: seedAdmin.AccessToken);
            Assert.Equal(HttpStatusCode.OK, promote.StatusCode);

            var login = await AuthHelper.LoginAsync(_client, attendee.Email, attendee.Password);
            await using var db = TestDatabase.CreateDbContext();
            Assert.False(await db.Users.AsNoTracking().AnyAsync(
                user => user.Id == Guid.Parse(login.UserId) && user.IsMainAdmin,
                TestContext.Current.CancellationToken));
            return login;
        }

        private static async Task RestoreSettingsAsync(
            decimal percent,
            DateTime? updatedAt,
            Guid? updatedByUserId,
            Guid auditActorId,
            DateTime auditSince)
        {
            await using var db = TestDatabase.CreateDbContext();
            await db.PlatformSettings
                .Where(settings => settings.Id == EventTicketing.Domain.Entities.PlatformSettings.SingletonId)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(settings => settings.CommissionPercent, percent)
                    .SetProperty(settings => settings.UpdatedAt, updatedAt)
                    .SetProperty(settings => settings.UpdatedByUserId, updatedByUserId),
                    TestContext.Current.CancellationToken);

            await db.AdminAuditLogs
                .Where(log => log.Action == "UpdateCommission"
                    && log.ActorUserId == auditActorId
                    && log.CreatedAt >= auditSince)
                .ExecuteDeleteAsync(TestContext.Current.CancellationToken);
        }

        [Fact]
        public async Task Settings_AnonymousAndNonAdmins_CannotAccessEndpoints()
        {
            var anonymousGet = await AuthHelper.GetAsync(_client, "/api/v1/admin/settings");
            Assert.Equal(HttpStatusCode.Unauthorized, anonymousGet.StatusCode);

            var anonymousPut = await AuthHelper.SendJsonAsync(
                _client,
                HttpMethod.Put,
                "/api/v1/admin/settings/commission",
                new { commissionPercent = 20m });
            Assert.Equal(HttpStatusCode.Unauthorized, anonymousPut.StatusCode);

            var attendee = await AuthHelper.RegisterAttendeeAsync(_client);
            var organizer = await AuthHelper.RegisterOrganizerAsync(_client);

            foreach (var token in new[] { attendee.AccessToken, organizer.AccessToken })
            {
                var get = await AuthHelper.GetAsync(_client, "/api/v1/admin/settings", token);
                Assert.Equal(HttpStatusCode.Forbidden, get.StatusCode);

                var put = await AuthHelper.SendJsonAsync(
                    _client,
                    HttpMethod.Put,
                    "/api/v1/admin/settings/commission",
                    new { commissionPercent = 20m },
                    token);
                Assert.Equal(HttpStatusCode.Forbidden, put.StatusCode);
            }
        }

        [Fact]
        public async Task Settings_GetReportsMainAdminFlagAndListIncludesIsMainAdmin()
        {
            var (mainAdminId, mainAdminEmail) = await GetMainAdminAsync();
            var mainAdminToken = JwtTestHelper.CreateAccessToken(mainAdminId, "Admin");
            var moderator = await CreateNonMainAdminAsync("moderator-settings");

            decimal expectedPercent;
            await using (var db = TestDatabase.CreateDbContext())
            {
                expectedPercent = await db.PlatformSettings
                    .AsNoTracking()
                    .Where(settings => settings.Id == EventTicketing.Domain.Entities.PlatformSettings.SingletonId)
                    .Select(settings => settings.CommissionPercent)
                    .SingleAsync(TestContext.Current.CancellationToken);
            }

            var mainGet = await AuthHelper.GetAsync(_client, "/api/v1/admin/settings", mainAdminToken);
            Assert.Equal(HttpStatusCode.OK, mainGet.StatusCode);
            var mainSettings = await mainGet.Content.ReadFromJsonAsync<PlatformSettingsResponse>(
                cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(expectedPercent, mainSettings!.CommissionPercent);
            Assert.True(mainSettings.IsMainAdmin);

            var moderatorGet = await AuthHelper.GetAsync(_client, "/api/v1/admin/settings", moderator.AccessToken);
            Assert.Equal(HttpStatusCode.OK, moderatorGet.StatusCode);
            var moderatorSettings = await moderatorGet.Content.ReadFromJsonAsync<PlatformSettingsResponse>(
                cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(expectedPercent, moderatorSettings!.CommissionPercent);
            Assert.False(moderatorSettings.IsMainAdmin);

            var searchMain = await AuthHelper.GetAsync(
                _client,
                $"/api/v1/admin/users?q={Uri.EscapeDataString(mainAdminEmail)}",
                moderator.AccessToken);
            Assert.Equal(HttpStatusCode.OK, searchMain.StatusCode);
            var mainPage = await searchMain.Content.ReadFromJsonAsync<CursorPage<AdminUserResponse>>(
                cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(mainPage!.Items.Single(user => user.Id == mainAdminId).IsMainAdmin);

            var searchModerator = await AuthHelper.GetAsync(
                _client,
                $"/api/v1/admin/users?q={Uri.EscapeDataString(moderator.Email)}",
                moderator.AccessToken);
            Assert.Equal(HttpStatusCode.OK, searchModerator.StatusCode);
            var moderatorPage = await searchModerator.Content.ReadFromJsonAsync<CursorPage<AdminUserResponse>>(
                cancellationToken: TestContext.Current.CancellationToken);
            Assert.False(moderatorPage!.Items.Single(user => user.Id == Guid.Parse(moderator.UserId)).IsMainAdmin);

            var moderatorPut = await AuthHelper.SendJsonAsync(
                _client,
                HttpMethod.Put,
                "/api/v1/admin/settings/commission",
                new { commissionPercent = 20m },
                moderator.AccessToken);
            Assert.Equal(HttpStatusCode.Forbidden, moderatorPut.StatusCode);
            var error = await moderatorPut.Content.ReadFromJsonAsync<JsonElement>(
                TestContext.Current.CancellationToken);
            Assert.Equal("forbidden", error.GetProperty("code").GetString());
        }

        [Fact]
        public async Task UpdateCommission_MainAdminUpdatesRateWritesAuditAndSkipsNoOpAudit()
        {
            var (mainAdminId, _) = await GetMainAdminAsync();
            var mainAdminToken = JwtTestHelper.CreateAccessToken(mainAdminId, "Admin");
            var auditSince = DateTime.UtcNow.AddSeconds(-5);

            decimal originalPercent;
            DateTime? originalUpdatedAt;
            Guid? originalUpdatedBy;
            await using (var db = TestDatabase.CreateDbContext())
            {
                var original = await db.PlatformSettings.AsNoTracking()
                    .SingleAsync(settings => settings.Id == EventTicketing.Domain.Entities.PlatformSettings.SingletonId,
                        TestContext.Current.CancellationToken);
                originalPercent = original.CommissionPercent;
                originalUpdatedAt = original.UpdatedAt;
                originalUpdatedBy = original.UpdatedByUserId;
            }

            try
            {
                var update = await AuthHelper.SendJsonAsync(
                    _client,
                    HttpMethod.Put,
                    "/api/v1/admin/settings/commission",
                    new { commissionPercent = 15.5m },
                    mainAdminToken);
                Assert.Equal(HttpStatusCode.OK, update.StatusCode);
                var body = await update.Content.ReadFromJsonAsync<PlatformSettingsResponse>(
                    cancellationToken: TestContext.Current.CancellationToken);
                Assert.Equal(15.5m, body!.CommissionPercent);
                Assert.True(body.IsMainAdmin);

                await using (var db = TestDatabase.CreateDbContext())
                {
                    var persisted = await db.PlatformSettings.AsNoTracking()
                        .SingleAsync(settings => settings.Id == EventTicketing.Domain.Entities.PlatformSettings.SingletonId,
                            TestContext.Current.CancellationToken);
                    Assert.Equal(15.5m, persisted.CommissionPercent);
                    Assert.Equal(mainAdminId, persisted.UpdatedByUserId);
                    Assert.NotNull(persisted.UpdatedAt);

                    var log = await db.AdminAuditLogs.AsNoTracking()
                        .SingleAsync(item => item.Action == "UpdateCommission"
                            && item.ActorUserId == mainAdminId
                            && item.CreatedAt >= auditSince,
                            TestContext.Current.CancellationToken);
                    Assert.Equal(
                        string.Format(
                            CultureInfo.InvariantCulture,
                            "Changed commission rate from {0:0.##}% to {1:0.##}%.",
                            originalPercent,
                            15.5m),
                        log.Details);
                }

                var noOp = await AuthHelper.SendJsonAsync(
                    _client,
                    HttpMethod.Put,
                    "/api/v1/admin/settings/commission",
                    new { commissionPercent = 15.5m },
                    mainAdminToken);
                Assert.Equal(HttpStatusCode.OK, noOp.StatusCode);

                await using (var db = TestDatabase.CreateDbContext())
                {
                    Assert.Equal(1, await db.AdminAuditLogs.CountAsync(
                        item => item.Action == "UpdateCommission"
                            && item.ActorUserId == mainAdminId
                            && item.CreatedAt >= auditSince,
                        TestContext.Current.CancellationToken));
                }
            }
            finally
            {
                await RestoreSettingsAsync(originalPercent, originalUpdatedAt, originalUpdatedBy, mainAdminId, auditSince);
            }
        }

        [Fact]
        public async Task UpdateCommission_RejectsInvalidRatesWithoutChangingValue()
        {
            var (mainAdminId, _) = await GetMainAdminAsync();
            var mainAdminToken = JwtTestHelper.CreateAccessToken(mainAdminId, "Admin");

            decimal initialPercent;
            await using (var db = TestDatabase.CreateDbContext())
            {
                initialPercent = await db.PlatformSettings.AsNoTracking()
                    .Where(settings => settings.Id == EventTicketing.Domain.Entities.PlatformSettings.SingletonId)
                    .Select(settings => settings.CommissionPercent)
                    .SingleAsync(TestContext.Current.CancellationToken);
            }

            foreach (var percent in new[] { 0m, -5m, 9.99m, 50.01m, 100m, 10.125m, 25.555m })
            {
                var response = await AuthHelper.SendJsonAsync(
                    _client,
                    HttpMethod.Put,
                    "/api/v1/admin/settings/commission",
                    new { commissionPercent = percent },
                    mainAdminToken);
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

                if (percent >= 10m && percent <= 50m)
                {
                    var error = await response.Content.ReadFromJsonAsync<JsonElement>(
                        TestContext.Current.CancellationToken);
                    Assert.Equal("validation_failed", error.GetProperty("code").GetString());
                }
            }

            await using var verifyDb = TestDatabase.CreateDbContext();
            var afterPercent = await verifyDb.PlatformSettings.AsNoTracking()
                .Where(settings => settings.Id == EventTicketing.Domain.Entities.PlatformSettings.SingletonId)
                .Select(settings => settings.CommissionPercent)
                .SingleAsync(TestContext.Current.CancellationToken);
            Assert.Equal(initialPercent, afterPercent);
        }

        [Fact]
        public async Task PlatformSettings_DatabaseCheckConstraint_RejectsOutOfRangeRates()
        {
            await using var scope = await SeedTestScope.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
            var cancellationToken = TestContext.Current.CancellationToken;

            PostgresException? caught = null;
            try
            {
                await scope.Db.Database.ExecuteSqlRawAsync(
                    """UPDATE "PlatformSettings" SET "CommissionPercent" = 99 WHERE "Id" = 1""",
                    cancellationToken);
            }
            catch (PostgresException ex) when (ex.SqlState == "23514")
            {
                caught = ex;
            }

            Assert.NotNull(caught);
        }

        [Fact]
        public async Task DemoteMainAdmin_IsForbiddenByConflictGuardAndKeepsAdminRole()
        {
            var (mainAdminId, _) = await GetMainAdminAsync();
            var moderator = await CreateNonMainAdminAsync("main-demoter");

            var demote = await AuthHelper.SendJsonAsync(
                _client,
                HttpMethod.Post,
                $"/api/v1/admin/users/{mainAdminId}/demote-admin",
                token: moderator.AccessToken);
            Assert.Equal(HttpStatusCode.Conflict, demote.StatusCode);
            var error = await demote.Content.ReadFromJsonAsync<JsonElement>(
                TestContext.Current.CancellationToken);
            Assert.Equal("conflict", error.GetProperty("code").GetString());

            await using var db = TestDatabase.CreateDbContext();
            var stillAdminAndMain = await (
                from user in db.Users
                join userRole in db.UserRoles on user.Id equals userRole.UserId
                join role in db.Roles on userRole.RoleId equals role.Id
                where user.Id == mainAdminId && user.IsMainAdmin && role.Name == Role.Admin.ToString()
                select user.Id).AnyAsync(TestContext.Current.CancellationToken);
            Assert.True(stillAdminAndMain);
        }
    }
}
