using EventTicketing.Domain.Entities;
using EventTicketing.Domain.Enums;
using EventTicketing.Infrastructure.Identity;
using EventTicketing.Infrastructure.Seed;
using EventTicketing.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace EventTicketing.Tests.Startup
{
    public sealed class DemoSeedingSafetyTests
    {
        private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);

        private static async Task HideExistingDemoFutureAsync(SeedTestScope scope, DateTime now, CancellationToken cancellationToken)
        {
            var knownIds = DemoDataSeeder.LegacyDemoEventIds;
            var past = Utc(now.AddYears(-2));

            await scope.Db.Events
                .Where(e => e.IsDemo
                    || knownIds.Contains(e.Id)
                    || (e.DemoKey != null && e.DemoKey.StartsWith("demo:")))
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(e => e.StartsAt, past),
                    cancellationToken);
        }

        private static async Task<EventTicketingUser> CreateUserAsync(
            SeedTestScope scope,
            string email,
            string? role,
            Guid? id,
            CancellationToken cancellationToken)
        {
            var user = new EventTicketingUser
            {
                Id = id ?? Guid.NewGuid(),
                FirstName = "Demo",
                LastName = "Seed",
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

        private static async Task<Event> AddEventAsync(
            SeedTestScope scope,
            Guid organizerId,
            string title,
            string demoKey,
            DateTime startsAt,
            bool isDemo,
            bool withTicketType,
            CancellationToken cancellationToken,
            Guid? eventId = null)
        {
            var entity = new Event
            {
                Id = eventId ?? Guid.NewGuid(),
                OrganizerId = organizerId,
                Title = title,
                Description = "Seeding safety test event.",
                Venue = "Test Venue",
                StartsAt = Utc(startsAt),
                CreatedAt = Utc(startsAt.AddDays(-30)),
                Status = EventStatus.Published,
                ImagePath = "events/test/cover.jpg",
                IsDemo = isDemo,
                DemoKey = demoKey
            };

            if (withTicketType)
            {
                entity.TicketTypes.Add(new TicketType
                {
                    Id = Guid.NewGuid(),
                    EventId = entity.Id,
                    Name = "General",
                    Price = 12345m,
                    Quantity = 10,
                    SalesOpenAt = Utc(startsAt.AddDays(-1))
                });
            }

            scope.Db.Events.Add(entity);
            await scope.Db.SaveChangesAsync(cancellationToken);
            return entity;
        }

        private static Task<int> CountFutureDemoAsync(SeedTestScope scope, DateTime now, CancellationToken cancellationToken)
        {
            return scope.Db.Events.CountAsync(
                e => e.IsDemo && e.Status == EventStatus.Published && e.StartsAt > now,
                cancellationToken);
        }

        [Fact]
        public async Task DemoSeed_Disabled_DoesNothing()
        {
            var cancellationToken = TestContext.Current.CancellationToken;
            var now = Utc(DateTime.UtcNow);
            var organizerId = Guid.NewGuid();

            await using var scope = await SeedTestScope.CreateAsync(new Dictionary<string, string?>
            {
                ["Seed:DemoSeedEnabled"] = "false",
                ["Seed:DemoOrganizerEmail"] = TestRun.NewEmail("demo-disabled"),
                ["Seed:DemoOrganizerPassword"] = TestRun.Password
            }, cancellationToken);

            var before = await scope.Db.Events.CountAsync(cancellationToken);
            await DemoDataSeeder.SeedAsync(scope.Provider, now, organizerId);
            var after = await scope.Db.Events.CountAsync(cancellationToken);

            Assert.Equal(before, after);
            Assert.Null(await scope.Db.Users.SingleOrDefaultAsync(u => u.Id == organizerId, cancellationToken));
        }

        [Fact]
        public async Task DemoSeed_RequiresPasswordOnlyWhenCreatingOrganizer()
        {
            var cancellationToken = TestContext.Current.CancellationToken;
            var now = Utc(DateTime.UtcNow);
            var email = TestRun.NewEmail("demo-organizer");
            var organizerId = Guid.NewGuid();

            await using var scope = await SeedTestScope.CreateAsync(cancellationToken: cancellationToken);
            await HideExistingDemoFutureAsync(scope, now, cancellationToken);

            scope.Set("Seed:DemoSeedEnabled", "true");
            scope.Set("Seed:DemoOrganizerEmail", email);
            scope.Set("Seed:DemoOrganizerPassword", null);

            await DemoDataSeeder.SeedAsync(scope.Provider, now, organizerId);
            Assert.Null(await scope.Db.Users.SingleOrDefaultAsync(u => u.Id == organizerId, cancellationToken));

            scope.Set("Seed:DemoOrganizerPassword", TestRun.Password);
            await DemoDataSeeder.SeedAsync(scope.Provider, now, organizerId);

            var organizer = await scope.Db.Users.SingleOrDefaultAsync(u => u.Id == organizerId, cancellationToken);
            Assert.NotNull(organizer);
            Assert.Contains("Organizer", await scope.UserManager.GetRolesAsync(organizer));
            Assert.True(await scope.Db.Wallets.AnyAsync(w => w.UserId == organizerId, cancellationToken));
            var futureAfterCreate = await CountFutureDemoAsync(scope, now, cancellationToken);
            Assert.True(futureAfterCreate >= 3);

            scope.Set("Seed:DemoOrganizerPassword", null);
            await DemoDataSeeder.SeedAsync(scope.Provider, now, organizerId);

            Assert.Equal(futureAfterCreate, await CountFutureDemoAsync(scope, now, cancellationToken));
            Assert.Single(await scope.Db.Users.Where(u => u.Email == email).ToListAsync(cancellationToken));
        }

        [Fact]
        public async Task DemoSeed_ExistingNonDemoEmail_IsRefused()
        {
            var cancellationToken = TestContext.Current.CancellationToken;
            var now = Utc(DateTime.UtcNow);
            var email = TestRun.NewEmail("demo-refused");

            await using var scope = await SeedTestScope.CreateAsync(cancellationToken: cancellationToken);
            var existing = await CreateUserAsync(scope, email, Role.Attendee.ToString(), null, cancellationToken);

            scope.Set("Seed:DemoSeedEnabled", "true");
            scope.Set("Seed:DemoOrganizerEmail", email);
            scope.Set("Seed:DemoOrganizerPassword", TestRun.Password);

            await DemoDataSeeder.SeedAsync(scope.Provider, now, Guid.NewGuid());

            Assert.DoesNotContain("Organizer", await scope.UserManager.GetRolesAsync(existing));
            Assert.Empty(await scope.Db.Events.Where(e => e.OrganizerId == existing.Id).ToListAsync(cancellationToken));
        }

        [Fact]
        public async Task DemoSeed_AtLeastThreeFutureEvents_DoesNotAdd()
        {
            var cancellationToken = TestContext.Current.CancellationToken;
            var now = Utc(DateTime.UtcNow);
            var email = TestRun.NewEmail("demo-enough");
            var organizerId = Guid.NewGuid();

            await using var scope = await SeedTestScope.CreateAsync(cancellationToken: cancellationToken);
            await HideExistingDemoFutureAsync(scope, now, cancellationToken);
            var organizer = await CreateUserAsync(scope, email, Role.Organizer.ToString(), organizerId, cancellationToken);

            for (var index = 1; index <= 3; index++)
            {
                await AddEventAsync(
                    scope,
                    organizer.Id,
                    $"Future Demo {index}",
                    $"test:existing:{organizerId:D}:{index}",
                    now.AddMonths(index * 2),
                    isDemo: true,
                    withTicketType: false,
                    cancellationToken);
            }

            scope.Set("Seed:DemoSeedEnabled", "true");
            scope.Set("Seed:DemoOrganizerEmail", email);
            scope.Set("Seed:DemoTopUpSpacingMonths", "4");

            await DemoDataSeeder.SeedAsync(scope.Provider, now, organizerId);

            Assert.Equal(3, await CountFutureDemoAsync(scope, now, cancellationToken));
            Assert.Equal(3, await scope.Db.Events.CountAsync(e => e.OrganizerId == organizerId, cancellationToken));
        }

        [Fact]
        public async Task DemoSeed_TopsUpToMinimumWithoutMutatingExistingDemoEvents()
        {
            var cancellationToken = TestContext.Current.CancellationToken;
            var now = Utc(DateTime.UtcNow);
            var email = TestRun.NewEmail("demo-legacy");
            var organizerId = Guid.NewGuid();
            var legacyEventId = DemoDataSeeder.LegacyDemoEventIds[0];
            var legacyStart = Utc(now.AddMonths(2));

            await using var scope = await SeedTestScope.CreateAsync(cancellationToken: cancellationToken);
            await HideExistingDemoFutureAsync(scope, now, cancellationToken);

            await scope.Db.Tickets.Where(t => t.EventId == legacyEventId).ExecuteDeleteAsync(cancellationToken);
            await scope.Db.Reservations.Where(r => r.EventId == legacyEventId).ExecuteDeleteAsync(cancellationToken);
            await scope.Db.TicketTypes.Where(t => t.EventId == legacyEventId).ExecuteDeleteAsync(cancellationToken);
            await scope.Db.Events.Where(e => e.Id == legacyEventId).ExecuteDeleteAsync(cancellationToken);

            var organizer = await CreateUserAsync(scope, email, Role.Organizer.ToString(), organizerId, cancellationToken);
            var legacy = await AddEventAsync(
                scope,
                organizer.Id,
                "Legacy Fixture Title",
                demoKey: null!,
                legacyStart,
                isDemo: false,
                withTicketType: true,
                cancellationToken,
                eventId: legacyEventId);

            scope.Set("Seed:DemoSeedEnabled", "true");
            scope.Set("Seed:DemoOrganizerEmail", email);
            scope.Set("Seed:DemoTopUpSpacingMonths", "4");

            await DemoDataSeeder.SeedAsync(scope.Provider, now, organizerId);

            var marked = await scope.Db.Events
                .Include(e => e.TicketTypes)
                .SingleAsync(e => e.Id == legacyEventId, cancellationToken);
            Assert.True(marked.IsDemo);
            Assert.Equal($"demo:legacy:{legacyEventId:D}", marked.DemoKey);
            Assert.Equal(legacy.Title, marked.Title);
            Assert.Equal(legacy.StartsAt, marked.StartsAt);
            Assert.Equal(legacy.Status, marked.Status);
            Assert.Equal(12345m, marked.TicketTypes.Single().Price);

            var futureDemoCount = await CountFutureDemoAsync(scope, now, cancellationToken);
            Assert.True(futureDemoCount >= 3);
            var rollingKeys = await scope.Db.Events
                .Where(e => e.DemoKey != null && e.DemoKey.StartsWith("demo:rolling:") && e.StartsAt > now)
                .Select(e => e.DemoKey)
                .ToListAsync(cancellationToken);
            Assert.True(rollingKeys.Count >= 2);
            Assert.Equal(rollingKeys.Count, rollingKeys.Distinct().Count());

            await DemoDataSeeder.SeedAsync(scope.Provider, now, organizerId);
            Assert.Equal(futureDemoCount, await CountFutureDemoAsync(scope, now, cancellationToken));
        }
    }
}
