using System;
using System.Threading;
using System.Threading.Tasks;
using EventTicketing.Infrastructure.Seed;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace EventTicketing.Infrastructure.Jobs
{
    public class DemoCalendarTopUpJob : BackgroundService
    {
        private const int MinIntervalMinutes = 5;

        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<DemoCalendarTopUpJob> _logger;
        private readonly TimeSpan _interval;
        private readonly bool _enabled;

        public DemoCalendarTopUpJob(
            IServiceScopeFactory scopeFactory,
            IConfiguration configuration,
            ILogger<DemoCalendarTopUpJob> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
            _enabled = configuration.GetValue("Seed:DemoSeedEnabled", false);

            var intervalMinutes = configuration.GetValue<int?>("Seed:DemoTopUpIntervalMinutes") ?? 60;
            if (intervalMinutes < MinIntervalMinutes)
            {
                throw new InvalidOperationException(
                    $"Seed:DemoTopUpIntervalMinutes must be at least {MinIntervalMinutes}.");
            }

            _interval = TimeSpan.FromMinutes(intervalMinutes);
        }

        private async Task SweepAsync(CancellationToken cancellationToken)
        {
            if (!_enabled)
            {
                return;
            }

            try
            {
                using var scope = _scopeFactory.CreateScope();
                await DemoDataSeeder.SeedAsync(scope.ServiceProvider).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Demo calendar top-up sweep failed.");
            }
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            using var timer = new PeriodicTimer(_interval);
            try
            {
                while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
                {
                    await SweepAsync(stoppingToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
            }
        }
    }
}
