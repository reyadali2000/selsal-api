using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using WadiAlAin.Application.Common.Models;
using WadiAlAin.Application.DTOs.Auth;
using WadiAlAin.Application.Interfaces;
using WadiAlAin.Domain.Entities;

namespace WadiAlAin.Api.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class AuthController : ControllerBase
    {
        private readonly IAuthService _authService;

        public AuthController(IAuthService authService)
        {
            _authService = authService;
        }

        [AllowAnonymous]
        [HttpGet("ping")]
        public ActionResult<Result<string>> Ping()
        {
            return Ok(Result<string>.Ok("سيرفر الجودة وقاعدة البيانات يعملان بنجاح.", "نجح الاتصال"));
        }

        [AllowAnonymous]
        [EnableRateLimiting("login")]
        [HttpPost("login")]
        public async Task<ActionResult<Result<LoginResponse>>> Login([FromBody] LoginRequest request)
        {
            var res = await _authService.LoginAsync(request);
            if (!res.Success)
            {
                return Unauthorized(Result<LoginResponse>.Fail(res.Message));
            }
            return Ok(Result<LoginResponse>.Ok(res));
        }

        [Authorize]
        [HttpGet("me")]
        public async Task<ActionResult<Result<UserDto>>> GetCurrentUser()
        {
            var userIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!int.TryParse(userIdStr, out var userId))
                return Unauthorized(Result<UserDto>.Fail("مستخدم غير صالح."));

            var res = await _authService.GetCurrentUserAsync(userId);
            if (!res.Success)
                return NotFound(res);
            return Ok(res);
        }

        [Authorize]
        [HttpPost("change-password")]
        public async Task<ActionResult<Result<bool>>> ChangePassword([FromBody] ChangePasswordRequest req)
        {
            var userIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!int.TryParse(userIdStr, out var userId))
                return Unauthorized(Result<bool>.Fail("غير مصرح."));

            var res = await _authService.ChangePasswordAsync(userId, req);
            if (!res.Success)
                return BadRequest(res);
            return Ok(res);
        }

        [Authorize]
        [HttpGet("signature")]
        public async Task<ActionResult<Result<UserSignatureDto>>> GetSignature()
        {
            var userIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!int.TryParse(userIdStr, out var userId))
                return Unauthorized(Result<UserSignatureDto>.Fail("غير مصرح."));

            var res = await _authService.GetSignatureAsync(userId);
            return Ok(res);
        }

        [Authorize]
        [HttpGet("users/{userId}/signature")]
        public async Task<ActionResult<Result<UserSignatureDto?>>> GetUserSignature(int userId)
        {
            var (actorUserId, _, role) = GetAuthenticatedUser();
            if (actorUserId <= 0)
                return Unauthorized(Result<UserSignatureDto?>.Fail("غير مصرح."));

            var res = await _authService.GetUserSignatureAsync(actorUserId, role, userId);
            if (!res.Success)
                return MapFailureResult(res);
            return Ok(res);
        }

        [Authorize]
        [HttpPost("signature")]
        public async Task<ActionResult<Result<bool>>> SaveSignature([FromBody] UserSignatureDto sig)
        {
            var (userId, _, role) = GetAuthenticatedUser();
            if (userId <= 0)
                return Unauthorized(Result<bool>.Fail("غير مصرح."));

            var targetUserId = (sig.UserId > 0) ? sig.UserId : userId;
            var res = await _authService.SaveSignatureAsync(userId, role, targetUserId, sig);
            if (!res.Success)
                return MapFailureResult(res);
            return Ok(res);
        }

        [Authorize]
        [HttpDelete("signature")]
        public async Task<ActionResult<Result<bool>>> DeleteSignature([FromQuery] int? userId)
        {
            var (currentUserId, _, role) = GetAuthenticatedUser();
            if (currentUserId <= 0)
                return Unauthorized(Result<bool>.Fail("غير مصرح."));

            int targetUserId = (userId.HasValue && userId.Value > 0) ? userId.Value : currentUserId;
            var res = await _authService.DeleteSignatureAsync(currentUserId, role, targetUserId);
            if (!res.Success)
                return MapFailureResult(res);
            return Ok(res);
        }

        [Authorize]
        [HttpGet("signers")]
        public async Task<ActionResult<Result<IEnumerable<dynamic>>>> GetSignerDirectory()
        {
            var (userId, _, role) = GetAuthenticatedUser();
            if (userId <= 0)
                return Unauthorized(Result<IEnumerable<dynamic>>.Fail("غير مصرح."));

            var res = await _authService.GetSignerDirectoryAsync(userId, role);
            if (!res.Success)
                return MapFailureResult(res);
            return Ok(res);
        }

        [Authorize]
        [HttpGet("users")]
        public async Task<ActionResult<Result<IEnumerable<dynamic>>>> GetAllUsers([FromQuery] int? branchId)
        {
            var (userId, _, role) = GetAuthenticatedUser();
            if (userId <= 0)
                return Unauthorized(Result<IEnumerable<dynamic>>.Fail("غير مصرح."));

            int? effectiveBranchId = GetEffectiveBranchId(branchId);
            var res = await _authService.GetAllUsersAsync(userId, role, effectiveBranchId);
            if (!res.Success)
                return MapFailureResult(res);
            return Ok(res);
        }

        [Authorize]
        [HttpPost("users")]
        public async Task<ActionResult<Result<int>>> SaveUser([FromBody] JsonElement body)
        {
            var (userId, _, role) = GetAuthenticatedUser();
            if (userId <= 0)
                return Unauthorized(Result<int>.Fail("غير مصرح."));

            var res = await _authService.SaveUserAsync(userId, role, body);
            if (!res.Success)
                return MapFailureResult(res);
            return Ok(res);
        }

        [Authorize]
        [HttpPut("users/{id}/toggle-active")]
        public async Task<ActionResult<Result<bool>>> ToggleUserActive(int id, [FromBody] JsonElement body)
        {
            var (userId, _, role) = GetAuthenticatedUser();
            if (userId <= 0)
                return Unauthorized(Result<bool>.Fail("غير مصرح."));

            var res = await _authService.ToggleUserActiveAsync(userId, role, id, body);
            if (!res.Success)
                return MapFailureResult(res);
            return Ok(res);
        }

        [Authorize]
        [HttpGet("roles")]
        public async Task<ActionResult<Result<IEnumerable<Role>>>> GetAllRoles()
        {
            var roles = await _authService.GetAllRolesAsync();
            return Ok(Result<IEnumerable<Role>>.Ok(roles));
        }

        [Authorize]
        [HttpPost("roles")]
        public async Task<ActionResult<Result<bool>>> SaveRole([FromBody] JsonElement body)
        {
            var (userId, _, role) = GetAuthenticatedUser();
            if (userId <= 0)
                return Unauthorized(Result<bool>.Fail("غير مصرح."));

            var res = await _authService.SaveRoleAsync(userId, role, body);
            if (!res.Success)
                return MapFailureResult(res);
            return Ok(res);
        }

        [Authorize]
        [HttpDelete("roles/{id}")]
        public async Task<ActionResult<Result<bool>>> DeleteRole(int id)
        {
            var (userId, _, role) = GetAuthenticatedUser();
            if (userId <= 0)
                return Unauthorized(Result<bool>.Fail("غير مصرح."));

            var res = await _authService.DeleteRoleAsync(userId, role, id);
            if (!res.Success)
                return MapFailureResult(res);
            return Ok(res);
        }

        private (int userId, string username, string role) GetAuthenticatedUser()
        {
            int userId = int.TryParse(
                User.FindFirst("id")?.Value ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value,
                out int uid) ? uid : 0;
            string username = User.FindFirst(ClaimTypes.Name)?.Value ?? "Unknown";
            string role = User.FindFirst(ClaimTypes.Role)?.Value ?? "Unknown";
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

        private ActionResult<Result<T>> MapFailureResult<T>(Result<T> res)
        {
            string msg = res.Message ?? string.Empty;
            if (msg.Contains("غير مصرح") || msg.Contains("لا يملك صلاحية"))
                return StatusCode(403, res);
            return BadRequest(res);
        }
    }
}
