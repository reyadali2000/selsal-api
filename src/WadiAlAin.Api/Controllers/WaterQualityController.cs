using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WadiAlAin.Application.Common.Models;
using WadiAlAin.Application.DTOs.Common;
using WadiAlAin.Application.Interfaces;
using WadiAlAin.Domain.Entities;

namespace WadiAlAin.Api.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    [Authorize]
    public class WaterQualityController : ControllerBase
    {
        private readonly IWaterQualityService _waterService;

        public WaterQualityController(IWaterQualityService waterService)
        {
            _waterService = waterService;
        }

        [HttpGet("logs")]
        public async Task<ActionResult<Result<IEnumerable<WaterQualityReport>>>> GetLogs(
            [FromQuery] int? branchId, 
            [FromQuery] string? category, 
            [FromQuery] string? fromDate, 
            [FromQuery] string? toDate)
        {
            int? effectiveBranchId = GetEffectiveBranchId(branchId);
            var logs = await _waterService.GetLogsAsync(effectiveBranchId, category, fromDate, toDate);
            return Ok(Result<IEnumerable<WaterQualityReport>>.Ok(logs));
        }

        [HttpGet("logs/{id}")]
        public async Task<ActionResult<Result<dynamic>>> GetLogById(int id)
        {
            int? effectiveBranchId = GetEffectiveBranchId(null);
            var res = await _waterService.GetLogByIdAsync(id, effectiveBranchId);
            if (!res.Success)
                return MapFailureResult(res, notFoundOnMissing: true);

            return Ok(res);
        }

        [HttpPost("logs")]
        public async Task<ActionResult<Result<int>>> SaveLog([FromBody] System.Text.Json.JsonElement body)
        {
            var (userId, username, role) = GetAuthenticatedUser();
            int? effectiveBranchId = GetEffectiveBranchId(null);
            var res = await _waterService.SaveLogAsync(body, effectiveBranchId, userId, username, role);
            if (!res.Success)
                return MapFailureResult(res);
            return Ok(res);
        }

        [HttpPut("logs/{id}/status")]
        [HttpPut("logs/{id}/approval")]
        public async Task<ActionResult<Result<bool>>> UpdateLogStatus(int id, [FromBody] System.Text.Json.JsonElement body)
        {
            var (userId, username, role) = GetAuthenticatedUser();
            int? effectiveBranchId = GetEffectiveBranchId(null);
            var res = await _waterService.UpdateLogStatusAsync(id, body, effectiveBranchId, userId, username, role);
            if (!res.Success)
                return MapFailureResult(res, notFoundOnMissing: true);
            return Ok(res);
        }

        [HttpPost("logs/{id}/micro")]
        public async Task<ActionResult<Result<bool>>> SaveMicroResults(int id, [FromBody] System.Text.Json.JsonElement body)
        {
            var (userId, username, role) = GetAuthenticatedUser();
            int? effectiveBranchId = GetEffectiveBranchId(null);
            var res = await _waterService.SaveMicroResultsAsync(id, body, effectiveBranchId, userId, username, role);
            if (!res.Success)
                return MapFailureResult(res, notFoundOnMissing: true);
            return Ok(res);
        }

        [HttpDelete("logs/{id}")]
        public async Task<ActionResult<Result<bool>>> DeleteLog(int id)
        {
            var (userId, username, role) = GetAuthenticatedUser();
            int? effectiveBranchId = GetEffectiveBranchId(null);
            var res = await _waterService.DeleteLogAsync(id, effectiveBranchId, userId, username, role);
            if (!res.Success)
                return MapFailureResult(res, notFoundOnMissing: true);
            return Ok(res);
        }

        [HttpGet("daily-reports")]
        public async Task<ActionResult<Result<IEnumerable<dynamic>>>> GetDailyReports()
        {
            var reports = await _waterService.GetDailyWaterReportsAsync();
            return Ok(Result<IEnumerable<dynamic>>.Ok(reports));
        }

        [HttpPost("daily-reports")]
        public async Task<ActionResult<Result<int>>> SaveDailyReport([FromBody] System.Text.Json.JsonElement body)
        {
            var res = await _waterService.SaveDailyWaterReportAsync(body);
            if (!res.Success)
                return StatusCode(500, res);
            return Ok(res);
        }

        private (int userId, string username, string role) GetAuthenticatedUser()
        {
            int userId = int.TryParse(
                User.FindFirst("id")?.Value ?? User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value,
                out int uid) ? uid : 0;
            string username = User.FindFirst(System.Security.Claims.ClaimTypes.Name)?.Value ?? "Unknown";
            string role = User.FindFirst(System.Security.Claims.ClaimTypes.Role)?.Value ?? "Unknown";
            return (userId, username, role);
        }

        private int? GetEffectiveBranchId(int? requestedBranchId)
        {
            var role = User.FindFirst(System.Security.Claims.ClaimTypes.Role)?.Value ?? "";
            bool isSuperUser = role.Equals("Admin", StringComparison.OrdinalIgnoreCase) ||
                               role.Equals("GeneralManager", StringComparison.OrdinalIgnoreCase);

            var branchClaim = User.FindFirst("branch_id")?.Value;
            if (!isSuperUser && int.TryParse(branchClaim, out int tokenBranchId) && tokenBranchId > 0)
            {
                return tokenBranchId;
            }

            return requestedBranchId;
        }

        private ActionResult<Result<T>> MapFailureResult<T>(Result<T> res, bool notFoundOnMissing = false)
        {
            string msg = res.Message ?? string.Empty;
            if (msg.Contains("غير مصرح") || msg.Contains("لا يملك صلاحية"))
                return StatusCode(403, res);
            if (msg.Contains("تغيرت حالة") || msg.Contains("في حالة نهائية مغلقة") || msg.Contains("انتقال الحالة"))
                return StatusCode(409, res);
            if (notFoundOnMissing && msg.Contains("لم يتم العثور"))
                return NotFound(res);
            return BadRequest(res);
        }
    }
}
