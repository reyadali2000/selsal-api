using WadiAlAin.Application.Common.Models;
using WadiAlAin.Application.DTOs.Auth;
using WadiAlAin.Domain.Entities;

namespace WadiAlAin.Application.Interfaces
{
    public interface IAuthService
    {
        Task<LoginResponse> LoginAsync(LoginRequest request);
        Task<Result<UserDto>> GetCurrentUserAsync(int userId);
        Task<Result<bool>> ChangePasswordAsync(int userId, ChangePasswordRequest request);
        Task<Result<UserSignatureDto?>> GetSignatureAsync(int userId);
        Task<Result<UserSignatureDto?>> GetUserSignatureAsync(int actorUserId, string actorRole, int targetUserId);
        Task<Result<bool>> SaveSignatureAsync(int actorUserId, string actorRole, int targetUserId, UserSignatureDto dto);
        Task<Result<bool>> DeleteSignatureAsync(int actorUserId, string actorRole, int targetUserId);
        Task<Result<IEnumerable<dynamic>>> GetAllUsersAsync(int actorUserId, string actorRole, int? branchId);
        Task<Result<IEnumerable<dynamic>>> GetSignerDirectoryAsync(int actorUserId, string actorRole);
        Task<Result<int>> SaveUserAsync(int actorUserId, string actorRole, System.Text.Json.JsonElement body);
        Task<Result<bool>> ToggleUserActiveAsync(int actorUserId, string actorRole, int id, System.Text.Json.JsonElement body);
        Task<IEnumerable<Role>> GetAllRolesAsync();
        Task<Result<bool>> SaveRoleAsync(int actorUserId, string actorRole, System.Text.Json.JsonElement body);
        Task<Result<bool>> DeleteRoleAsync(int actorUserId, string actorRole, int id);
    }
}
