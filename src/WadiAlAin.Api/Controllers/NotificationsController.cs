using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WadiAlAin.Application.Common.Models;
using WadiAlAin.Application.Interfaces;

namespace WadiAlAin.Api.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    [Authorize]
    public class NotificationsController : ControllerBase
    {
        private readonly INotificationsService _notificationsService;

        public NotificationsController(INotificationsService notificationsService)
        {
            _notificationsService = notificationsService;
        }

        [HttpGet]
        public async Task<ActionResult<Result<IEnumerable<dynamic>>>> GetNotifications(
            [FromQuery] string? targetRole, 
            [FromQuery] string? role,
            [FromQuery] int? branchId, 
            [FromQuery] bool? isRead)
        {
            var (_, _, authRole) = GetAuthenticatedUser();
            var effectiveRole = !string.IsNullOrWhiteSpace(targetRole)
                ? targetRole
                : (!string.IsNullOrWhiteSpace(role) ? role : authRole);
            var effectiveBranchId = GetEffectiveBranchId(branchId);

            var notifs = await _notificationsService.GetNotificationsAsync(effectiveRole, effectiveBranchId, isRead);
            return Ok(Result<IEnumerable<dynamic>>.Ok(notifs));
        }

        [HttpGet("unread-count")]
        public async Task<ActionResult<Result<int>>> GetUnreadCount(
            [FromQuery] string? role, 
            [FromQuery] string? targetRole,
            [FromQuery] int? branchId)
        {
            var (_, _, authRole) = GetAuthenticatedUser();
            var effectiveRole = !string.IsNullOrWhiteSpace(targetRole)
                ? targetRole
                : (!string.IsNullOrWhiteSpace(role) ? role : authRole);
            var effectiveBranchId = GetEffectiveBranchId(branchId);

            var res = await _notificationsService.GetUnreadCountAsync(effectiveRole, effectiveBranchId);
            return Ok(res);
        }

        [HttpPost]
        public async Task<ActionResult<Result<int>>> CreateNotification([FromBody] JsonElement body)
        {
            var res = await _notificationsService.CreateNotificationAsync(body);
            if (!res.Success)
                return BadRequest(res);
            return Ok(res);
        }

        [HttpPut("{id}/read")]
        public async Task<ActionResult<Result<bool>>> MarkAsRead(int id)
        {
            var res = await _notificationsService.MarkAsReadAsync(id);
            if (!res.Success)
                return NotFound(res);
            return Ok(res);
        }

        [HttpPut("read-all")]
        public async Task<ActionResult<Result<bool>>> MarkAllAsRead(
            [FromQuery] string? role, 
            [FromQuery] string? targetRole,
            [FromQuery] int? branchId)
        {
            var (_, _, authRole) = GetAuthenticatedUser();
            var effectiveRole = !string.IsNullOrWhiteSpace(targetRole)
                ? targetRole
                : (!string.IsNullOrWhiteSpace(role) ? role : authRole);
            var effectiveBranchId = GetEffectiveBranchId(branchId);

            var res = await _notificationsService.MarkAllAsReadAsync(effectiveRole, effectiveBranchId);
            return Ok(res);
        }

        private (int userId, string username, string? role) GetAuthenticatedUser()
        {
            int userId = int.TryParse(User.FindFirst("id")?.Value ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out int uid) ? uid : 0;
            string username = User.FindFirst(ClaimTypes.Name)?.Value ?? "Unknown";
            string? role = User.FindFirst(ClaimTypes.Role)?.Value;
            return (userId, username, role);
        }

        private int? GetEffectiveBranchId(int? requestedBranchId)
        {
            var role = User.FindFirst(ClaimTypes.Role)?.Value ?? "";
            bool isSuperUser = role.Equals("Admin", StringComparison.OrdinalIgnoreCase) ||
                               role.Equals("GeneralManager", StringComparison.OrdinalIgnoreCase);

            var branchClaim = User.FindFirst("branch_id")?.Value;
            if (!isSuperUser && int.TryParse(branchClaim, out int tokenBranchId) && tokenBranchId > 0)
            {
                return tokenBranchId;
            }

            return requestedBranchId;
        }

        [HttpDelete("{id}")]
        public async Task<ActionResult<Result<bool>>> DeleteNotification(int id)
        {
            var res = await _notificationsService.DeleteNotificationAsync(id);
            if (!res.Success)
                return NotFound(res);
            return Ok(res);
        }
    }
}
