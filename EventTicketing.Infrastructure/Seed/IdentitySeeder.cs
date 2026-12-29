using EventTicketing.Domain.Entities;
using EventTicketing.Domain.Enums;
using EventTicketing.Infrastructure.Identity;
using EventTicketing.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace EventTicketing.Infrastructure.Seed
{
    public static class IdentitySeeder
    {
        private static async Task EnsureBootstrapMarkerAsync(
            AppDbContext db,
            Guid actorUserId,
            string details,
            CancellationToken cancellationToken = default)
        {
            var alreadyMarked = await db.AdminAuditLogs
                .AnyAsync(log => log.Action == "AdminBootstrap", cancellationToken)
                .ConfigureAwait(false);
            if (alreadyMarked) return;

            db.AdminAuditLogs.Add(new AdminAuditLog
            {
                ActorUserId = actorUserId,
                TargetUserId = actorUserId,
                Action = "AdminBootstrap",
                Details = details
            });
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        private static async Task EnsureMainAdminFlagAsync(
            AppDbContext db,
            EventTicketingUser admin,
            CancellationToken cancellationToken = default)
        {
            if (admin.IsMainAdmin) return;

            var hasMainAdmin = await db.Users
                .AnyAsync(u => u.IsMainAdmin, cancellationToken)
                .ConfigureAwait(false);
            if (hasMainAdmin) return;

            admin.IsMainAdmin = true;
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        private static async Task SeedAdminAsync(IServiceProvider serviceProvider)
        {
            var configuration = serviceProvider.GetRequiredService<IConfiguration>();
            var userManager = serviceProvider.GetRequiredService<UserManager<EventTicketingUser>>();
            var db = serviceProvider.GetRequiredService<AppDbContext>();
            var logger = serviceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("IdentitySeeder");

            var enabled = configuration.GetValue<bool>("Seed:AdminSeedEnabled");
            var bootstrapOnlyWhenNoAdmin = configuration.GetValue("Seed:AdminBootstrapOnlyWhenNoAdmin", true);
            var adminEmail = configuration["Seed:AdminEmail"]?.Trim();
            var adminPassword = configuration["Seed:AdminPassword"];

            if (!enabled)
            {
                if (!string.IsNullOrWhiteSpace(adminEmail) || !string.IsNullOrWhiteSpace(adminPassword))
                {
                    logger.LogInformation("Admin seeding skipped: Seed:AdminSeedEnabled is not enabled.");
                }

                return;
            }

            if (string.IsNullOrWhiteSpace(adminEmail) || string.IsNullOrWhiteSpace(adminPassword))
            {
                logger.LogWarning("Admin seeding skipped: Seed:AdminEmail / Seed:AdminPassword are not configured.");
                return;
            }

            await using var transaction = await PostgresAdvisoryLocks
                .BeginTransactionWithLockAsync(db, PostgresAdvisoryLocks.AdminRosterKey)
                .ConfigureAwait(false);

            if (bootstrapOnlyWhenNoAdmin
                && await db.AdminAuditLogs
                    .AnyAsync(log => log.Action == "AdminBootstrap")
                    .ConfigureAwait(false))
            {
                logger.LogInformation("Admin seeding skipped: one-time bootstrap was already completed.");
                return;
            }

            var adminRole = Role.Admin.ToString();
            var existingUser = await userManager.FindByEmailAsync(adminEmail).ConfigureAwait(false);
            if (existingUser != null)
            {
                if (await userManager.IsInRoleAsync(existingUser, adminRole).ConfigureAwait(false))
                {
                    await EnsureMainAdminFlagAsync(db, existingUser).ConfigureAwait(false);
                    if (bootstrapOnlyWhenNoAdmin)
                    {
                        await EnsureBootstrapMarkerAsync(
                            db,
                            existingUser.Id,
                            "Existing Admin detected; one-time bootstrap consumed.").ConfigureAwait(false);
                    }

                    if (transaction is not null)
                    {
                        await transaction.CommitAsync().ConfigureAwait(false);
                    }

                    logger.LogInformation("Admin seeding skipped: configured admin account already exists.");
                    return;
                }

                logger.LogWarning(
                    "Admin seeding refused: configured email already belongs to an existing account. Admin seeding never promotes existing accounts.");
                return;
            }

            var existingAdmins = await userManager.GetUsersInRoleAsync(adminRole).ConfigureAwait(false);
            if (bootstrapOnlyWhenNoAdmin && existingAdmins.Count > 0)
            {
                var existingAdmin = existingAdmins.OrderBy(user => user.Id).First();
                await EnsureMainAdminFlagAsync(db, existingAdmin).ConfigureAwait(false);
                await EnsureBootstrapMarkerAsync(
                    db,
                    existingAdmin.Id,
                    "Existing Admin detected; one-time bootstrap consumed.").ConfigureAwait(false);
                if (transaction is not null)
                {
                    await transaction.CommitAsync().ConfigureAwait(false);
                }

                logger.LogInformation("Admin seeding skipped: an Admin account already exists.");
                return;
            }

            var admin = new EventTicketingUser
            {
                FirstName = "Admin",
                LastName = "Account",
                UserName = adminEmail,
                Email = adminEmail,
                EmailConfirmed = true
            };

            var createResult = await userManager.CreateAsync(admin, adminPassword).ConfigureAwait(false);
            if (!createResult.Succeeded)
            {
                var errors = string.Join("; ", createResult.Errors.Select(e => e.Description));
                throw new InvalidOperationException($"Admin seeding failed: {errors}");
            }

            var roleResult = await userManager.AddToRoleAsync(admin, adminRole).ConfigureAwait(false);
            if (!roleResult.Succeeded)
            {
                var errors = string.Join("; ", roleResult.Errors.Select(e => e.Description));
                throw new InvalidOperationException($"Admin role assignment failed: {errors}");
            }

            var hasWallet = await db.Wallets.AnyAsync(w => w.UserId == admin.Id).ConfigureAwait(false);
            if (!hasWallet)
            {
                db.Wallets.Add(new Wallet
                {
                    Id = Guid.NewGuid(),
                    UserId = admin.Id,
                    Balance = 0m
                });
            }

            await EnsureMainAdminFlagAsync(db, admin).ConfigureAwait(false);

            await EnsureBootstrapMarkerAsync(
                db,
                admin.Id,
                "Created initial Admin account; one-time bootstrap consumed.").ConfigureAwait(false);

            if (transaction is not null)
            {
                await transaction.CommitAsync().ConfigureAwait(false);
            }

            logger.LogInformation("Seeded initial admin account.");
        }

        internal static async Task SeedRolesAsync(IServiceProvider serviceProvider)
        {
            var roleManager = serviceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();

            foreach (var roleName in Enum.GetNames<Role>())
            {
                if (!await roleManager.RoleExistsAsync(roleName))
                {
                    await roleManager.CreateAsync(new IdentityRole<Guid> { Name = roleName });
                }
            }
        }

        public static async Task SeedAsync(IServiceProvider serviceProvider)
        {
            await SeedRolesAsync(serviceProvider);
            await SeedAdminAsync(serviceProvider);
        }
    }
}
