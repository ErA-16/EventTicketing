using System;
using System.Threading;
using System.Threading.Tasks;
using EventTicketing.Application.DTOs;

namespace EventTicketing.Application.Interfaces
{
    public interface IPlatformSettingsService
    {
        Task<PlatformSettingsResponse> GetAsync(Guid actorUserId, CancellationToken cancellationToken = default);

        Task<PlatformSettingsResponse> UpdateCommissionAsync(Guid actorUserId, decimal commissionPercent, CancellationToken cancellationToken = default);
    }
}
