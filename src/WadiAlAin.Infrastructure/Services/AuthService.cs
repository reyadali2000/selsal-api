using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using WadiAlAin.Application.Common.Helpers;
using WadiAlAin.Application.Common.Interfaces;
using WadiAlAin.Application.Common.Models;
using WadiAlAin.Application.DTOs.Auth;
using WadiAlAin.Application.Interfaces;
using WadiAlAin.Domain.Entities;
using WadiAlAin.Infrastructure.Authentication;

namespace WadiAlAin.Infrastructure.Services
{
    public class AuthService : IAuthService
    {
        private readonly IDbConnectionFactory _db;
        private readonly JwtTokenService _jwt;

        public AuthService(IDbConnectionFactory db, JwtTokenService jwt)
        {
            _db = db;
            _jwt = jwt;
        }

        public async Task<LoginResponse> LoginAsync(LoginRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.Username) || string.IsNullOrWhiteSpace(request.Password))
            {
                return new LoginResponse { Success = false, Message = "اسم المستخدم وكلمة المرور مطلوبة." };
            }

            using var conn = _db.CreateConnection();
            var user = await conn.QuerySingleOrDefaultAsync<dynamic>(
                "SELECT * FROM Users WHERE LOWER(username) = LOWER(@Username) AND is_active = 1",
                new { request.Username });

            if (user == null)
            {
                return new LoginResponse { Success = false, Message = "اسم المستخدم أو كلمة المرور غير صحيحة." };
            }

            string storedHash = user.password_hash ?? string.Empty;
            if (!PasswordHasher.VerifyPassword(request.Password, storedHash, out bool needsRehash))
            {
                return new LoginResponse { Success = false, Message = "اسم المستخدم أو كلمة المرور غير صحيحة." };
            }

            int userId = user.id;
            string username = user.username;
            string role = user.role ?? "User";
            int? branchId = user.branch_id;

            List<string> permissions = await ResolveUserPermissionsAsync(conn, role);

            // ترقية الهاش القديم (SHA-256 بملح ثابت) إلى PBKDF2 بملح فردي بشكل شفاف عند أول دخول ناجح
            if (needsRehash)
            {
                try
                {
                    await conn.ExecuteAsync(
                        "UPDATE Users SET password_hash = @Hash WHERE id = @Id AND password_hash = @OldHash",
                        new { Hash = PasswordHasher.HashPassword(request.Password), Id = userId, OldHash = storedHash });
                }
                catch { /* لا نُفشل تسجيل الدخول بسبب تعذر الترقية؛ ستتم المحاولة في الدخول التالي */ }
            }

            await conn.ExecuteAsync(
                "UPDATE Users SET last_login = @Now WHERE id = @Id",
                new { Now = DateTime.UtcNow.ToString("o"), Id = userId });

            var token = _jwt.GenerateToken(userId, username, role, branchId);

