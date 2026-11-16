using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WadiAlAin.Application.Common.Models;
using WadiAlAin.Application.Interfaces;
using WadiAlAin.Domain.Entities;

namespace WadiAlAin.Api.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    [Authorize]
    public class MasterDataController : ControllerBase
    {
        private readonly IMasterDataService _masterService;

        public MasterDataController(IMasterDataService masterService)
        {
            _masterService = masterService;
        }

        [AllowAnonymous]
        [HttpGet("branches")]
        public async Task<ActionResult<Result<IEnumerable<Branch>>>> GetBranches()
        {
            var branches = await _masterService.GetBranchesAsync();
            return Ok(Result<IEnumerable<Branch>>.Ok(branches));
        }

        [HttpGet("shifts")]
        public async Task<ActionResult<Result<IEnumerable<Shift>>>> GetShifts([FromQuery] int? branchId)
        {
            int? effectiveBranchId = GetEffectiveBranchId(branchId);
            var shifts = await _masterService.GetShiftsAsync(effectiveBranchId);
            return Ok(Result<IEnumerable<Shift>>.Ok(shifts));
        }

        [HttpPost("shifts")]
        public async Task<ActionResult<Result<Shift>>> SaveShift([FromBody] System.Text.Json.JsonElement body)
        {
            var (userId, _, role) = GetAuthenticatedUser();
            if (userId <= 0)
                return Unauthorized(Result<Shift>.Fail("غير مصرح."));

            var res = await _masterService.SaveShiftAsync(userId, role, body);
            if (!res.Success)
                return MapFailureResult(res);
            return Ok(res);
        }

        [HttpPut("shifts/{id}/toggle-active")]
        public async Task<ActionResult<Result<bool>>> ToggleShiftActive(int id, [FromBody] System.Text.Json.JsonElement body)
        {
            var (userId, _, role) = GetAuthenticatedUser();
            if (userId <= 0)
                return Unauthorized(Result<bool>.Fail("غير مصرح."));

            var res = await _masterService.ToggleShiftActiveAsync(userId, role, id, body);
            if (!res.Success)
                return MapFailureResult(res);
            return Ok(res);
        }

        [HttpDelete("shifts/{id}")]
        public async Task<ActionResult<Result<bool>>> DeleteShift(int id)
        {
            var (userId, _, role) = GetAuthenticatedUser();
            if (userId <= 0)
                return Unauthorized(Result<bool>.Fail("غير مصرح."));

            var res = await _masterService.DeleteShiftAsync(userId, role, id);
            if (!res.Success)
                return MapFailureResult(res);
            return Ok(res);
        }

        [HttpGet("departments")]
        public async Task<ActionResult<Result<IEnumerable<Department>>>> GetDepartments([FromQuery] int? branchId)
        {
            int? effectiveBranchId = GetEffectiveBranchId(branchId);
            var departments = await _masterService.GetDepartmentsAsync(effectiveBranchId);
            return Ok(Result<IEnumerable<Department>>.Ok(departments));
        }

        [HttpGet("positions")]
        public async Task<ActionResult<Result<IEnumerable<Position>>>> GetPositions([FromQuery] int? departmentId)
        {
            var positions = await _masterService.GetPositionsAsync(departmentId);
            return Ok(Result<IEnumerable<Position>>.Ok(positions));
        }

        [HttpGet("products")]
        public async Task<ActionResult<Result<IEnumerable<Product>>>> GetProducts([FromQuery] int? branchId)
        {
            int? effectiveBranchId = GetEffectiveBranchId(branchId);
            var products = await _masterService.GetProductsAsync(effectiveBranchId);
            return Ok(Result<IEnumerable<Product>>.Ok(products));
        }

        [HttpPost("products")]
        public async Task<ActionResult<Result<Product>>> SaveProduct([FromBody] System.Text.Json.JsonElement body)
        {
            var (userId, _, role) = GetAuthenticatedUser();
            if (userId <= 0)
                return Unauthorized(Result<Product>.Fail("غير مصرح."));

            var res = await _masterService.SaveProductAsync(userId, role, body);
            if (!res.Success)
                return MapFailureResult(res);
            return Ok(res);
        }

        [HttpPut("products/{id}/toggle-active")]
        public async Task<ActionResult<Result<bool>>> ToggleProductActive(int id, [FromBody] System.Text.Json.JsonElement body)
        {
            var (userId, _, role) = GetAuthenticatedUser();
            if (userId <= 0)
                return Unauthorized(Result<bool>.Fail("غير مصرح."));

            var res = await _masterService.ToggleProductActiveAsync(userId, role, id, body);
            if (!res.Success)
                return MapFailureResult(res);
            return Ok(res);
        }

        [HttpDelete("products/{id}")]
        public async Task<ActionResult<Result<bool>>> DeleteProduct(int id)
        {
            var (userId, _, role) = GetAuthenticatedUser();
            if (userId <= 0)
                return Unauthorized(Result<bool>.Fail("غير مصرح."));

            var res = await _masterService.DeleteProductAsync(userId, role, id);
            if (!res.Success)
                return MapFailureResult(res);
            return Ok(res);
        }

        [HttpGet("test-parameters")]
        public async Task<ActionResult<Result<IEnumerable<TestParameter>>>> GetTestParameters()
        {
            var parameters = await _masterService.GetTestParametersAsync();
            return Ok(Result<IEnumerable<TestParameter>>.Ok(parameters));
        }

        [HttpGet("quality-standards")]
        public async Task<ActionResult<Result<IEnumerable<QualityStandard>>>> GetQualityStandards(
            [FromQuery] int? productId, 
            [FromQuery] string? waterType)
        {
            var standards = await _masterService.GetQualityStandardsAsync(productId, waterType);
            return Ok(Result<IEnumerable<QualityStandard>>.Ok(standards));
        }

        [HttpGet("daily-workers")]
        public async Task<ActionResult<Result<IEnumerable<DailyWorker>>>> GetDailyWorkers([FromQuery] int? branchId)
        {
            int? effectiveBranchId = GetEffectiveBranchId(branchId);
            var workers = await _masterService.GetDailyWorkersAsync(effectiveBranchId);
            return Ok(Result<IEnumerable<DailyWorker>>.Ok(workers));
        }

        [HttpPost("daily-workers")]
        public async Task<ActionResult<Result<DailyWorker>>> SaveDailyWorker([FromBody] DailyWorker worker)
        {
            var (userId, _, role) = GetAuthenticatedUser();
            if (userId <= 0)
                return Unauthorized(Result<DailyWorker>.Fail("غير مصرح."));

            var res = await _masterService.SaveDailyWorkerAsync(userId, role, worker);
            if (!res.Success)
                return MapFailureResult(res);
            return Ok(res);
        }

        [HttpPut("daily-workers/{id}/toggle-active")]
        public async Task<ActionResult<Result<bool>>> ToggleDailyWorkerActive(int id, [FromBody] System.Text.Json.JsonElement body)
        {
            var (userId, _, role) = GetAuthenticatedUser();
            if (userId <= 0)
                return Unauthorized(Result<bool>.Fail("غير مصرح."));

            var res = await _masterService.ToggleDailyWorkerActiveAsync(userId, role, id, body);
            if (!res.Success)
                return MapFailureResult(res);
            return Ok(res);
        }

        [HttpDelete("daily-workers/{id}")]
        public async Task<ActionResult<Result<bool>>> DeleteDailyWorker(int id)
        {
            var (userId, _, role) = GetAuthenticatedUser();
            if (userId <= 0)
                return Unauthorized(Result<bool>.Fail("غير مصرح."));

            var res = await _masterService.DeleteDailyWorkerAsync(userId, role, id);
            if (!res.Success)
                return MapFailureResult(res);
            return Ok(res);
        }

        [HttpGet("employees")]
        public async Task<ActionResult<Result<IEnumerable<Employee>>>> GetEmployees([FromQuery] int? branchId)
        {
            int? effectiveBranchId = GetEffectiveBranchId(branchId);
            var employees = await _masterService.GetEmployeesAsync(effectiveBranchId);
            return Ok(Result<IEnumerable<Employee>>.Ok(employees));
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

        private ActionResult<Result<T>> MapFailureResult<T>(Result<T> res)
        {
            string msg = res.Message ?? string.Empty;
            if (msg.Contains("غير مصرح") || msg.Contains("لا يملك صلاحية"))
                return StatusCode(403, res);
            return BadRequest(res);
        }
    }
}
