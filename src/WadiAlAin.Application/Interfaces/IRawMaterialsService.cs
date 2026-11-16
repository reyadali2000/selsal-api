using WadiAlAin.Application.Common.Models;
using WadiAlAin.Application.DTOs.Common;

namespace WadiAlAin.Application.Interfaces
{
    public interface IRawMaterialsService
    {
        Task<IEnumerable<dynamic>> GetReportsAsync(int? branchId);
        Task<Result<dynamic>> GetReportDetailsAsync(int id, int? effectiveBranchId = null);
        Task<Result<int>> SaveReportAsync(System.Text.Json.JsonElement reportData, int? effectiveBranchId = null, int userId = 0, string username = "", string role = "");
        Task<Result<bool>> UpdateReportStatusAsync(int id, UpdateStatusRequest dto, int? effectiveBranchId = null, int userId = 0, string username = "", string role = "");
        Task<Result<bool>> DeleteReportAsync(int id, int? effectiveBranchId = null, int userId = 0, string username = "", string role = "");
    }
}
