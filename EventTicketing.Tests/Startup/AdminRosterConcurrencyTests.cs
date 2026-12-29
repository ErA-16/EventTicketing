using EventTicketing.Application.Common;
using EventTicketing.Domain.Enums;
using EventTicketing.Infrastructure.Persistence;
using EventTicketing.Infrastructure.Services;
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
    public sealed class AdminRosterConcurrencyTests
    {
        private static async Task HideAllAdminRolesAsync(SeedTestScope scope, CancellationToken cancellationToken)
        {
            var adminRoleId = await scope.Db.Roles
                .Where(role => role.Name == Role.Admin.ToString())
                .Select(role => role.Id)
                .SingleAsync(cancellationToken);

            await scope.Db.UserRoles
                .Where(userRole => userRole.RoleId == adminRoleId)
                .ExecuteDeleteAsync(cancellationToken);

            await scope.Db.Users
                .Where(user => user.IsMainAdmin)
                .ExecuteUpdateAsync(setters => setters.SetProperty(user => user.IsMainAdmin, false), cancellationToken);
            scope.Db.ChangeTracker.Clear();
        }

        private static async Task<EventTicketing.Infrastructure.Identity.EventTicketingUser> CreateUserAsync(
            SeedTestScope scope,
            string email,
            string? role,
            CancellationToken cancellationToken)
        {
            var user = new EventTicketing.Infrastructure.Identity.EventTicketingUser
            {
                Id = Guid.NewGuid(),
                FirstName = "Roster",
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
        public async Task DemoteAdmin_WhenTargetIsLastAdmin_IsBlocked()
        {
            var cancellationToken = TestContext.Current.CancellationToken;

            await using var scope = await SeedTestScope.CreateAsync(cancellationToken: cancellationToken);
            await HideAllAdminRolesAsync(scope, cancellationToken);

            var actor = await CreateUserAsync(scope, TestRun.NewEmail("roster-actor"), null, cancellationToken);
            var lastAdmin = await CreateUserAsync(scope, TestRun.NewEmail("roster-last-admin"), Role.Admin.ToString(), cancellationToken);
            var service = new AdminUserService(scope.Db, scope.UserManager);

            var exception = await Assert.ThrowsAsync<ConflictException>(
                () => service.DemoteAdminAsync(actor.Id, lastAdmin.Id, cancellationToken));
            Assert.Contains("last Admin", exception.Message);
        }

        [Fact]
        public async Task DemoteAdmin_WhenTargetIsMainAdmin_IsBlockedEvenWithOtherAdmins()
        {
            var cancellationToken = TestContext.Current.CancellationToken;

            await using var scope = await SeedTestScope.CreateAsync(cancellationToken: cancellationToken);
            await HideAllAdminRolesAsync(scope, cancellationToken);

            var actor = await CreateUserAsync(scope, TestRun.NewEmail("main-admin-actor"), Role.Admin.ToString(), cancellationToken);
            var mainAdmin = await CreateUserAsync(scope, TestRun.NewEmail("main-admin-target"), Role.Admin.ToString(), cancellationToken);
            mainAdmin.IsMainAdmin = true;
            await scope.Db.SaveChangesAsync(cancellationToken);

            var service = new AdminUserService(scope.Db, scope.UserManager);
            var exception = await Assert.ThrowsAsync<ConflictException>(
                () => service.DemoteAdminAsync(actor.Id, mainAdmin.Id, cancellationToken));

            Assert.Contains("main admin", exception.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Admin", await scope.UserManager.GetRolesAsync(mainAdmin));
            Assert.True(await scope.Db.Users.AsNoTracking().AnyAsync(
                user => user.Id == mainAdmin.Id && user.IsMainAdmin,
                cancellationToken));
        }

        [Fact]
        public async Task AdminRosterLock_SerializesConcurrentTransactions()
        {
            var cancellationToken = TestContext.Current.CancellationToken;
            await using var firstDb = TestDatabase.CreateDbContext();
            await using var secondDb = TestDatabase.CreateDbContext();

            await using var firstTransaction = await firstDb.Database.BeginTransactionAsync(cancellationToken);
            await PostgresAdvisoryLocks.AcquireAsync(firstDb, PostgresAdvisoryLocks.AdminRosterKey, cancellationToken);

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            await using var secondTransaction = await secondDb.Database.BeginTransactionAsync(cancellationToken);
            var secondAcquire = PostgresAdvisoryLocks.AcquireAsync(secondDb, PostgresAdvisoryLocks.AdminRosterKey, timeout.Token);
            var completedBeforeRelease = await Task.WhenAny(secondAcquire, Task.Delay(TimeSpan.FromMilliseconds(600), cancellationToken));

            Assert.NotSame(secondAcquire, completedBeforeRelease);

            await firstTransaction.CommitAsync(cancellationToken);
            await secondAcquire;
            await secondTransaction.CommitAsync(cancellationToken);
        }
    }
}
