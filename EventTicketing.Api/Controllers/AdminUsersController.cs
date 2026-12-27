using Asp.Versioning;
using EventTicketing.Application.Common.Pagination;
using EventTicketing.Application.DTOs;
using EventTicketing.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;

namespace EventTicketing.Api.Controllers
{
    [ApiController]
    [ApiVersion("1.0")]
    [Authorize(Roles = "Admin")]
    [Route("api/v{version:apiVersion}/admin/users")]
    public class AdminUsersController : ControllerBase
    {
        private readonly IAdminUserService _adminUserService;

        public AdminUsersController(IAdminUserService adminUserService)
        {
            _adminUserService = adminUserService;
        }

        private bool TryGetUserId(out Guid userId)
        {
            var raw = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
            return Guid.TryParse(raw, out userId);
        }

        [HttpGet]
        [ProducesResponseType(typeof(CursorPage<AdminUserResponse>), StatusCodes.Status200OK)]
        public async Task<IActionResult> GetUsers([FromQuery] AdminUserQuery query, CancellationToken cancellationToken)
        {
            var result = await _adminUserService.GetUsersAsync(query, cancellationToken);
            return Ok(result);
        }

        [HttpPost("{id:guid}/promote-admin")]
        [ProducesResponseType(typeof(AdminUserResponse), StatusCodes.Status200OK)]
        public async Task<IActionResult> PromoteToAdmin([FromRoute] Guid id, CancellationToken cancellationToken)
        {
            if (!TryGetUserId(out var actorUserId)) return Unauthorized();
            var result = await _adminUserService.PromoteToAdminAsync(actorUserId, id, cancellationToken);
            return Ok(result);
        }

        [HttpPost("{id:guid}/demote-admin")]
        [ProducesResponseType(typeof(AdminUserResponse), StatusCodes.Status200OK)]
        public async Task<IActionResult> DemoteAdmin([FromRoute] Guid id, CancellationToken cancellationToken)
        {
            if (!TryGetUserId(out var actorUserId)) return Unauthorized();
            var result = await _adminUserService.DemoteAdminAsync(actorUserId, id, cancellationToken);
            return Ok(result);
        }
    }
}
