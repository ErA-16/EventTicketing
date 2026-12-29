using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using EventTicketing.Application.Common;
using EventTicketing.Application.DTOs;
using EventTicketing.Application.Interfaces;
using EventTicketing.Domain.Entities;
using EventTicketing.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace EventTicketing.Infrastructure.Services
{
    public class PlatformSettingsService : IPlatformSettingsService
    {
        private readonly AppDbContext _db;

        public PlatformSettingsService(AppDbContext db)
        {
            _db = db;
        }

        public async Task<PlatformSettingsResponse> GetAsync(Guid actorUserId, CancellationToken cancellationToken = default)
        {
            var settings = await _db.PlatformSettings
                .AsNoTracking()
                .SingleOrDefaultAsync(s => s.Id == PlatformSettings.SingletonId, cancellationToken)
                .ConfigureAwait(false)
                ?? throw new ConflictException("Platform settings are not configured.");

            var isMainAdmin = await _db.Users
                .AsNoTracking()
                .AnyAsync(u => u.Id == actorUserId && u.IsMainAdmin, cancellationToken)
                .ConfigureAwait(false);

            return new PlatformSettingsResponse
            {
                CommissionPercent = settings.CommissionPercent,
                IsMainAdmin = isMainAdmin
            };
        }

        public async Task<PlatformSettingsResponse> UpdateCommissionAsync(
            Guid actorUserId,
            decimal commissionPercent,
            CancellationToken cancellationToken = default)
        {
            if (!CommissionRules.IsValidPercent(commissionPercent))
            {
                throw new RequestValidationException(new[]
                {
                    "Commission percent must be between 10 and 50 with at most two decimal places."
                });
            }

            await using var transaction = await PostgresAdvisoryLocks
                .BeginTransactionWithLockAsync(_db, PostgresAdvisoryLocks.PlatformSettingsKey, cancellationToken)
                .ConfigureAwait(false);

            var isMainAdmin = await _db.Users
                .AnyAsync(u => u.Id == actorUserId && u.IsMainAdmin, cancellationToken)
                .ConfigureAwait(false);
            if (!isMainAdmin)
            {
                throw new ForbiddenException("Only the main admin can change the commission rate.");
            }

            var settings = await _db.PlatformSettings
                .SingleOrDefaultAsync(s => s.Id == PlatformSettings.SingletonId, cancellationToken)
                .ConfigureAwait(false)
                ?? throw new ConflictException("Platform settings are not configured.");

            var previousPercent = settings.CommissionPercent;
            if (previousPercent != commissionPercent)
            {
                settings.CommissionPercent = commissionPercent;
                settings.UpdatedAt = DateTime.UtcNow;
                settings.UpdatedByUserId = actorUserId;

                _db.AdminAuditLogs.Add(new AdminAuditLog
                {
                    ActorUserId = actorUserId,
                    Action = "UpdateCommission",
                    Details = string.Format(
                        CultureInfo.InvariantCulture,
                        "Changed commission rate from {0:0.##}% to {1:0.##}%.",
                        previousPercent,
                        commissionPercent)
                });

                await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }

            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }

            return new PlatformSettingsResponse
            {
                CommissionPercent = settings.CommissionPercent,
                IsMainAdmin = true
            };
        }
    }
}
