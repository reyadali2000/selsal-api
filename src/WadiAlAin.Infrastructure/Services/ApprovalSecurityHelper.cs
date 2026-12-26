using Dapper;
using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WadiAlAin.Infrastructure.Services
{
    public sealed class RoleCapabilities
    {
        public bool IsAdmin { get; init; }
        public bool IsGeneralManager { get; init; }
        public bool IsQualityManager { get; init; }
        public bool IsQualitySupervisor { get; init; }
        public bool IsFactoryManager { get; init; }
        public bool HasApproveQS { get; init; }
        public bool HasApproveQM { get; init; }
        public bool HasApproveGM { get; init; }
        public bool CanReject { get; init; }
        public bool CanCorrectiveSubmit { get; init; }
        public bool CanDesignReports { get; init; }
        public HashSet<string> Permissions { get; init; } = new(StringComparer.OrdinalIgnoreCase);

        public bool HasPermission(string code)
            => !string.IsNullOrWhiteSpace(code) && (IsAdmin || IsGeneralManager || Permissions.Contains(code));

        public bool HasAnyPermission(params string[] codes)
            => IsAdmin || IsGeneralManager || (codes != null && codes.Any(c => !string.IsNullOrWhiteSpace(c) && Permissions.Contains(c)));

        public bool CanFillDynamicReport(int templateId, string? category = null)
        {
            if (IsAdmin || IsGeneralManager) return true;
            if (templateId <= 0) return false;

            if (Permissions.Contains($"fill_dyn_rpt_{templateId}"))
                return true;

            bool hasAnySpecific = Permissions.Any(p =>
                p.StartsWith("fill_dyn_rpt_", StringComparison.OrdinalIgnoreCase) ||
                p.StartsWith("view_dyn_rpt_", StringComparison.OrdinalIgnoreCase) ||
                p.StartsWith("enabled_dyn_rpt_", StringComparison.OrdinalIgnoreCase));

            if (hasAnySpecific)
                return false;

            string catNorm = (category ?? string.Empty).Trim().ToLowerInvariant();
            if (catNorm is "2" or "food_safety" or "foodsafety" or "hygiene" ||
                catNorm.Contains("سلامة") || catNorm.Contains("صحة"))
            {
                return Permissions.Contains("fill_food_safety_dynamic_reports") || Permissions.Contains("fill_dynamic_reports");
            }

            if (catNorm is "1" or "quality" or "quality_control" ||
                catNorm.Contains("جودة"))
            {
                return Permissions.Contains("fill_quality_dynamic_reports") || Permissions.Contains("fill_dynamic_reports");
            }

            return Permissions.Contains("fill_dynamic_reports")
                || Permissions.Contains("fill_quality_dynamic_reports")
                || Permissions.Contains("fill_food_safety_dynamic_reports");
        }
    }

    public sealed class UserSecurityContext
    {
        public int UserId { get; init; }
        public string Username { get; init; } = string.Empty;
        public string Role { get; init; } = string.Empty;
        public int? BranchId { get; init; }
        public bool IsActive { get; init; }
        public RoleCapabilities Capabilities { get; init; } = new();

        public bool IsSuperUser => IsActive && (Capabilities.IsAdmin || Capabilities.IsGeneralManager);

        public bool HasPermission(string code) => IsActive && Capabilities.HasPermission(code);

        public bool HasAnyPermission(params string[] codes) => IsActive && Capabilities.HasAnyPermission(codes);

        public int? GetEffectiveBranchId(int? requestedBranchId)
            => (!IsSuperUser && BranchId.HasValue && BranchId.Value > 0) ? BranchId.Value : requestedBranchId;
    }

    public sealed class ActorSignatureContext
    {
        public int UserId { get; init; }
        public string ActorName { get; init; } = string.Empty;
        public string ActorPosition { get; init; } = string.Empty;
        public string ActorStamp => string.IsNullOrWhiteSpace(ActorPosition)
            ? ActorName
            : $"{ActorName} ({ActorPosition})";
        public byte[]? SignatureBlob { get; init; }
        public string? SignatureHash { get; init; }
        public string? SignatureType { get; init; }
    }

    /// <summary>
    /// محرك مشترك للتحقق من الصلاحيات، آلة الحالة، هوية المعتمد وتجميد التوقيع الرقمي عبر جميع أنواع التقارير.
    /// </summary>
    public static class ApprovalSecurityHelper
    {
        public static string NormalizeRoleKey(string? value)
        {
            return (value ?? string.Empty)
                .Trim()
                .ToLowerInvariant()
                .Replace("_", string.Empty)
                .Replace(" ", string.Empty);
        }

        public static int? ResolveWorkflowIdForApprovalType(string? approvalType)
        {
            return (approvalType ?? "two_level").Trim().ToLowerInvariant() switch
            {
                "single_level" => 2,
                "three_level_lab" => 3,
                "three_level" => 4,
                "three_level_qm" => 5,
                "none" => null,
                _ => 1
            };
        }

        public static int GetStepOrderForStatus(string currentAppStatus, string approvalType)
        {
            bool hasFirstLevel = approvalType is "three_level" or "three_level_qm" or "three_level_lab";
            if (hasFirstLevel)
            {
                return currentAppStatus switch
                {
                    "Pending_QS" or "Pending_Lab" => 1,
                    "Pending_QM" or "Pending_QM_Decision" => 2,
                    "Pending_GM" or "Pending_GM_Decision" => 3,
                    _ => 1
                };
            }

            return currentAppStatus switch
            {
                "Pending_QM" or "Pending_QM_Decision" => 1,
                "Pending_GM" or "Pending_GM_Decision" => 2,
                _ => 1
            };
        }

        public static bool IsTerminalStatus(string? status)
        {
            return status is "Approved" or "Closed" or "Rejected_By_GM" or "Rejected_Final";
        }

        public static string NormalizeTargetStatus(string? rawStatus, string? gmDecision = null, string? previousStatus = null)
        {
            string trimmed = (rawStatus ?? string.Empty).Trim();
            string normalized = trimmed switch
            {
                "Approved_QM" or "Approved_Stage1_QM" => "Pending_GM",
                "Approved_GM" or "Approved_Micro_GM" => "Approved",
                "Approved_Stage1_GM" => "Awaiting_Micro_Results",
                "Approved_Micro_QM" => "Pending_Micro_GM",
                _ => trimmed
            };

            if (!string.IsNullOrWhiteSpace(gmDecision))
            {
                string gmd = gmDecision.Trim();
                if (gmd is "Approve_Concession" or "Reject_Dispose" or "Approved")
                    return normalized == "Awaiting_Micro_Results" ? "Awaiting_Micro_Results" : "Closed";

                if (gmd == "Rework")
                    return "Pending_QM";

                if (gmd == "Rejected")
                {
                    if (normalized is "Corrective_In_Progress" or "Rejected_Final" or "Rejected_By_GM" or "Pending_GM_Decision")
                        return normalized;

                    if (previousStatus == "Pending_GM_Decision" || string.IsNullOrWhiteSpace(normalized))
                        return "Rejected_By_GM";
                }
            }

            return normalized;
        }

        public static bool IsRejectionTransition(string previousStatus, string nextStatus, string? gmDecision = null)
        {
            if (nextStatus is "Rejected" or "Rejected_By_GM" or "Rejected_Final"
                or "Micro_Rejected" or "Micro_Resample_Pending")
                return true;

            if (nextStatus is "Corrective_In_Progress" or "Micro_Corrective_In_Progress")
            {
                return previousStatus is not "Rejected"
                    and not "Corrective_In_Progress"
                    and not "Micro_Rejected"
                    and not "Micro_Resample_Pending"
                    and not "Micro_Corrective_In_Progress";
            }

            if (string.Equals(gmDecision, "Rejected", StringComparison.OrdinalIgnoreCase) &&
                previousStatus is "Pending_QM" or "Pending_GM" or "Pending_QM_Decision" or "Pending_GM_Decision")
                return true;

            return false;
        }

        public static int ComputeNextRejectionCount(int dbRejectionCount, string previousStatus, string nextStatus)
        {
            if (nextStatus is "Pending_GM_Decision" or "Rejected_By_GM" or "Rejected_Final")
            {
                if (previousStatus == "Pending_GM_Decision")
                    return dbRejectionCount < 2 ? 2 : dbRejectionCount;
                return dbRejectionCount < 1 ? 2 : dbRejectionCount + 1;
            }
            return dbRejectionCount + 1;
        }

        public static bool IsValidTransition(string currentStatus, string nextStatus, bool isSingleLevel = false)
        {
            if (IsTerminalStatus(currentStatus))
            {
                return currentStatus == "Closed" && nextStatus is "Pending_Micro_QM" or "Awaiting_Micro_Results";
            }

            if (currentStatus == nextStatus)
            {
                return currentStatus is "Draft" or "Returned" or "Corrective_In_Progress" or "Rejected";
            }

            return currentStatus switch
            {
                "Draft" or "Returned" or "مسودة" => nextStatus is "Draft" or "Pending_Lab" or "Pending_QS" or "Pending_QM"
                                                     || (isSingleLevel && nextStatus == "Approved"),
                "Pending_Lab" => nextStatus is "Pending_QS" or "Pending_QM" or "Rejected" or "Corrective_In_Progress" or "Returned",
                "Pending_QS" => nextStatus is "Pending_QM" or "Rejected" or "Corrective_In_Progress" or "Returned",
                "Pending_QM" => nextStatus is "Pending_GM" or "Awaiting_Micro_Results" or "Rejected" or "Corrective_In_Progress" or "Pending_GM_Decision" or "Rejected_By_GM" or "Returned"
                                || (isSingleLevel && nextStatus is "Approved" or "Rejected_Final"),
                "Pending_GM" => nextStatus is "Approved" or "Awaiting_Micro_Results" or "Rejected" or "Corrective_In_Progress" or "Rejected_By_GM" or "Pending_QM" or "Returned",
                "Rejected" => nextStatus is "Pending_Lab" or "Pending_QS" or "Pending_QM" or "Pending_QM_Decision" or "Pending_GM_Decision" or "Corrective_In_Progress" or "Rejected_Final" or "Rejected_By_GM",
                "Corrective_In_Progress" => nextStatus is "Pending_QM_Decision" or "Pending_QM" or "Pending_GM_Decision" or "Corrective_In_Progress" or "Rejected_Final" or "Rejected_By_GM",
                "Pending_QM_Decision" => nextStatus is "Pending_GM_Decision" or "Awaiting_Micro_Results" or "Corrective_In_Progress" or "Rejected_By_GM" or "Rejected_Final" or "Pending_QM"
                                         || (isSingleLevel && nextStatus is "Closed" or "Approved"),
                "Pending_GM_Decision" => nextStatus is "Closed" or "Approved" or "Awaiting_Micro_Results" or "Corrective_In_Progress" or "Rejected_By_GM" or "Rejected_Final" or "Pending_QM",
                "Awaiting_Micro_Results" or "Micro_Resample_Pending" or "Micro_Rejected" or "Micro_Corrective_In_Progress" => nextStatus is "Pending_Micro_QM" or "Pending_QM_Decision" or "Micro_Corrective_In_Progress" or "Micro_Resample_Pending",
                "Pending_Micro_QM" => nextStatus is "Pending_Micro_GM" or "Micro_Rejected" or "Micro_Resample_Pending" or "Micro_Corrective_In_Progress"
                                      || (isSingleLevel && nextStatus is "Approved" or "Rejected_Final"),
                "Pending_Micro_GM" => nextStatus is "Approved" or "Micro_Rejected" or "Micro_Resample_Pending" or "Micro_Corrective_In_Progress",
                _ => false
            };
        }

        private static readonly string[] AllStandardPermissions =
        {
            "dept_quality", "dept_food_safety",
            "enabled_rpt_raw_material", "fill_rpt_raw_material", "view_rpt_raw_material", "print_rpt_raw_material",
            "enabled_rpt_final_product", "fill_rpt_final_product", "view_rpt_final_product", "print_rpt_final_product",
            "enabled_rpt_raw_water", "fill_rpt_raw_water", "view_rpt_raw_water", "print_rpt_raw_water",
            "enabled_rpt_hygiene", "fill_rpt_hygiene", "view_rpt_hygiene", "print_rpt_hygiene",
            "create_water_reports", "create_raw_material_reports", "create_hygiene_reports",
            "fill_dynamic_reports", "fill_quality_dynamic_reports", "fill_food_safety_dynamic_reports",
            "view_reports", "edit_reports", "delete_reports", "design_dynamic_reports",
            "fill_health_reports", "view_health_reports",
            "approve_qsupervisor", "approve_qm", "approve_gm", "reject_reports",
            "view_shifts", "manage_shifts", "manage_users", "manage_roles", "manage_settings", "manage_products",
            "manage_daily_workers", "view_daily_workers_commitment", "view_factory_compliance_report",
            "export_pdf", "manage_signature", "change_password"
        };

        public static async Task<(HashSet<string> Permissions, bool MatchedInDb)> ResolveRolePermissionsAsync(
            IDbConnection conn,
            IDbTransaction? trans,
            string? role)
        {
            var permSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string rawRole = (role ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(rawRole))
                return (permSet, false);

            string normRole = NormalizeRoleKey(rawRole);
            bool matchedInDb = false;

            try
            {
                var roles = (await conn.QueryAsync<(string? Code, string? Title, string? PermissionsJson)>(
                    "SELECT code AS Code, title AS Title, permissions_json AS PermissionsJson FROM CustomRoles",
                    transaction: trans)).AsList();

                // مطابقة تامة أولاً غير حساسة لحالة الأحرف لتجنب تداخل الأدوار المتشابهة بالاسم
                var exactMatches = roles
                    .Where(r => string.Equals((r.Code ?? string.Empty).Trim(), rawRole, StringComparison.OrdinalIgnoreCase)
                             || string.Equals((r.Title ?? string.Empty).Trim(), rawRole, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                var matchedRows = exactMatches.Count > 0
                    ? exactMatches
                    : roles.Where(r => NormalizeRoleKey(r.Code) == normRole || NormalizeRoleKey(r.Title) == normRole).ToList();

                if (matchedRows.Count > 0)
                {
                    matchedInDb = true;
                    foreach (var r in matchedRows)
                    {
                        if (!string.IsNullOrWhiteSpace(r.PermissionsJson))
                        {
                            try
                            {
                                var parsed = JsonSerializer.Deserialize<List<string>>(r.PermissionsJson);
                                if (parsed != null)
                                {
                                    foreach (var p in parsed)
                                    {
                                        if (!string.IsNullOrWhiteSpace(p))
                                            permSet.Add(p.Trim());
                                    }
                                }
                            }
                            catch { }
                        }
                    }
                }
            }
            catch { }

            bool isAdminOrGm = normRole is "admin" or "generalmanager" or "gmanager"
                               || rawRole.Contains("مدير عام")
                               || rawRole.Contains("مسؤول النظام")
                               || permSet.Contains("admin");

            if (isAdminOrGm)
            {
                foreach (var p in AllStandardPermissions)
                    permSet.Add(p);
            }
            else
            {
                if (permSet.Contains("create_water_reports") || permSet.Contains("fill_rpt_final_product") ||
                    permSet.Contains("view_rpt_final_product") || permSet.Contains("fill_quality_dynamic_reports"))
                {
                    permSet.Add("dept_quality");
                    permSet.Add("enabled_rpt_final_product");
                    permSet.Add("enabled_rpt_raw_water");
                }
                if (permSet.Contains("create_raw_material_reports") || permSet.Contains("fill_rpt_raw_material"))
                {
                    permSet.Add("dept_quality");
                    permSet.Add("enabled_rpt_raw_material");
                }
                if (permSet.Contains("create_hygiene_reports") || permSet.Contains("fill_health_reports") ||
                    permSet.Contains("view_health_reports") || permSet.Contains("fill_food_safety_dynamic_reports") ||
                    permSet.Contains("fill_rpt_hygiene"))
                {
                    permSet.Add("dept_food_safety");
                    permSet.Add("enabled_rpt_hygiene");
                    permSet.Add("view_rpt_hygiene");
                    permSet.Add("print_rpt_hygiene");
                }
                if (permSet.Contains("view_reports"))
                {
                    permSet.Add("dept_quality");
                    permSet.Add("view_rpt_final_product");
                    permSet.Add("view_rpt_raw_water");
                    permSet.Add("view_rpt_raw_material");
                    permSet.Add("enabled_rpt_final_product");
                    permSet.Add("enabled_rpt_raw_water");
                    permSet.Add("enabled_rpt_raw_material");
                }
                if (permSet.Contains("approve_qm"))
                {
                    permSet.Add("approve_qsupervisor");
                }
                if (matchedInDb || permSet.Count > 0)
                {
                    permSet.Add("manage_signature");
                    permSet.Add("change_password");
                }
            }

            return (permSet, matchedInDb);
        }

        public static async Task<RoleCapabilities> GetRoleCapabilitiesAsync(IDbConnection conn, IDbTransaction? trans, string? role)
        {
            string rawRole = (role ?? string.Empty).Trim();
            string normRole = NormalizeRoleKey(rawRole);
            var (perms, matchedInDb) = await ResolveRolePermissionsAsync(conn, trans, rawRole);

            bool isAdmin = normRole == "admin" || rawRole.Contains("مسؤول النظام") || perms.Contains("admin");
            bool isGm = isAdmin || normRole is "generalmanager" or "gmanager" || rawRole.Contains("مدير عام");
            bool isQm = isAdmin || normRole is "qualitymanager" or "qm" || rawRole.Contains("مدير الجودة");
            bool isQs = isAdmin || normRole is "qualitysupervisor" or "qs" or "labtechnician"
                        || rawRole.Contains("مشرف الجودة")
                        || rawRole.Contains("مسئول المختبر")
                        || rawRole.Contains("مسؤول المختبر")
                        || rawRole.Contains("مختبر");
            bool isFm = isAdmin || normRole is "factorymanager" or "gm" or "gm2" || rawRole.Contains("مدير المصنع");
            bool isSpecialist = normRole is "qualityspecialist" or "foodsafetyengineer" or "inspector";

            bool hasApproveQS = matchedInDb
                ? (isAdmin || isGm || perms.Contains("approve_qsupervisor"))
                : (isAdmin || isGm || isQm || isQs || perms.Contains("approve_qsupervisor"));

            bool hasApproveQM = matchedInDb
                ? (isAdmin || isGm || perms.Contains("approve_qm"))
                : (isAdmin || isGm || isQm || perms.Contains("approve_qm"));

            bool hasApproveGM = matchedInDb
                ? (isAdmin || isGm || perms.Contains("approve_gm"))
                : (isAdmin || isGm || isFm || perms.Contains("approve_gm"));

            bool canReject = matchedInDb
                ? (isAdmin || isGm || perms.Contains("reject_reports"))
                : (isAdmin || isGm || isFm || isQm || perms.Contains("reject_reports"));

            bool hasCorrectivePerm = perms.Any(p => p is "edit_reports"
                                                      or "create_reports"
                                                      or "create_water_reports"
                                                      or "create_raw_material_reports"
                                                      or "create_hygiene_reports"
                                                      or "fill_health_reports"
                                                      or "fill_dynamic_reports"
                                                      or "fill_quality_dynamic_reports"
                                                      or "fill_food_safety_dynamic_reports"
                                                      or "reject_reports"
                                                  || p.StartsWith("fill_dyn_rpt_", StringComparison.OrdinalIgnoreCase)
                                                  || p.StartsWith("fill_rpt_", StringComparison.OrdinalIgnoreCase));

            bool canCorrective = matchedInDb
                ? (isAdmin || isGm || hasCorrectivePerm)
                : (isAdmin || isGm || isQm || isQs || isFm || isSpecialist || hasCorrectivePerm);

            bool canDesign = matchedInDb
                ? (isAdmin || isGm || perms.Contains("design_dynamic_reports"))
                : (isAdmin || isGm || isQm || perms.Contains("design_dynamic_reports"));

            return new RoleCapabilities
            {
                IsAdmin = isAdmin,
                IsGeneralManager = isGm,
                IsQualityManager = isQm,
                IsQualitySupervisor = isQs,
                IsFactoryManager = isFm,
                HasApproveQS = hasApproveQS,
                HasApproveQM = hasApproveQM,
                HasApproveGM = hasApproveGM,
                CanReject = canReject,
                CanCorrectiveSubmit = canCorrective,
                CanDesignReports = canDesign,
                Permissions = perms
            };
        }

        public static async Task<UserSecurityContext> GetUserSecurityContextAsync(
            IDbConnection conn,
            IDbTransaction? trans,
            int userId,
            string? fallbackRole = null,
            int? fallbackBranchId = null)
        {
            if (userId > 0)
            {
                var user = await conn.QuerySingleOrDefaultAsync<dynamic>(
                    "SELECT id, username, role, branch_id, is_active FROM Users WHERE id = @UserId",
                    new { UserId = userId },
                    transaction: trans);

                if (user == null)
                {
                    return new UserSecurityContext
                    {
                        UserId = userId,
                        Username = string.Empty,
                        Role = string.Empty,
                        BranchId = null,
                        IsActive = false,
                        Capabilities = new RoleCapabilities()
                    };
                }

                bool isActive = user.is_active is bool b ? b : Convert.ToInt32(user.is_active ?? 0) == 1;
                string dbUsername = Convert.ToString(user.username) ?? string.Empty;
                string dbRole = Convert.ToString(user.role) ?? fallbackRole ?? string.Empty;
                int? dbBranchId = user.branch_id == null ? null : Convert.ToInt32(user.branch_id);

                if (!isActive)
                {
                    return new UserSecurityContext
                    {
                        UserId = userId,
                        Username = dbUsername,
                        Role = dbRole,
                        BranchId = dbBranchId,
                        IsActive = false,
                        Capabilities = new RoleCapabilities()
                    };
                }

                var caps = await GetRoleCapabilitiesAsync(conn, trans, dbRole);
                return new UserSecurityContext
                {
                    UserId = userId,
                    Username = dbUsername,
                    Role = dbRole,
                    BranchId = dbBranchId,
                    IsActive = true,
                    Capabilities = caps
                };
            }

            string resolvedFallbackRole = (fallbackRole ?? string.Empty).Trim();
            var fallbackCaps = await GetRoleCapabilitiesAsync(conn, trans, resolvedFallbackRole);
            return new UserSecurityContext
            {
                UserId = userId,
                Username = string.Empty,
                Role = resolvedFallbackRole,
                BranchId = fallbackBranchId,
                IsActive = !string.IsNullOrWhiteSpace(resolvedFallbackRole),
                Capabilities = fallbackCaps
            };
        }

        public static bool CanActOnStage(RoleCapabilities caps, string currentAppStatus, string action, bool isSpecialistCorrective)
        {
            if (caps.IsAdmin || caps.IsGeneralManager) return true;
            if (isSpecialistCorrective) return caps.CanCorrectiveSubmit;

            bool stageAllowed = currentAppStatus switch
            {
                "Pending_Lab" or "Pending_QS" => caps.HasApproveQS,
                "Pending_QM" or "Pending_QM_Decision" or "Pending_Micro_QM" => caps.HasApproveQM,
                "Pending_GM" or "Pending_GM_Decision" or "Pending_Micro_GM" => caps.HasApproveGM,
                "Awaiting_Micro_Results" or "Micro_Resample_Pending" or "Micro_Rejected" or "Micro_Corrective_In_Progress"
                    => caps.HasApproveQS || caps.CanCorrectiveSubmit || caps.HasApproveQM,
                "Draft" or "Returned" => caps.CanCorrectiveSubmit,
                _ => false
            };

            if (!stageAllowed) return false;
            if (action == "Rejected")
            {
                return caps.CanReject || currentAppStatus switch
                {
                    "Pending_Lab" or "Pending_QS" => caps.HasApproveQS,
                    "Pending_QM" or "Pending_QM_Decision" or "Pending_Micro_QM" => caps.HasApproveQM,
                    "Pending_GM" or "Pending_GM_Decision" or "Pending_Micro_GM" => caps.HasApproveGM,
                    _ => false
                };
            }

            return true;
        }

        public static bool MatchesWorkflowStepRole(RoleCapabilities caps, string requiredRole)
        {
            if (caps.IsAdmin || caps.IsGeneralManager) return true;
            string reqNorm = NormalizeRoleKey(requiredRole);
            return reqNorm switch
            {
                "qualitysupervisor" or "qs" or "labtechnician" => caps.HasApproveQS,
                "qualitymanager" or "qm" => caps.HasApproveQM,
                "factorymanager" or "gm" or "gm2" => caps.HasApproveGM,
                _ => false
            };
        }

        public static string ComputeSha256Hex(string input)
        {
            using var sha = SHA256.Create();
            var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(input));
            var sb = new StringBuilder(bytes.Length * 2);
            foreach (var b in bytes)
            {
                sb.Append(b.ToString("x2"));
            }
            return sb.ToString();
        }

        public static int ResolveRecordBranchId(object? branchVal)
        {
            return int.TryParse(Convert.ToString(branchVal), out int b) && b > 0 ? b : 1;
        }

        public static async Task<ActorSignatureContext> ResolveActorAndSignatureAsync(
            IDbConnection conn,
            IDbTransaction? trans,
            int userId,
            string? fallbackUsername,
            string? fallbackRole,
            string? fallbackSigHash = null,
            string? fallbackSigType = null)
        {
            string actorName = fallbackUsername ?? string.Empty;
            string actorPosition = fallbackRole ?? string.Empty;
            byte[]? signatureBlob = null;
            string? signatureHash = fallbackSigHash;
            string? signatureType = fallbackSigType;

            if (userId > 0)
            {
                var actor = await conn.QuerySingleOrDefaultAsync<dynamic>(
                    "SELECT full_name, job_title FROM Users WHERE id = @UserId",
                    new { UserId = userId },
                    trans);

                if (actor != null)
                {
                    if (!string.IsNullOrWhiteSpace((string?)actor.full_name))
                        actorName = (string)actor.full_name;
                    if (!string.IsNullOrWhiteSpace((string?)actor.job_title))
                        actorPosition = (string)actor.job_title;
                }

                var userSig = await conn.QuerySingleOrDefaultAsync<dynamic>(
                    "SELECT TOP 1 signature_data, signature_hash, signature_type FROM user_signatures WHERE user_id = @UserId AND is_active = 1 ORDER BY id DESC",
                    new { UserId = userId },
                    trans);

                if (userSig != null)
                {
                    string? sigDataStr = (string?)userSig.signature_data;
                    if (!string.IsNullOrWhiteSpace(sigDataStr))
                    {
                        try
                        {
                            var b64 = sigDataStr.Contains(',') ? sigDataStr.Split(',')[1] : sigDataStr;
                            signatureBlob = Convert.FromBase64String(b64.Trim());
                        }
                        catch
                        {
                            signatureBlob = null;
                        }
                    }

                    signatureHash = (string?)userSig.signature_hash ?? signatureHash;
                    signatureType = (string?)userSig.signature_type ?? signatureType;
                }
            }

            if (string.IsNullOrWhiteSpace(actorName))
                actorName = "System";

            return new ActorSignatureContext
            {
                UserId = userId,
                ActorName = actorName,
                ActorPosition = actorPosition,
                SignatureBlob = signatureBlob,
                SignatureHash = signatureHash,
                SignatureType = signatureType
            };
        }

        public static async Task InsertApprovalHistoryAsync(
            IDbConnection conn,
            IDbTransaction? trans,
            string entityType,
            int recordId,
            int? stepId,
            string stepName,
            string action,
            ActorSignatureContext actor,
            string role,
            string actedAtIso,
            string? comments,
            string previousStatus,
            string newStatus,
            string? documentHash)
        {
            await conn.ExecuteAsync(@"
                INSERT INTO report_approvals (
                    entity_type, record_id, step_id, step_name, action,
                    acted_by, acted_by_user_id, action_by_position,
                    actor_id, actor_name, role,
                    acted_at, comments, previous_status, new_status,
                    signature_snapshot_blob, signature_hash, signature_type, document_hash)
                VALUES (
                    @entityType, @recordId, @stepId, @stepName, @action,
                    @actorName, @userId, @actorPosition,
                    @userId, @actorName, @role,
                    @actedAt, @comments, @previousStatus, @newStatus,
                    @signatureBlob, @signatureHash, @signatureType, @documentHash)",
                new
                {
                    entityType,
                    recordId,
                    stepId,
                    stepName,
                    action,
                    actorName = actor.ActorName,
                    userId = actor.UserId > 0 ? (int?)actor.UserId : null,
                    actorPosition = actor.ActorPosition,
                    role,
                    actedAt = actedAtIso,
                    comments,
                    previousStatus,
                    newStatus,
                    signatureBlob = actor.SignatureBlob,
                    signatureHash = actor.SignatureHash,
                    signatureType = actor.SignatureType,
                    documentHash
                },
                trans);
        }
    }
}
