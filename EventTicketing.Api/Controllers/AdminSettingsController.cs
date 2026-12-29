using System.Threading;
using System.Threading.Tasks;
using Asp.Versioning;
using EventTicketing.Api.Extensions;
using EventTicketing.Application.DTOs;
using EventTicketing.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace EventTicketing.Api.Controllers
{
    [ApiController]
    [ApiVersion("1.0")]
    [Authorize(Roles = "Admin")]
    [Route("api/v{version:apiVersion}/admin/settings")]
    public class AdminSettingsController : ControllerBase
    {
        private readonly IPlatformSettingsService _platformSettingsService;

        public AdminSettingsController(IPlatformSettingsService platformSettingsService)
        {
            _platformSettingsService = platformSettingsService;
        }

        [HttpGet]
        [ProducesResponseType(typeof(PlatformSettingsResponse), StatusCodes.Status200OK)]
        public async Task<IActionResult> Get(CancellationToken cancellationToken)
        {
            var result = await _platformSettingsService.GetAsync(User.GetUserId(), cancellationToken).ConfigureAwait(false);
            return Ok(result);
        }

        [HttpPut("commission")]
        [ProducesResponseType(typeof(PlatformSettingsResponse), StatusCodes.Status200OK)]
        public async Task<IActionResult> UpdateCommission(
            [FromBody] UpdateCommissionRequest request,
            CancellationToken cancellationToken)
        {
            var result = await _platformSettingsService
                .UpdateCommissionAsync(User.GetUserId(), request.CommissionPercent, cancellationToken)
                .ConfigureAwait(false);
            return Ok(result);
        }
    }
}
