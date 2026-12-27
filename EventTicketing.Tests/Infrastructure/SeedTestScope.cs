using EventTicketing.Application.Interfaces;
using EventTicketing.Domain.Enums;
using EventTicketing.Infrastructure.Identity;
using EventTicketing.Infrastructure.Persistence;
using EventTicketing.Infrastructure.Seed;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace EventTicketing.Tests.Infrastructure
{
    public sealed class SeedTestScope : IAsyncDisposable
    {
        private readonly ServiceProvider _provider;
        private readonly IServiceScope _scope;
        private readonly Dictionary<string, string?> _values;
        private bool _disposed;

        private SeedTestScope(
            ServiceProvider provider,
            IServiceScope scope,
            Dictionary<string, string?> values,
            IConfigurationRoot configuration,
            AppDbContext db,
            IDbContextTransaction transaction)
        {
            _provider = provider;
            _scope = scope;
            _values = values;
            Configuration = configuration;
            Db = db;
            Transaction = transaction;
        }

        public IServiceProvider Provider => _scope.ServiceProvider;
        public IConfigurationRoot Configuration { get; }
        public AppDbContext Db { get; }
        public IDbContextTransaction Transaction { get; }
        public UserManager<EventTicketingUser> UserManager => Provider.GetRequiredService<UserManager<EventTicketingUser>>();
        public RoleManager<IdentityRole<Guid>> RoleManager => Provider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();

        public void Set(string key, string? value)
        {
            _values[key] = value;
            Configuration[key] = value;
        }

        public static async Task<SeedTestScope> CreateAsync(
            Dictionary<string, string?>? values = null,
            CancellationToken cancellationToken = default)
        {
            var settings = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            if (values is not null)
            {
                foreach (var pair in values)
                {
                    settings[pair.Key] = pair.Value;
                }
            }

            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(settings)
                .Build();

            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<IConfiguration>(configuration);
            services.AddDbContext<AppDbContext>(options => options.UseNpgsql(TestDatabase.ConnectionString));
            services.AddIdentityCore<EventTicketingUser>(options =>
            {
                options.User.RequireUniqueEmail = true;
                options.SignIn.RequireConfirmedEmail = false;
                options.Password.RequiredLength = 8;
                options.Password.RequireUppercase = true;
                options.Password.RequireLowercase = true;
                options.Password.RequireDigit = true;
                options.Password.RequireNonAlphanumeric = true;
            })
            .AddRoles<IdentityRole<Guid>>()
            .AddEntityFrameworkStores<AppDbContext>();
            services.AddSingleton<ICacheService, FakeCacheService>();

            var provider = services.BuildServiceProvider();
            var scope = provider.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                await IdentitySeeder.SeedRolesAsync(scope.ServiceProvider).ConfigureAwait(false);
                return new SeedTestScope(provider, scope, settings, configuration, db, transaction);
            }
            catch
            {
                await transaction.DisposeAsync().ConfigureAwait(false);
                scope.Dispose();
                provider.Dispose();
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;

            _disposed = true;
            await Transaction.RollbackAsync().ConfigureAwait(false);
            await Transaction.DisposeAsync().ConfigureAwait(false);
            _scope.Dispose();
            _provider.Dispose();
        }
    }
}
