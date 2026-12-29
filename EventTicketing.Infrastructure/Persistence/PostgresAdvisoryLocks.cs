using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using System.Threading;
using System.Threading.Tasks;

namespace EventTicketing.Infrastructure.Persistence
{
    public static class PostgresAdvisoryLocks
    {
        public const long AdminRosterKey = 48271930561L;
        public const long DemoCalendarKey = 48271930562L;
        public const long PlatformSettingsKey = 48271930563L;

        public static async Task AcquireAsync(
            AppDbContext db,
            long lockKey,
            CancellationToken cancellationToken = default)
        {
            if (db.Database.CurrentTransaction is null)
            {
                throw new InvalidOperationException("An active database transaction is required for advisory locks.");
            }

            await db.Database.ExecuteSqlRawAsync(
                "SELECT pg_advisory_xact_lock({0})",
                new object[] { lockKey },
                cancellationToken).ConfigureAwait(false);
        }

        public static async Task<IDbContextTransaction?> BeginTransactionWithLockAsync(
            AppDbContext db,
            long lockKey,
            CancellationToken cancellationToken = default)
        {
            if (db.Database.CurrentTransaction is not null)
            {
                await AcquireAsync(db, lockKey, cancellationToken).ConfigureAwait(false);
                return null;
            }

            var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await AcquireAsync(db, lockKey, cancellationToken).ConfigureAwait(false);
                return transaction;
            }
            catch
            {
                await transaction.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }
    }
}
