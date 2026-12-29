using EventTicketing.Domain.Entities;
using EventTicketing.Domain.Enums;
using EventTicketing.Infrastructure.Identity;
using EventTicketing.Infrastructure.Seed;
using EventTicketing.Tests.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace EventTicketing.Tests.Startup
{
    public sealed class AdminSeedingSafetyTests
    {
        private static async Task HideExistingAdminsAsync(SeedTestScope scope, CancellationToken cancellationToken)
        {
            var adminRoleId = await scope.Db.Roles
                .Where(role => role.Name == Role.Admin.ToString())
                .Select(role => role.Id)
                .SingleAsync(cancellationToken);

            await scope.Db.UserRoles
                .Where(userRole => userRole.RoleId == adminRoleId)
                .ExecuteDeleteAsync(cancellationToken);

            await scope.Db.AdminAuditLogs
                .Where(log => log.Action == "AdminBootstrap")
                .ExecuteDeleteAsync(cancellationToken);

            await scope.Db.Users
                .Where(user => user.IsMainAdmin)
                .ExecuteUpdateAsync(setters => setters.SetProperty(user => user.IsMainAdmin, false), cancellationToken);
            scope.Db.ChangeTracker.Clear();
        }

        private static async Task<EventTicketingUser> CreateUserAsync(
            SeedTestScope scope,
            string email,
            string? role,
            CancellationToken cancellationToken)
        {
            var user = new EventTicketingUser
            {
                Id = Guid.NewGuid(),
                FirstName = "Seed",
                LastName = "Test",
                UserName = email,
                Email = email,
                EmailConfirmed = true
            };

            var createResult = await scope.UserManager.CreateAsync(user, TestRun.Password);
            Assert.True(createResult.Succeeded, string.Join("; ", createResult.Errors.Select(e => e.Description)));

            if (role is not null)
            {
                var roleResult = await scope.UserManager.AddToRoleAsync(user, role);
                Assert.True(roleResult.Succeeded, string.Join("; ", roleResult.Errors.Select(e => e.Description)));
            }

            return user;
        }

        [Fact]
        public async Task AdminSeed_Disabled_DoesNotCreateAdmin()
        {
            var cancellationToken = TestContext.Current.CancellationToken;
            var email = TestRun.NewEmail("admin-disabled");

            await using var scope = await SeedTestScope.CreateAsync(new Dictionary<string, string?>
            {
                ["Seed:AdminSeedEnabled"] = "false",
                ["Seed:AdminEmail"] = email,
                ["Seed:AdminPassword"] = TestRun.Password
            }, cancellationToken);

            await IdentitySeeder.SeedAsync(scope.Provider);

            Assert.Null(await scope.Db.Users.SingleOrDefaultAsync(u => u.Email == email, cancellationToken));
        }

        [Fact]
        public async Task AdminSeed_ExistingNonAdminEmail_IsRefusedWithoutPromotion()
        {
            var cancellationToken = TestContext.Current.CancellationToken;
            var email = TestRun.NewEmail("admin-refused");

            await using var scope = await SeedTestScope.CreateAsync(cancellationToken: cancellationToken);
            await HideExistingAdminsAsync(scope, cancellationToken);
            var existing = await CreateUserAsync(scope, email, Role.Attendee.ToString(), cancellationToken);

            scope.Set("Seed:AdminSeedEnabled", "true");
            scope.Set("Seed:AdminBootstrapOnlyWhenNoAdmin", "true");
            scope.Set("Seed:AdminEmail", email);
            scope.Set("Seed:AdminPassword", TestRun.Password);

            await IdentitySeeder.SeedAsync(scope.Provider);

            Assert.DoesNotContain("Admin", await scope.UserManager.GetRolesAsync(existing));
            Assert.Contains("Attendee", await scope.UserManager.GetRolesAsync(existing));
            Assert.False(existing.IsMainAdmin);
            Assert.False(await scope.Db.Users.AsNoTracking().AnyAsync(user => user.IsMainAdmin, cancellationToken));
            Assert.Empty(await scope.Db.AdminAuditLogs.Where(log => log.Action == "AdminBootstrap").ToListAsync(cancellationToken));
        }

        [Fact]
        public async Task AdminSeed_OneTimeBootstrap_CreatesConsumesAndBlocksRecreation()
        {
            var cancellationToken = TestContext.Current.CancellationToken;
            var firstEmail = TestRun.NewEmail("admin-first");
            var secondEmail = TestRun.NewEmail("admin-second");

            await using var scope = await SeedTestScope.CreateAsync(cancellationToken: cancellationToken);
            await HideExistingAdminsAsync(scope, cancellationToken);

            scope.Set("Seed:AdminSeedEnabled", "true");
            scope.Set("Seed:AdminBootstrapOnlyWhenNoAdmin", "true");
            scope.Set("Seed:AdminEmail", firstEmail);
            scope.Set("Seed:AdminPassword", TestRun.Password);

            await IdentitySeeder.SeedAsync(scope.Provider);

            var created = await scope.Db.Users.SingleOrDefaultAsync(u => u.Email == firstEmail, cancellationToken);
            Assert.NotNull(created);
            Assert.NotEqual(TestRun.Password, created.PasswordHash);
            Assert.Contains("Admin", await scope.UserManager.GetRolesAsync(created));
            Assert.True(await scope.Db.Users.AsNoTracking().AnyAsync(
                user => user.Id == created.Id && user.IsMainAdmin,
                cancellationToken));
            Assert.Equal(created.Id, await scope.Db.Users.AsNoTracking()
                .Where(user => user.IsMainAdmin)
                .Select(user => user.Id)
                .SingleAsync(cancellationToken));
            Assert.True(await scope.Db.Wallets.AnyAsync(w => w.UserId == created.Id, cancellationToken));
            Assert.Single(await scope.Db.AdminAuditLogs.Where(log => log.Action == "AdminBootstrap").ToListAsync(cancellationToken));

            scope.Set("Seed:AdminEmail", secondEmail);
            await IdentitySeeder.SeedAsync(scope.Provider);
            Assert.Null(await scope.Db.Users.SingleOrDefaultAsync(u => u.Email == secondEmail, cancellationToken));

            var adminRoleId = await scope.Db.Roles
                .Where(role => role.Name == Role.Admin.ToString())
                .Select(role => role.Id)
                .SingleAsync(cancellationToken);

            await scope.Db.UserRoles
                .Where(userRole => userRole.UserId == created.Id && userRole.RoleId == adminRoleId)
                .ExecuteDeleteAsync(cancellationToken);
            await scope.Db.Users
                .Where(user => user.Id == created.Id)
                .ExecuteDeleteAsync(cancellationToken);

            await IdentitySeeder.SeedAsync(scope.Provider);
            Assert.Null(await scope.Db.Users.SingleOrDefaultAsync(u => u.Email == secondEmail, cancellationToken));
            Assert.Single(await scope.Db.AdminAuditLogs.Where(log => log.Action == "AdminBootstrap").ToListAsync(cancellationToken));
        }

        [Fact]
        public async Task AdminSeed_ExistingAdmin_ConsumesBootstrapWithoutPromotion()
        {
            var cancellationToken = TestContext.Current.CancellationToken;
            var existingEmail = TestRun.NewEmail("admin-existing");
            var bootstrapEmail = TestRun.NewEmail("admin-bootstrap-skip");

            await using var scope = await SeedTestScope.CreateAsync(cancellationToken: cancellationToken);
            await HideExistingAdminsAsync(scope, cancellationToken);
            var existing = await CreateUserAsync(scope, existingEmail, Role.Admin.ToString(), cancellationToken);

            scope.Set("Seed:AdminSeedEnabled", "true");
            scope.Set("Seed:AdminBootstrapOnlyWhenNoAdmin", "true");
            scope.Set("Seed:AdminEmail", bootstrapEmail);
            scope.Set("Seed:AdminPassword", TestRun.Password);

            await IdentitySeeder.SeedAsync(scope.Provider);

            Assert.Null(await scope.Db.Users.SingleOrDefaultAsync(u => u.Email == bootstrapEmail, cancellationToken));
            var markers = await scope.Db.AdminAuditLogs
                .Where(log => log.Action == "AdminBootstrap")
                .ToListAsync(cancellationToken);
            Assert.Single(markers);
            Assert.Equal(existing.Id, markers[0].ActorUserId);
            Assert.True(await scope.Db.Users.AsNoTracking().AnyAsync(
                user => user.Id == existing.Id && user.IsMainAdmin,
                cancellationToken));
        }
    }
}
