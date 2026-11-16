using WadiAlAin.Application.Common.Models;
using WadiAlAin.Domain.Entities;

namespace WadiAlAin.Application.Interfaces
{
    public interface IMasterDataService
    {
        Task<IEnumerable<Branch>> GetBranchesAsync();
        Task<IEnumerable<Shift>> GetShiftsAsync(int? branchId);
        Task<Result<Shift>> SaveShiftAsync(int actorUserId, string actorRole, System.Text.Json.JsonElement body);
        Task<Result<bool>> ToggleShiftActiveAsync(int actorUserId, string actorRole, int id, System.Text.Json.JsonElement body);
        Task<Result<bool>> DeleteShiftAsync(int actorUserId, string actorRole, int id);
        Task<IEnumerable<Department>> GetDepartmentsAsync(int? branchId);
        Task<IEnumerable<Position>> GetPositionsAsync(int? departmentId);
        Task<IEnumerable<Product>> GetProductsAsync(int? branchId);
        Task<Result<Product>> SaveProductAsync(int actorUserId, string actorRole, System.Text.Json.JsonElement body);
        Task<Result<bool>> ToggleProductActiveAsync(int actorUserId, string actorRole, int id, System.Text.Json.JsonElement body);
        Task<Result<bool>> DeleteProductAsync(int actorUserId, string actorRole, int id);
        Task<IEnumerable<TestParameter>> GetTestParametersAsync();
        Task<IEnumerable<QualityStandard>> GetQualityStandardsAsync(int? productId, string? waterType);
        Task<IEnumerable<DailyWorker>> GetDailyWorkersAsync(int? branchId);
        Task<Result<DailyWorker>> SaveDailyWorkerAsync(int actorUserId, string actorRole, DailyWorker worker);
        Task<Result<bool>> ToggleDailyWorkerActiveAsync(int actorUserId, string actorRole, int id, System.Text.Json.JsonElement body);
        Task<Result<bool>> DeleteDailyWorkerAsync(int actorUserId, string actorRole, int id);
        Task<IEnumerable<Employee>> GetEmployeesAsync(int? branchId);
    }
}
