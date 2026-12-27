using EventTicketing.Application.Common;
using EventTicketing.Application.Interfaces;
using EventTicketing.Domain.Entities;
using EventTicketing.Domain.Enums;
using EventTicketing.Infrastructure.Identity;
using EventTicketing.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace EventTicketing.Infrastructure.Seed
{
    public static class DemoDataSeeder
    {
        private const string DemoOrganizerName = "Demo Nights";

        private static readonly Guid DemoOrganizerId = Guid.Parse("0d3e0000-0000-4000-8000-000000000001");

        private sealed record TicketTierSeed(
            Guid Id,
            string Name,
            decimal Price,
            decimal EarlyBirdPrice,
            int Quantity,
            int EarlyBirdEndsInDays);

        private sealed record EventSeed(
            Guid Id,
            string Title,
            string Description,
            string Venue,
            int StartsInDays,
            int StartHourUtc,
            int CreatedOrder,
            TicketTierSeed[] TicketTypes);

        internal static IReadOnlyList<Guid> LegacyDemoEventIds =>
            BuildEventSeeds().Select(seed => seed.Id).ToArray();

        private static DateTime BuildStartsAt(DateTime now, int days, int hourUtc)
        {
            return DateTime.SpecifyKind(
                now.Date.AddDays(days).AddHours(hourUtc),
                DateTimeKind.Utc);
        }

        private static EventSeed[] BuildEventSeeds()
        {
            return new[]
            {
                new EventSeed(
                    Guid.Parse("0d3e0000-0000-4000-8000-000000000101"),
                    "Neon Frequency",
                    "A rooftop night of Afrobeats, amapiano and neon-lit skyline sets. Three rooms, one skyline, zero dull moments.",
                    "Victoria Island Rooftop, Lagos",
                    46,
                    19,
                    1,
                    new[]
                    {
                        new TicketTierSeed(Guid.Parse("0d3e0000-0000-4000-8000-000000000201"), "First Wave", 15000m, 12000m, 100, 14),
                        new TicketTierSeed(Guid.Parse("0d3e0000-0000-4000-8000-000000000202"), "General Floor", 25000m, 25000m, 70, 0),
                        new TicketTierSeed(Guid.Parse("0d3e0000-0000-4000-8000-000000000203"), "Backstage", 65000m, 65000m, 30, 0)
                    }),
                new EventSeed(
                    Guid.Parse("0d3e0000-0000-4000-8000-000000000102"),
                    "Punchline Abuja: After Dark",
                    "Stand-up's sharpest voices take the mic for a late-night comedy run in Abuja. Front row is close. Meet-and-greet is closer.",
                    "Transcorp Hilton, Abuja",
                    110,
                    18,
                    2,
                    new[]
                    {
                        new TicketTierSeed(Guid.Parse("0d3e0000-0000-4000-8000-000000000211"), "Back Row", 10000m, 8000m, 100, 21),
                        new TicketTierSeed(Guid.Parse("0d3e0000-0000-4000-8000-000000000212"), "Front Row", 25000m, 25000m, 70, 0),
                        new TicketTierSeed(Guid.Parse("0d3e0000-0000-4000-8000-000000000213"), "Meet & Greet", 45000m, 45000m, 30, 0)
                    }),
                new EventSeed(
                    Guid.Parse("0d3e0000-0000-4000-8000-000000000103"),
                    "Sunset Ritual",
                    "Golden-hour DJ sets by the water, local food stalls and a slow transition into the night. Bring a friend; stay for the last record.",
                    "Bonny Island Waterfront, Port Harcourt",
                    187,
                    16,
                    3,
                    new[]
                    {
                        new TicketTierSeed(Guid.Parse("0d3e0000-0000-4000-8000-000000000221"), "Early Entry", 8000m, 6500m, 100, 30),
                        new TicketTierSeed(Guid.Parse("0d3e0000-0000-4000-8000-000000000222"), "Sunset Pass", 18000m, 18000m, 70, 0),
                        new TicketTierSeed(Guid.Parse("0d3e0000-0000-4000-8000-000000000223"), "Cabana Access", 55000m, 55000m, 30, 0)
                    }),
                new EventSeed(
                    Guid.Parse("0d3e0000-0000-4000-8000-000000000104"),
                    "Headphone Party Lagos",
                    "Silent disco on the sand. Three channels, one headset and a beach full of people dancing to different songs. VIP booths include bottle service.",
                    "Landmark Beach, Lagos",
                    245,
                    17,
                    4,
                    new[]
                    {
                        new TicketTierSeed(Guid.Parse("0d3e0000-0000-4000-8000-000000000231"), "Early Headset", 8000m, 6000m, 100, 45),
                        new TicketTierSeed(Guid.Parse("0d3e0000-0000-4000-8000-000000000232"), "Headset + Drink", 15000m, 15000m, 70, 0),
                        new TicketTierSeed(Guid.Parse("0d3e0000-0000-4000-8000-000000000233"), "VIP Booth", 45000m, 45000m, 30, 0)
                    }),
                new EventSeed(
                    Guid.Parse("0d3e0000-0000-4000-8000-000000000105"),
                    "Culture Yard",
                    "Art, food, fashion and sound in one open-air yard. A full-day showcase for Enugu's makers, storytellers and selectors.",
                    "Milliken Hill Yard, Enugu",
                    334,
                    14,
                    5,
                    new[]
                    {
                        new TicketTierSeed(Guid.Parse("0d3e0000-0000-4000-8000-000000000241"), "Community", 5000m, 4000m, 100, 60),
                        new TicketTierSeed(Guid.Parse("0d3e0000-0000-4000-8000-000000000242"), "Culture Pass", 15000m, 15000m, 70, 0),
                        new TicketTierSeed(Guid.Parse("0d3e0000-0000-4000-8000-000000000243"), "Collector's Circle", 40000m, 40000m, 30, 0)
                    })
            };
        }

        private static async Task<(EventTicketingUser? User, bool Changed)> EnsureOrganizerAsync(
            IServiceProvider serviceProvider,
            AppDbContext db,
            string email,
            string? password,
            Guid organizerId)
        {
            var userManager = serviceProvider.GetRequiredService<UserManager<EventTicketingUser>>();
            var logger = serviceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("DemoDataSeeder");
            var user = await userManager.FindByEmailAsync(email);
            var changed = false;

            if (user is null)
            {
                if (string.IsNullOrWhiteSpace(password))
                {
                    logger.LogWarning("Demo data seeding skipped: Seed:DemoOrganizerPassword is required to create the demo organizer.");
                    return (null, false);
                }

                user = new EventTicketingUser
                {
                    Id = organizerId,
                    FirstName = string.Empty,
                    LastName = string.Empty,
                    OrganizationName = DemoOrganizerName,
                    UserName = email,
                    Email = email,
                    EmailConfirmed = true
                };

                var createResult = await userManager.CreateAsync(user, password);
                if (!createResult.Succeeded)
                {
                    var errors = string.Join("; ", createResult.Errors.Select(error => error.Description));
                    throw new InvalidOperationException($"Demo organizer seeding failed: {errors}");
                }

                changed = true;
                logger.LogInformation("Seeded demo organizer account.");
            }
            else
            {
                if (user.Id != organizerId)
                {
                    logger.LogWarning("Demo organizer seeding refused: configured email belongs to an existing non-demo account.");
                    return (null, false);
                }

                if (string.IsNullOrWhiteSpace(user.OrganizationName))
                {
                    user.OrganizationName = DemoOrganizerName;
                    var updateResult = await userManager.UpdateAsync(user);
                    if (!updateResult.Succeeded)
                    {
                        var errors = string.Join("; ", updateResult.Errors.Select(error => error.Description));
                        throw new InvalidOperationException($"Demo organizer update failed: {errors}");
                    }

                    changed = true;
                }
            }

            var organizerRole = Role.Organizer.ToString();
            if (!await userManager.IsInRoleAsync(user, organizerRole))
            {
                var roleResult = await userManager.AddToRoleAsync(user, organizerRole);
                if (!roleResult.Succeeded)
                {
                    var errors = string.Join("; ", roleResult.Errors.Select(error => error.Description));
                    throw new InvalidOperationException($"Demo organizer role seeding failed: {errors}");
                }

                changed = true;
            }

            var hasWallet = await db.Wallets.AnyAsync(w => w.UserId == user.Id);
            if (!hasWallet)
            {
                db.Wallets.Add(new Wallet
                {
                    Id = Guid.NewGuid(),
                    UserId = user.Id,
                    Balance = 0m
                });
                await db.SaveChangesAsync();
                changed = true;
            }

            return (user, changed);
        }

        private static string GetCoverKey(Guid eventId)
        {
            return $"events/{eventId}/cover.jpg";
        }

        private static string BuildDemoKey(Guid eventId) => $"demo:legacy:{eventId:D}";

        private static Guid DeterministicGuid(string value)
        {
            var bytes = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value));
            var guidBytes = new byte[16];
            Array.Copy(bytes, guidBytes, 16);
            return new Guid(guidBytes);
        }

        private static async Task<bool> MarkExistingDemoAsync(AppDbContext db, Guid eventId, string demoKey)
        {
            var eventEntity = await db.Events.FirstOrDefaultAsync(e => e.Id == eventId);
            if (eventEntity is null) return false;

            var changed = false;
            if (!eventEntity.IsDemo)
            {
                eventEntity.IsDemo = true;
                changed = true;
            }

            if (string.IsNullOrWhiteSpace(eventEntity.DemoKey))
            {
                eventEntity.DemoKey = demoKey;
                changed = true;
            }

            if (changed)
            {
                await db.SaveChangesAsync();
            }

            return changed;
        }

        private static async Task<bool> EnsureMinimumFutureDemoEventsAsync(
            IServiceProvider serviceProvider,
            AppDbContext db,
            EventTicketingUser organizer,
            DateTime now,
            int spacingMonths)
        {
            var logger = serviceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("DemoDataSeeder");

            var knownDemoIds = BuildEventSeeds().Select(s => s.Id).ToList();
            var markedAny = false;
            foreach (var id in knownDemoIds)
            {
                if (await MarkExistingDemoAsync(db, id, BuildDemoKey(id)))
                {
                    markedAny = true;
                }
            }

            var futureDemoCount = await db.Events.CountAsync(e =>
                (e.IsDemo || knownDemoIds.Contains(e.Id))
                && e.Status == EventStatus.Published
                && e.StartsAt > now);

            if (futureDemoCount >= 3)
            {
                return markedAny;
            }

            var latestDemoStart = await db.Events
                .Where(e => e.IsDemo || knownDemoIds.Contains(e.Id))
                .OrderByDescending(e => e.StartsAt)
                .Select(e => (DateTime?)e.StartsAt)
                .FirstOrDefaultAsync();

            var nextStart = (latestDemoStart ?? now).Date.AddMonths(spacingMonths).AddHours(18);
            if (nextStart <= now)
            {
                nextStart = now.Date.AddDays(14).AddHours(18);
            }

            var templates = BuildEventSeeds();
            var created = 0;
            var toCreate = 3 - futureDemoCount;
            var index = 0;
            while (created < toCreate && index < 50)
            {
                var slot = nextStart.AddMonths(spacingMonths * index);
                var demoKey = $"demo:rolling:{slot:yyyy-MM}";
                var exists = await db.Events.AnyAsync(e => e.DemoKey == demoKey);
                if (exists)
                {
                    index++;
                    continue;
                }

                var template = templates[index % templates.Length];
                var eventId = DeterministicGuid(demoKey);
                var eventEntity = new Event
                {
                    Id = eventId,
                    OrganizerId = organizer.Id,
                    Title = template.Title,
                    Description = template.Description,
                    Venue = template.Venue,
                    StartsAt = DateTime.SpecifyKind(slot, DateTimeKind.Utc),
                    CreatedAt = now.AddSeconds(-index - 1),
                    Status = EventStatus.Published,
                    ImagePath = GetCoverKey(eventId),
                    IsDemo = true,
                    DemoKey = demoKey
                };

                var salesOpenAt = now.AddDays(-1);
                for (var tierIndex = 0; tierIndex < template.TicketTypes.Length; tierIndex++)
                {
                    var tier = template.TicketTypes[tierIndex];
                    eventEntity.TicketTypes.Add(new TicketType
                    {
                        Id = DeterministicGuid($"{demoKey}:tier:{tierIndex}"),
                        EventId = eventId,
                        Name = tier.Name,
                        Price = tier.Price,
                        EarlyBirdPrice = tier.EarlyBirdPrice < tier.Price ? tier.EarlyBirdPrice : null,
                        EarlyBirdEndsAt = tier.EarlyBirdPrice < tier.Price ? now.AddDays(tier.EarlyBirdEndsInDays) : null,
                        Quantity = tier.Quantity,
                        SalesOpenAt = salesOpenAt
                    });
                }

                db.Events.Add(eventEntity);
                await db.SaveChangesAsync();
                logger.LogInformation("Seeded rolling demo event {DemoKey} at {StartsAt}.", demoKey, eventEntity.StartsAt);
                created++;
                index++;
            }

            return created > 0 || markedAny;
        }

        public static Task SeedAsync(IServiceProvider serviceProvider)
        {
            return SeedAsync(serviceProvider, DateTime.UtcNow, DemoOrganizerId);
        }

        internal static async Task SeedAsync(
            IServiceProvider serviceProvider,
            DateTime now,
            Guid organizerId)
        {
            var configuration = serviceProvider.GetRequiredService<IConfiguration>();
            var db = serviceProvider.GetRequiredService<AppDbContext>();
            var logger = serviceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("DemoDataSeeder");

            var enabled = configuration.GetValue("Seed:DemoSeedEnabled", false);
            if (!enabled)
            {
                logger.LogInformation("Demo data seeding skipped: Seed:DemoSeedEnabled is disabled.");
                return;
            }

            var spacingMonths = configuration.GetValue("Seed:DemoTopUpSpacingMonths", 4);
            if (spacingMonths < 1)
            {
                throw new InvalidOperationException("Seed:DemoTopUpSpacingMonths must be at least 1.");
            }

            var email = configuration["Seed:DemoOrganizerEmail"]?.Trim();
            if (string.IsNullOrWhiteSpace(email))
            {
                logger.LogWarning("Demo data seeding skipped: Seed:DemoOrganizerEmail is not configured.");
                return;
            }

            var password = configuration["Seed:DemoOrganizerPassword"];

            await using var transaction = await PostgresAdvisoryLocks
                .BeginTransactionWithLockAsync(db, PostgresAdvisoryLocks.DemoCalendarKey)
                .ConfigureAwait(false);

            var (organizer, organizerChanged) = await EnsureOrganizerAsync(
                serviceProvider,
                db,
                email,
                password,
                organizerId).ConfigureAwait(false);
            if (organizer is null)
            {
                return;
            }

            var calendarChanged = await EnsureMinimumFutureDemoEventsAsync(
                serviceProvider,
                db,
                organizer,
                now,
                spacingMonths).ConfigureAwait(false);

            if (transaction is not null)
            {
                await transaction.CommitAsync().ConfigureAwait(false);
            }

            if (!organizerChanged && !calendarChanged)
            {
                return;
            }

            var cache = serviceProvider.GetRequiredService<ICacheService>();
            try
            {
                await cache.RemoveByPrefixAsync(CacheKeys.ListPrefix);
                await cache.RemoveByPrefixAsync(CacheKeys.DetailPrefix);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Demo data seeded but cache invalidation failed.");
            }
        }
    }
}