            return new LoginResponse
            {
                Success = true,
                Message = "تم تسجيل الدخول بنجاح.",
                Token = token,
                User = new UserDto
                {
                    Id = userId,
                    BranchId = branchId,
                    FullName = (string)(user.full_name ?? string.Empty),
                    Username = username,
                    Role = role,
                    Email = (string?)user.email,
                    Phone = (string?)user.phone,
                    JobTitle = (string?)user.job_title,
                    IsActive = user.is_active is bool b ? b : (user.is_active == 1),
                    AvatarColor = (long?)user.avatar_color,
                    LastLogin = DateTime.UtcNow.ToString("o"),
                    Permissions = permissions
                },
                Permissions = permissions
            };
        }

        public async Task<Result<UserDto>> GetCurrentUserAsync(int userId)
        {
            using var conn = _db.CreateConnection();
            var user = await conn.QuerySingleOrDefaultAsync<dynamic>(
                "SELECT * FROM Users WHERE id = @Id AND is_active = 1",
                new { Id = userId });

            if (user == null)
                return Result<UserDto>.Fail("لم يتم العثور على المستخدم.");

            string role = (string)(user.role ?? "User");
            List<string> permissions = await ResolveUserPermissionsAsync(conn, role);

            return Result<UserDto>.Ok(new UserDto
            {
                Id = user.id,
                BranchId = user.branch_id,
                FullName = (string)(user.full_name ?? string.Empty),
                Username = user.username,
                Role = role,
                Email = (string?)user.email,
                Phone = (string?)user.phone,
                JobTitle = (string?)user.job_title,
                IsActive = user.is_active is bool b ? b : (user.is_active == 1),
                AvatarColor = (long?)user.avatar_color,
                LastLogin = user.last_login,
                Permissions = permissions
            });
        }

        private async Task<List<string>> ResolveUserPermissionsAsync(System.Data.IDbConnection conn, string role)
        {
            var (perms, _) = await ApprovalSecurityHelper.ResolveRolePermissionsAsync(conn, null, role);
            return perms.ToList();
        }

        public async Task<Result<bool>> ChangePasswordAsync(int userId, ChangePasswordRequest request)
        {
            using var conn = _db.CreateConnection();
            var storedHash = await conn.QuerySingleOrDefaultAsync<string>(
                "SELECT password_hash FROM Users WHERE id = @Id",
                new { Id = userId });

            if (!PasswordHasher.VerifyPassword(request.CurrentPassword, storedHash ?? string.Empty))
            {
                return Result<bool>.Fail("كلمة المرور الحالية غير صحيحة.");
            }

            if (string.IsNullOrWhiteSpace(request.NewPassword) || request.NewPassword.Trim().Length < 6)
            {
                return Result<bool>.Fail("كلمة المرور الجديدة يجب ألا تقل عن 6 أحرف.");
            }

            var newHash = PasswordHasher.HashPassword(request.NewPassword);
            await conn.ExecuteAsync(
                "UPDATE Users SET password_hash = @Hash WHERE id = @Id",
                new { Hash = newHash, Id = userId });

            return Result<bool>.Ok(true, "تم تغيير كلمة المرور بنجاح.");
        }

        public async Task<Result<UserSignatureDto?>> GetSignatureAsync(int userId)
        {
            using var conn = _db.CreateConnection();
            var sig = await conn.QueryFirstOrDefaultAsync<UserSignatureDto>(@"
                SELECT TOP 1 
                    user_id AS UserId, 
                    signature_type AS SignatureType, 
                    signature_data AS SignatureData, 
                    signature_hash AS SignatureHash, 
                    is_active AS IsActive 
                FROM user_signatures 
                WHERE user_id = @UserId AND is_active = 1 
                ORDER BY id DESC",
                new { UserId = userId });

            return Result<UserSignatureDto?>.Ok(sig);
        }

        public async Task<Result<UserSignatureDto?>> GetUserSignatureAsync(int actorUserId, string actorRole, int targetUserId)
        {
            if (actorUserId <= 0 || targetUserId <= 0)
                return Result<UserSignatureDto?>.Fail("غير مصرح: هوية المستخدم غير صالحة.");

            using var conn = _db.CreateConnection();
            var secCtx = await ApprovalSecurityHelper.GetUserSecurityContextAsync(conn, null, actorUserId, actorRole);
            if (!secCtx.IsActive)
                return Result<UserSignatureDto?>.Fail("غير مصرح: الحساب غير نشط.");

            if (targetUserId != actorUserId && !secCtx.IsSuperUser)
            {
                var target = await conn.QuerySingleOrDefaultAsync<dynamic>(
                    "SELECT branch_id FROM Users WHERE id = @Id",
                    new { Id = targetUserId });
                if (target == null)
                    return Result<UserSignatureDto?>.Ok(null);

                int? targetBranchId = target.branch_id == null ? null : Convert.ToInt32(target.branch_id);
                // يُسمح بجلب توقيع موقّعي نفس الفرع أو الموقّعين العامّين (branch_id IS NULL مثل مدير الجودة العام)
                if (secCtx.BranchId.HasValue && secCtx.BranchId.Value > 0 &&
                    targetBranchId.HasValue && targetBranchId.Value > 0 &&
                    targetBranchId.Value != secCtx.BranchId.Value)
                {
                    return Result<UserSignatureDto?>.Fail("غير مصرح: لا يمكنك الوصول لتوقيع مستخدم تابع لفرع آخر.");
                }
            }

            return await GetSignatureAsync(targetUserId);
        }

        private static bool IsSupportedSignatureImage(byte[] bytes)
        {
            if (bytes.Length >= 8 &&
                bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47 &&
                bytes[4] == 0x0D && bytes[5] == 0x0A && bytes[6] == 0x1A && bytes[7] == 0x0A)
                return true; // PNG
            if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
                return true; // JPEG
            if (bytes.Length >= 12 &&
                bytes[0] == 0x52 && bytes[1] == 0x49 && bytes[2] == 0x46 && bytes[3] == 0x46 &&
                bytes[8] == 0x57 && bytes[9] == 0x45 && bytes[10] == 0x42 && bytes[11] == 0x50)
                return true; // WebP
            return false;
        }

        private static bool ContainsPrivilegedPermission(string? permissionsJson)
        {
            if (string.IsNullOrWhiteSpace(permissionsJson)) return false;
            try
            {
                var list = JsonSerializer.Deserialize<List<string>>(permissionsJson);
                return list != null && list.Any(p =>
                    string.Equals(p?.Trim(), "admin", StringComparison.OrdinalIgnoreCase));
            }
            catch
            {
                return false;
            }
        }

        private static bool IsPrivilegedSystemRole(string? role)
        {
            string raw = (role ?? string.Empty).Trim();
            string norm = ApprovalSecurityHelper.NormalizeRoleKey(raw);
            return norm is "admin" or "generalmanager" or "gmanager"
                   || raw.Contains("مسؤول النظام")
                   || raw.Contains("مدير عام");
        }

        private static string? ExtractPermissionsJson(JsonElement body)
        {
            if (body.TryGetProperty("permissionsJson", out var pj) || body.TryGetProperty("permissions_json", out pj))
            {
                if (pj.ValueKind == JsonValueKind.String) return pj.GetString();
                if (pj.ValueKind == JsonValueKind.Array) return pj.GetRawText();
                if (pj.ValueKind == JsonValueKind.Null) return null;
            }
            if (body.TryGetProperty("permissions", out var permsProp) && permsProp.ValueKind == JsonValueKind.Array)
            {
                return permsProp.GetRawText();
            }
            return null;
        }

        private static string EnsureAdminCorePermissions(string permissionsJson)
        {
            try
            {
                var list = JsonSerializer.Deserialize<List<string>>(permissionsJson) ?? new List<string>();
                if (!list.Any(p => string.Equals(p, "manage_roles", StringComparison.OrdinalIgnoreCase)))
                    list.Add("manage_roles");
                if (!list.Any(p => string.Equals(p, "manage_users", StringComparison.OrdinalIgnoreCase)))
                    list.Add("manage_users");
                return JsonSerializer.Serialize(list);
            }
            catch
            {
                return permissionsJson;
            }
        }

        public async Task<Result<bool>> SaveSignatureAsync(int actorUserId, string actorRole, int targetUserId, UserSignatureDto dto)
        {
            if (actorUserId <= 0)
                return Result<bool>.Fail("غير مصرح: هوية المستخدم غير صالحة.");

            using var conn = _db.CreateConnection();
            var secCtx = await ApprovalSecurityHelper.GetUserSecurityContextAsync(conn, null, actorUserId, actorRole);
            if (!secCtx.IsActive)
                return Result<bool>.Fail("غير مصرح: حساب المستخدم موقوف أو غير موجود.");

            var resolvedTargetId = (targetUserId > 0) ? targetUserId : (dto?.UserId > 0 ? dto.UserId : actorUserId);
            if (resolvedTargetId <= 0)
                return Result<bool>.Fail("معرف المستخدم غير صالح.");

            if (resolvedTargetId != actorUserId)
            {
                if (!secCtx.IsSuperUser && !secCtx.HasPermission("manage_users"))
                    return Result<bool>.Fail("غير مصرح: لا يمكنك تعديل التوقيع الرقمي لمستخدم آخر.");
            }
            else if (!secCtx.IsSuperUser && !secCtx.HasPermission("manage_signature"))
            {
                return Result<bool>.Fail("غير مصرح: لا يملك صلاحية إدارة التوقيع الرقمي (manage_signature).");
            }

            if (dto == null || string.IsNullOrWhiteSpace(dto.SignatureData))
                return Result<bool>.Fail("بيانات التوقيع فارغة.");

            string cleanBase64 = dto.SignatureData.Contains(",")
                ? dto.SignatureData.Split(',').Last().Trim()
                : dto.SignatureData.Trim();

            if (cleanBase64.Length > 2_800_000)
                return Result<bool>.Fail("حجم صورة التوقيع كبير جداً؛ يرجى اختيار صورة بحجم أصغر.");

            byte[] decodedBytes;
            try
            {
                decodedBytes = Convert.FromBase64String(cleanBase64);
            }
            catch
            {
                return Result<bool>.Fail("صيغة بيانات التوقيع غير صالحة.");
            }

            if (!IsSupportedSignatureImage(decodedBytes))
                return Result<bool>.Fail("صيغة صورة التوقيع غير مدعومة (المسموح: PNG / JPEG / WebP).");

            string computedHash = Convert.ToHexString(SHA256.HashData(decodedBytes)).ToLowerInvariant();
            string effectiveType = string.IsNullOrWhiteSpace(dto.SignatureType) ? "drawn_png" : dto.SignatureType.Trim();

            conn.Open();
            using var tx = conn.BeginTransaction();
            await conn.ExecuteAsync(@"
                UPDATE user_signatures SET is_active = 0, updated_at = @Now WHERE user_id = @UserId;
                IF EXISTS (SELECT 1 FROM user_signatures WHERE user_id = @UserId)
                BEGIN
                    UPDATE TOP (1) user_signatures 
                    SET signature_data = @SignatureData, 
                        signature_type = @SignatureType, 
                        signature_hash = @SignatureHash, 
                        is_active = 1, 
                        updated_at = @Now
                    WHERE id = (SELECT TOP 1 id FROM user_signatures WHERE user_id = @UserId ORDER BY id DESC)
                END
                ELSE
                BEGIN
                    INSERT INTO user_signatures (user_id, signature_type, signature_data, signature_hash, is_active, created_at, updated_at)
                    VALUES (@UserId, @SignatureType, @SignatureData, @SignatureHash, 1, @Now, @Now)
                END",
                new
                {
                    UserId = resolvedTargetId,
                    SignatureType = effectiveType,
                    SignatureData = cleanBase64,
                    SignatureHash = computedHash,
                    Now = DateTime.UtcNow.ToString("o")
                },
                transaction: tx);
            tx.Commit();

            return Result<bool>.Ok(true, "تم حفظ التوقيع الرقمي بنجاح.");
        }

        public async Task<Result<bool>> DeleteSignatureAsync(int actorUserId, string actorRole, int targetUserId)
        {
            if (actorUserId <= 0)
                return Result<bool>.Fail("غير مصرح: هوية المستخدم غير صالحة.");

            if (targetUserId <= 0)
                return Result<bool>.Fail("معرف المستخدم غير صالح.");

            using var conn = _db.CreateConnection();
            var secCtx = await ApprovalSecurityHelper.GetUserSecurityContextAsync(conn, null, actorUserId, actorRole);
            if (!secCtx.IsActive)
                return Result<bool>.Fail("غير مصرح: حساب المستخدم موقوف أو غير موجود.");

            if (targetUserId != actorUserId)
            {
                if (!secCtx.IsSuperUser && !secCtx.HasPermission("manage_users"))
                    return Result<bool>.Fail("غير مصرح: لا يمكنك حذف التوقيع الرقمي لمستخدم آخر.");
            }
            else if (!secCtx.IsSuperUser && !secCtx.HasPermission("manage_signature"))
            {
                return Result<bool>.Fail("غير مصرح: لا يملك صلاحية إدارة التوقيع الرقمي (manage_signature).");
            }

            await conn.ExecuteAsync(@"
                UPDATE user_signatures 
                SET is_active = 0, 
                    updated_at = @Now 
                WHERE user_id = @UserId",
                new
                {
                    UserId = targetUserId,
                    Now = DateTime.UtcNow.ToString("o")
                });

            return Result<bool>.Ok(true, "تم حذف التوقيع بنجاح.");
        }

        public async Task<Result<IEnumerable<dynamic>>> GetAllUsersAsync(int actorUserId, string actorRole, int? branchId)
        {
            using var conn = _db.CreateConnection();
            var secCtx = await ApprovalSecurityHelper.GetUserSecurityContextAsync(conn, null, actorUserId, actorRole);
            if (!secCtx.IsActive || !secCtx.HasPermission("manage_users"))
                return Result<IEnumerable<dynamic>>.Fail("غير مصرح: لا يملك صلاحية عرض أو إدارة المستخدمين (manage_users).");

            var effectiveBranchId = secCtx.GetEffectiveBranchId(branchId);
            string sql = @"
                SELECT id, branch_id, full_name, username, role, email, phone, job_title, is_active, avatar_color, created_at, last_login
                FROM Users";
            if (effectiveBranchId.HasValue)
                sql += " WHERE branch_id = @BranchId";
            sql += " ORDER BY id";

            var users = await conn.QueryAsync<dynamic>(sql, new { BranchId = effectiveBranchId });
            return Result<IEnumerable<dynamic>>.Ok(users);
        }

        public async Task<Result<IEnumerable<dynamic>>> GetSignerDirectoryAsync(int actorUserId, string actorRole)
        {
            using var conn = _db.CreateConnection();
            var secCtx = await ApprovalSecurityHelper.GetUserSecurityContextAsync(conn, null, actorUserId, actorRole);
            if (!secCtx.IsActive)
                return Result<IEnumerable<dynamic>>.Fail("غير مصرح: الحساب غير نشط.");

            // لا نستبعد المستخدمين المعطّلين (is_active = 0) من دليل الموقّعين حتى تبقى
            // التواقيع الأصلية للمعتمدين السابقين ظاهرة على التقارير التاريخية عبر جميع الأجهزة.
            const string sql = @"
                SELECT id, branch_id, full_name, username, role, job_title, is_active
                FROM Users
                ORDER BY id";

            var signers = await conn.QueryAsync<dynamic>(sql);
            return Result<IEnumerable<dynamic>>.Ok(signers);
        }

        public async Task<Result<int>> SaveUserAsync(int actorUserId, string actorRole, JsonElement body)
        {
            using var conn = _db.CreateConnection();
            var secCtx = await ApprovalSecurityHelper.GetUserSecurityContextAsync(conn, null, actorUserId, actorRole);
            if (!secCtx.IsActive || !secCtx.HasPermission("manage_users"))
                return Result<int>.Fail("غير مصرح: لا يملك صلاحية إدارة المستخدمين (manage_users).");

            int id = body.GetInt("id", null, 0);
            string? password = body.GetStringOrNull("password");

            if (id > 0)
            {
                var existing = await conn.QuerySingleOrDefaultAsync<dynamic>(
                    "SELECT id, branch_id, full_name, username, role, email, phone, job_title, is_active, avatar_color FROM Users WHERE id = @Id",
                    new { Id = id });

                if (existing == null)
                    return Result<int>.Fail("لم يتم العثور على المستخدم المطلوب.");

                string existingRole = Convert.ToString(existing.role) ?? "User";
                int? existingBranchId = existing.branch_id == null ? null : Convert.ToInt32(existing.branch_id);
                bool existingIsActive = existing.is_active is bool ba ? ba : Convert.ToInt32(existing.is_active ?? 1) == 1;

                if ((id == 1 || IsPrivilegedSystemRole(existingRole)) && !secCtx.IsSuperUser)
                    return Result<int>.Fail("غير مصرح: لا يمكن تعديل حساب مدير النظام أو المدير العام إلا من قبل الإدارة العليا.");

                if (!secCtx.IsSuperUser && secCtx.BranchId.HasValue && secCtx.BranchId.Value > 0 &&
                    (!existingBranchId.HasValue || existingBranchId.Value <= 0 || existingBranchId.Value != secCtx.BranchId.Value))
                {
                    return Result<int>.Fail("غير مصرح: لا يمكنك تعديل مستخدم عام أو تابع لفرع آخر.");
                }

                string? rawFullName = body.GetStringOrNull("fullName", "full_name");
                string fullName = !string.IsNullOrWhiteSpace(rawFullName) ? rawFullName.Trim() : (Convert.ToString(existing.full_name) ?? string.Empty);

                string? rawUsername = body.GetStringOrNull("username");
                string username = !string.IsNullOrWhiteSpace(rawUsername) ? rawUsername.Trim() : (Convert.ToString(existing.username) ?? string.Empty);

                if (string.IsNullOrWhiteSpace(username))
                    return Result<int>.Fail("اسم المستخدم مطلوب.");

                int duplicateUserCount = await conn.ExecuteScalarAsync<int>(
                    "SELECT COUNT(1) FROM Users WHERE LOWER(username) = LOWER(@Username) AND id <> @Id",
                    new { Username = username, Id = id });
                if (duplicateUserCount > 0)
                    return Result<int>.Fail("اسم المستخدم مستخدم بالفعل.");

                string? rawRole = body.GetStringOrNull("role");
                string role = !string.IsNullOrWhiteSpace(rawRole) ? rawRole.Trim() : existingRole;

                if (!secCtx.IsSuperUser && IsPrivilegedSystemRole(role) && !string.Equals(role, existingRole, StringComparison.OrdinalIgnoreCase))
                    return Result<int>.Fail("غير مصرح: لا يمكنك ترقية مستخدم إلى دور مسؤول النظام أو المدير العام.");
                if (!secCtx.IsSuperUser && !string.Equals(role, existingRole, StringComparison.OrdinalIgnoreCase))
                {
                    var updatedRoleCaps = await ApprovalSecurityHelper.GetRoleCapabilitiesAsync(conn, null, role);
                    if (updatedRoleCaps.IsAdmin || updatedRoleCaps.IsGeneralManager)
                        return Result<int>.Fail("غير مصرح: لا يمكنك ترقية مستخدم إلى دور يمتلك صلاحيات الإدارة العليا.");
                }

                bool hasBranchProp = body.TryGetProperty("branchId", out var bProp) || body.TryGetProperty("branch_id", out bProp);
                int? branchId = existingBranchId;
                if (hasBranchProp)
                {
                    if (bProp.ValueKind == JsonValueKind.Number && bProp.TryGetInt32(out var bv)) branchId = bv;
                    else if (bProp.ValueKind == JsonValueKind.String && int.TryParse(bProp.GetString(), out var bvs)) branchId = bvs;
                    else if (bProp.ValueKind == JsonValueKind.Null) branchId = null;
                }
                if (!secCtx.IsSuperUser && secCtx.BranchId.HasValue && secCtx.BranchId.Value > 0)
                {
                    branchId = secCtx.BranchId.Value;
                }

                bool hasEmail = body.TryGetProperty("email", out _);
                string? email = hasEmail ? body.GetStringOrNull("email") : (string?)existing.email;

                bool hasPhone = body.TryGetProperty("phone", out _);
                string? phone = hasPhone ? body.GetStringOrNull("phone") : (string?)existing.phone;

                bool hasJobTitle = body.TryGetProperty("jobTitle", out _) || body.TryGetProperty("job_title", out _);
                string? jobTitle = hasJobTitle ? body.GetStringOrNull("jobTitle", "job_title") : (string?)existing.job_title;

                bool isActive = body.GetBoolOrNull("isActive", "is_active") ?? existingIsActive;
                if (id == actorUserId && !isActive)
                    return Result<int>.Fail("لا يمكنك تعطيل حسابك الشخصي أثناء تسجيل الدخول.");
                if (!isActive && (id == 1 || ApprovalSecurityHelper.NormalizeRoleKey(existingRole) == "admin"))
                    return Result<int>.Fail("لا يمكن تعطيل حساب مسؤول النظام الرئيسي.");

                string sql = @"
                    UPDATE Users SET
                        full_name = @FullName,
                        username = @Username,
                        role = @Role,
                        branch_id = @BranchId,
                        email = @Email,
                        phone = @Phone,
                        job_title = @JobTitle,
                        is_active = @IsActive";

                if (!string.IsNullOrWhiteSpace(password))
                {
                    string hash = PasswordHasher.HashPassword(password);
                    sql += ", password_hash = @Hash";
                    await conn.ExecuteAsync(sql + " WHERE id = @Id", new { FullName = fullName, Username = username, Role = role, BranchId = branchId, Email = email, Phone = phone, JobTitle = jobTitle, IsActive = isActive ? 1 : 0, Hash = hash, Id = id });
                }
                else
                {
                    await conn.ExecuteAsync(sql + " WHERE id = @Id", new { FullName = fullName, Username = username, Role = role, BranchId = branchId, Email = email, Phone = phone, JobTitle = jobTitle, IsActive = isActive ? 1 : 0, Id = id });
                }

                ActiveUserValidator.Invalidate(id);
                return Result<int>.Ok(id, "تم تحديث بيانات المستخدم بنجاح.");
            }
            else
            {
                string fullName = body.GetStringOrNull("fullName", "full_name")?.Trim() ?? "";
                string username = body.GetStringOrNull("username")?.Trim() ?? "";
                string role = body.GetStringOrNull("role")?.Trim() ?? "User";
                if (string.IsNullOrWhiteSpace(role)) role = "User";

                if (string.IsNullOrWhiteSpace(username))
                    return Result<int>.Fail("اسم المستخدم مطلوب.");

                int existingCount = await conn.ExecuteScalarAsync<int>(
                    "SELECT COUNT(1) FROM Users WHERE LOWER(username) = LOWER(@Username)",
                    new { Username = username });
                if (existingCount > 0)
                    return Result<int>.Fail("اسم المستخدم مستخدم بالفعل.");

                if (!secCtx.IsSuperUser && IsPrivilegedSystemRole(role))
                    return Result<int>.Fail("غير مصرح: لا يمكنك إنشاء حساب بدور مسؤول النظام أو المدير العام.");
                if (!secCtx.IsSuperUser)
                {
                    var newRoleCaps = await ApprovalSecurityHelper.GetRoleCapabilitiesAsync(conn, null, role);
                    if (newRoleCaps.IsAdmin || newRoleCaps.IsGeneralManager)
                        return Result<int>.Fail("غير مصرح: لا يمكنك إسناد دور يمتلك صلاحيات الإدارة العليا.");
                }

                int? branchId = body.GetIntOrNull("branchId", "branch_id");
                if (!secCtx.IsSuperUser && secCtx.BranchId.HasValue && secCtx.BranchId.Value > 0)
                {
                    branchId = secCtx.BranchId.Value;
                }

                string? email = body.GetStringOrNull("email");
                string? phone = body.GetStringOrNull("phone");
                string? jobTitle = body.GetStringOrNull("jobTitle", "job_title");
                bool isActive = body.GetBool("isActive", "is_active", true);

                if (string.IsNullOrWhiteSpace(password) || password.Length < 6)
                    return Result<int>.Fail("كلمة المرور مطلوبة ويجب ألا تقل عن 6 أحرف.");

                string hash = PasswordHasher.HashPassword(password);
                int newId = await conn.QuerySingleAsync<int>(@"
                    INSERT INTO Users (full_name, username, password_hash, role, branch_id, email, phone, job_title, is_active, created_at)
                    VALUES (@FullName, @Username, @Hash, @Role, @BranchId, @Email, @Phone, @JobTitle, @IsActive, @Now);
                    SELECT CAST(SCOPE_IDENTITY() AS INT);",
                    new { FullName = fullName, Username = username, Hash = hash, Role = role, BranchId = branchId, Email = email, Phone = phone, JobTitle = jobTitle, IsActive = isActive ? 1 : 0, Now = DateTime.UtcNow.ToString("o") });

                return Result<int>.Ok(newId, "تم إنشاء المستخدم بنجاح.");
            }
        }

        public async Task<Result<bool>> ToggleUserActiveAsync(int actorUserId, string actorRole, int id, JsonElement body)
        {
            if (id <= 0)
                return Result<bool>.Fail("معرف المستخدم غير صالح.");

            using var conn = _db.CreateConnection();
            var secCtx = await ApprovalSecurityHelper.GetUserSecurityContextAsync(conn, null, actorUserId, actorRole);
            if (!secCtx.IsActive || !secCtx.HasPermission("manage_users"))
                return Result<bool>.Fail("غير مصرح: لا يملك صلاحية إدارة المستخدمين (manage_users).");

            bool isActive = body.GetBool("isActive", "is_active", false);

            var target = await conn.QuerySingleOrDefaultAsync<dynamic>(
                "SELECT id, role, branch_id FROM Users WHERE id = @Id",
                new { Id = id });

            if (target == null)
                return Result<bool>.Fail("لم يتم العثور على المستخدم المطلوب.");

            string targetRole = Convert.ToString(target.role) ?? string.Empty;
            int? targetBranchId = target.branch_id == null ? null : Convert.ToInt32(target.branch_id);

            if (id == actorUserId && !isActive)
                return Result<bool>.Fail("لا يمكنك تعطيل حسابك الشخصي أثناء تسجيل الدخول.");

            if (!isActive && (id == 1 || ApprovalSecurityHelper.NormalizeRoleKey(targetRole) == "admin"))
                return Result<bool>.Fail("لا يمكن تعطيل حساب مسؤول النظام الرئيسي.");

            if (!secCtx.IsSuperUser && IsPrivilegedSystemRole(targetRole))
                return Result<bool>.Fail("غير مصرح: لا يمكن تغيير حالة حساب الإدارة العليا.");

            if (!secCtx.IsSuperUser && secCtx.BranchId.HasValue && secCtx.BranchId.Value > 0 &&
                (!targetBranchId.HasValue || targetBranchId.Value <= 0 || targetBranchId.Value != secCtx.BranchId.Value))
            {
                return Result<bool>.Fail("غير مصرح: لا يمكنك تغيير حالة مستخدم عام أو تابع لفرع آخر.");
            }

            await conn.ExecuteAsync("UPDATE Users SET is_active = @IsActive WHERE id = @Id", new { IsActive = isActive ? 1 : 0, Id = id });
            ActiveUserValidator.Invalidate(id);
            return Result<bool>.Ok(true, "تم تحديث حالة الحساب بنجاح.");
        }

        public async Task<IEnumerable<Role>> GetAllRolesAsync()
        {
            using var conn = _db.CreateConnection();
            return await conn.QueryAsync<Role>("SELECT id, code, title, description, color, icon_name AS IconName, permissions_json AS PermissionsJson, is_system AS IsSystem, created_at AS CreatedAt FROM CustomRoles ORDER BY id");
        }

        public async Task<Result<bool>> SaveRoleAsync(int actorUserId, string actorRole, JsonElement body)
        {
            using var conn = _db.CreateConnection();
            var secCtx = await ApprovalSecurityHelper.GetUserSecurityContextAsync(conn, null, actorUserId, actorRole);
            if (!secCtx.IsActive || !secCtx.HasPermission("manage_roles"))
                return Result<bool>.Fail("غير مصرح: لا يملك صلاحية إدارة الأدوار والصلاحيات (manage_roles).");

            int id = body.GetInt("id", null, 0);
            string code = body.GetStringOrNull("code")?.Trim() ?? "";
            string title = body.GetStringOrNull("title")?.Trim() ?? "";
            bool hasDescription = body.TryGetProperty("description", out _);
            string? description = hasDescription ? body.GetStringOrNull("description") : null;
            bool hasPermissions = body.TryGetProperty("permissionsJson", out _) || body.TryGetProperty("permissions_json", out _) || body.TryGetProperty("permissions", out _);
            string? permissionsJson = hasPermissions ? ExtractPermissionsJson(body) : null;
            long parsedColor = 0;
            bool hasColor = body.TryGetProperty("color", out var colProp) && colProp.ValueKind == JsonValueKind.Number && colProp.TryGetInt64(out parsedColor);
            long? colorVal = hasColor ? parsedColor : null;
            bool hasIcon = body.TryGetProperty("iconName", out _) || body.TryGetProperty("icon_name", out _);
            string? iconName = hasIcon ? body.GetStringOrNull("iconName", "icon_name") : null;

            if (id > 0)
            {
                var existing = await conn.QuerySingleOrDefaultAsync<dynamic>(
                    "SELECT id, code, title, description, color, icon_name, permissions_json, is_system FROM CustomRoles WHERE id = @Id",
                    new { Id = id });

                if (existing == null)
                    return Result<bool>.Fail("لم يتم العثور على الدور المطلوب.");

                bool isSystem = existing.is_system != null && Convert.ToInt32(existing.is_system) == 1;
                string existingCode = Convert.ToString(existing.code) ?? string.Empty;
                if (isSystem && !secCtx.IsSuperUser)
                    return Result<bool>.Fail("غير مصرح: لا يمكن تعديل الأدوار الأساسية للنظام إلا من قبل الإدارة العليا.");

                if (isSystem || string.IsNullOrWhiteSpace(code))
                    code = existingCode;

                if (!secCtx.IsSuperUser && hasPermissions && ContainsPrivilegedPermission(permissionsJson))
                    return Result<bool>.Fail("غير مصرح: لا يمكنك منح صلاحية مسؤول النظام (admin).");

                if (string.IsNullOrWhiteSpace(title))
                    title = Convert.ToString(existing.title) ?? existingCode;

                if (!hasDescription)
                    description = (string?)existing.description;
                if (!hasPermissions)
                    permissionsJson = (string?)existing.permissions_json;
                if (!hasColor && existing.color != null)
                    colorVal = Convert.ToInt64(existing.color);
                if (!hasIcon)
                    iconName = (string?)existing.icon_name;

                if (ApprovalSecurityHelper.NormalizeRoleKey(code) == "admin" && !string.IsNullOrWhiteSpace(permissionsJson))
                {
                    permissionsJson = EnsureAdminCorePermissions(permissionsJson);
                }

                await conn.ExecuteAsync(@"
                    UPDATE CustomRoles 
                    SET code = @Code, title = @Title, description = @Description, color = @Color, icon_name = @IconName, permissions_json = @PermissionsJson
                    WHERE id = @Id",
                    new { Code = code, Title = title, Description = description, Color = colorVal, IconName = iconName, PermissionsJson = permissionsJson, Id = id });
            }
            else
            {
                if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(code))
                    return Result<bool>.Fail("كود الدور واسم الدور مطلوبان.");

                int duplicateRoleCount = await conn.ExecuteScalarAsync<int>(
                    "SELECT COUNT(1) FROM CustomRoles WHERE LOWER(code) = LOWER(@Code)",
                    new { Code = code });
                if (duplicateRoleCount > 0)
                    return Result<bool>.Fail("يوجد دور آخر بنفس الكود مسبقاً.");

                if (string.IsNullOrWhiteSpace(permissionsJson))
                    permissionsJson = "[]";

                if (!secCtx.IsSuperUser && (IsPrivilegedSystemRole(code) || ContainsPrivilegedPermission(permissionsJson)))
                    return Result<bool>.Fail("غير مصرح: لا يمكنك إنشاء دور بصلاحيات الإدارة العليا (admin).");

                await conn.QuerySingleAsync<int>(@"
                    INSERT INTO CustomRoles (code, title, description, color, icon_name, permissions_json, is_system, created_at)
                    VALUES (@Code, @Title, @Description, @Color, @IconName, @PermissionsJson, 0, @Now);
                    SELECT CAST(SCOPE_IDENTITY() AS INT);",
                    new { Code = code, Title = title, Description = description, Color = colorVal, IconName = iconName, PermissionsJson = permissionsJson, Now = DateTime.UtcNow.ToString("o") });
            }

            return Result<bool>.Ok(true, "تم حفظ الصلاحيات والدور بنجاح.");
        }

        public async Task<Result<bool>> DeleteRoleAsync(int actorUserId, string actorRole, int id)
        {
            if (id <= 0)
                return Result<bool>.Fail("معرف الدور غير صالح.");

            using var conn = _db.CreateConnection();
            var secCtx = await ApprovalSecurityHelper.GetUserSecurityContextAsync(conn, null, actorUserId, actorRole);
            if (!secCtx.IsActive || !secCtx.HasPermission("manage_roles"))
                return Result<bool>.Fail("غير مصرح: لا يملك صلاحية إدارة الأدوار والصلاحيات (manage_roles).");

            var role = await conn.QuerySingleOrDefaultAsync<dynamic>(
                "SELECT id, code, is_system FROM CustomRoles WHERE id = @Id", new { Id = id });

            if (role == null)
                return Result<bool>.Fail("لم يتم العثور على الدور المطلوب.");

            bool isSystem = role.is_system != null && Convert.ToInt32(role.is_system) == 1;
            if (isSystem)
                return Result<bool>.Fail("لا يمكن حذف الأدوار الأساسية للنظام.");

            string roleCode = Convert.ToString(role.code) ?? string.Empty;
            int assignedCount = await conn.ExecuteScalarAsync<int>(
                "SELECT COUNT(1) FROM Users WHERE LOWER(role) = LOWER(@RoleCode)",
                new { RoleCode = roleCode });
            if (assignedCount > 0)
                return Result<bool>.Fail("لا يمكن حذف هذا الدور لأنه مرتبط بمستخدمين حاليين.");

            await conn.ExecuteAsync("DELETE FROM CustomRoles WHERE id = @Id AND COALESCE(is_system, 0) = 0", new { Id = id });
            return Result<bool>.Ok(true, "تم حذف الدور بنجاح.");
        }
    }
}