using WadiAlAin.Application.Common.Models;
using WadiAlAin.Domain.Entities;

namespace WadiAlAin.Application.Interfaces
{
    public interface IWaterQualityService
    {
        Task<IEnumerable<WaterQualityReport>> GetLogsAsync(int? branchId, string? category, string? fromDate, string? toDate);
        Task<Result<dynamic>> GetLogByIdAsync(int id, int? effectiveBranchId = null);
        Task<Result<int>> SaveLogAsync(System.Text.Json.JsonElement body, int? effectiveBranchId = null, int userId = 0, string username = "", string role = "");
        Task<Result<bool>> UpdateLogStatusAsync(int id, System.Text.Json.JsonElement body, int? effectiveBranchId = null, int userId = 0, string username = "", string role = "");
        Task<Result<bool>> SaveMicroResultsAsync(int id, System.Text.Json.JsonElement body, int? effectiveBranchId = null, int userId = 0, string username = "", string role = "");
        Task<Result<bool>> DeleteLogAsync(int id, int? effectiveBranchId = null, int userId = 0, string username = "", string role = "");
        Task<IEnumerable<dynamic>> GetDailyWaterReportsAsync();
        Task<Result<int>> SaveDailyWaterReportAsync(System.Text.Json.JsonElement reportData);
    }
}
