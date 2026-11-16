using System.Collections.Concurrent;
using System.Security.Claims;
using Dapper;
using WadiAlAin.Application.Common.Interfaces;

namespace WadiAlAin.Infrastructure.Authentication
{
    /// <summary>
    /// يتحقق حياً (مع ذاكرة مؤقتة قصيرة) من أن صاحب رمز JWT ما زال نشطاً في قاعدة البيانات،
    /// ويعيد مزامنة الدور والفرع الفعليين من قاعدة البيانات بدلاً من القيم المجمّدة داخل التوكن.
    /// </summary>
    public sealed class ActiveUserValidator
    {
        public sealed class ActiveUserState
        {
            public int UserId { get; init; }
            public bool IsActive { get; init; }
            public string Username { get; init; } = string.Empty;
            public string Role { get; init; } = string.Empty;
            public int? BranchId { get; init; }
        }

        private sealed class CacheEntry
        {
            public ActiveUserState? State { get; init; }
            public DateTime ExpiresAtUtc { get; init; }
        }

        private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(30);
        private static readonly ConcurrentDictionary<int, CacheEntry> Cache = new();

        private readonly IDbConnectionFactory _db;

        public ActiveUserValidator(IDbConnectionFactory db)
        {
            _db = db;
        }

        /// <summary>يُستدعى عند تعديل المستخدم أو تعطيله ليُطبّق التغيير فوراً دون انتظار انتهاء الذاكرة المؤقتة.</summary>
        public static void Invalidate(int userId)
        {
            if (userId > 0) Cache.TryRemove(userId, out _);
        }

        public async Task<ActiveUserState?> GetStateAsync(int userId)
        {
            if (userId <= 0) return null;

            if (Cache.TryGetValue(userId, out var entry) && entry.ExpiresAtUtc > DateTime.UtcNow)
                return entry.State;

            using var conn = _db.CreateConnection();
            var row = await conn.QuerySingleOrDefaultAsync<dynamic>(
                "SELECT id, username, role, branch_id, is_active FROM Users WHERE id = @Id",
                new { Id = userId });

            ActiveUserState? state = null;
            if (row != null)
            {
                object? activeRaw = row.is_active;
                bool isActive = activeRaw switch
                {
                    null => true,
                    bool b => b,
                    _ => Convert.ToInt32(activeRaw) == 1
                };

                state = new ActiveUserState
                {
                    UserId = userId,
                    IsActive = isActive,
                    Username = (string?)row.username ?? string.Empty,
                    Role = (string?)row.role ?? "User",
                    BranchId = row.branch_id is null ? null : (int?)Convert.ToInt32(row.branch_id)
                };
            }

            Cache[userId] = new CacheEntry { State = state, ExpiresAtUtc = DateTime.UtcNow.Add(CacheTtl) };
            return state;
        }

        /// <summary>
        /// يتحقق من المستخدم ويستبدل مطالبات الدور والفرع بالقيم الحالية من قاعدة البيانات.
        /// يُرجع رسالة خطأ إذا وجب رفض الطلب، أو null إذا كان المستخدم صالحاً.
        /// </summary>
        public async Task<string?> ValidateAndSyncAsync(ClaimsPrincipal? principal)
        {
            var identity = principal?.Identity as ClaimsIdentity;
            if (identity == null) return "رمز الدخول غير صالح.";

            var idValue = identity.FindFirst(ClaimTypes.NameIdentifier)?.Value
                          ?? identity.FindFirst("sub")?.Value
                          ?? identity.FindFirst("id")?.Value;
            if (!int.TryParse(idValue, out int userId) || userId <= 0)
                return "رمز الدخول لا يحتوي على هوية مستخدم صالحة.";

            var state = await GetStateAsync(userId);
            if (state == null) return "المستخدم غير موجود.";
            if (!state.IsActive) return "تم تعطيل هذا الحساب.";

            ReplaceClaim(identity, identity.RoleClaimType, state.Role);
            if (identity.RoleClaimType != ClaimTypes.Role)
                ReplaceClaim(identity, ClaimTypes.Role, state.Role);

            ReplaceClaim(identity, "branch_id", state.BranchId.HasValue && state.BranchId.Value > 0
                ? state.BranchId.Value.ToString()
                : null);

            return null;
        }

        private static void ReplaceClaim(ClaimsIdentity identity, string type, string? value)
        {
            foreach (var c in identity.FindAll(type).ToList())
                identity.TryRemoveClaim(c);

            if (!string.IsNullOrWhiteSpace(value))
                identity.AddClaim(new Claim(type, value));
        }
    }
}
