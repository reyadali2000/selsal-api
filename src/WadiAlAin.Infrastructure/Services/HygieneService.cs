using Dapper;
using WadiAlAin.Application.Common.Interfaces;
using WadiAlAin.Application.Common.Models;
using WadiAlAin.Application.Interfaces;
using WadiAlAin.Application.Common.Helpers;
using WadiAlAin.Application.DTOs.Common;
using System.Text.Json;

namespace WadiAlAin.Infrastructure.Services
{
    public class HygieneService : IHygieneService
    {
        private readonly IDbConnectionFactory _db;
        private readonly IAuditService _audit;

        public HygieneService(IDbConnectionFactory db, IAuditService audit)
        {
            _db = db;
            _audit = audit;
        }

        public async Task<IEnumerable<dynamic>> GetReportsAsync(int? branchId)
        {
            using var conn = _db.CreateConnection();
            string sql = "SELECT * FROM HygieneReports";
            if (branchId.HasValue && branchId.Value > 0)
            {
                if (branchId.Value == 1)
                    sql += " WHERE (branch_id = 1 OR branch_id IS NULL OR branch_id = 0)";
                else
                    sql += " WHERE branch_id = @BranchId";
            }
            sql += " ORDER BY id DESC";
            return await conn.QueryAsync<dynamic>(sql, new { BranchId = branchId });
        }

        public async Task<Result<dynamic>> GetReportDetailsAsync(int id, int? effectiveBranchId = null)
        {
            using var conn = _db.CreateConnection();
            var report = await conn.QuerySingleOrDefaultAsync<dynamic>(
                "SELECT * FROM HygieneReports WHERE id = @Id", new { Id = id });

            if (report == null)
                return Result<dynamic>.Fail("لم يتم العثور على تقرير النظافة.");

            if (effectiveBranchId.HasValue)
            {
                int repBranch = ApprovalSecurityHelper.ResolveRecordBranchId((object?)report.branch_id);
                if (repBranch != effectiveBranchId.Value)
                    return Result<dynamic>.Fail("غير مصرح لك بالاطلاع على سجلات تابعة لمصنع آخر.");
            }

            var employees = await conn.QueryAsync<dynamic>(@"
                SELECT l.id AS log_id, l.employee_id, COALESCE(l.checklist_id, 1) AS checklist_id,
                       COALESCE(dw.full_name, e.full_name, 'عامل') AS full_name,
                       COALESCE(dw.job_title, e.job_title, 'عامل إنتاج') AS job_title
                FROM HygieneLogs l
                LEFT JOIN DailyWorkers dw ON l.employee_id = dw.id
                LEFT JOIN Employees e ON l.employee_id = e.id
                WHERE l.report_id = @ReportId
                ORDER BY l.id ASC", new { ReportId = id });

            var details = await conn.QueryAsync<dynamic>(@"
                SELECT d.id, d.hygiene_log_id, l.employee_id, d.checklist_item_id, d.is_compliant, d.notes
                FROM HygieneLogDetails d
                INNER JOIN HygieneLogs l ON d.hygiene_log_id = l.id
                WHERE l.report_id = @ReportId", new { ReportId = id });

            var criteria = await conn.QueryAsync<dynamic>(@"
                SELECT id, checklist_id, item_name 
                FROM ChecklistItems 
                WHERE checklist_id = 1
                ORDER BY id ASC");

            var approvals = await conn.QueryAsync<dynamic>(
                "SELECT * FROM report_approvals WHERE entity_type = 'Hygiene' AND record_id = @ReportId ORDER BY id",
                new { ReportId = id });

            return Result<dynamic>.Ok(new
            {
                Report = report,
                Employees = employees,
                Details = details,
                Criteria = criteria,
                Logs = employees,
                Approvals = approvals
            });
        }

        public async Task<Result<int>> SaveReportAsync(
            JsonElement body,
            int? effectiveBranchId = null,
            int userId = 0,
            string username = "",
            string role = "")
        {
            using var conn = _db.CreateConnection();
            conn.Open();
            using var trans = conn.BeginTransaction();

            try
            {
                int reportId = body.GetInt("id", null, 0);
                string createdAt = body.GetString("createdAt", "created_at", null, DateTime.UtcNow.ToString("o"));
                string supervisorName = body.GetString("supervisorName", "supervisor_name", null, "أخصائي الجودة");
                int employeeCount = body.GetInt("employeeCount", "employee_count", 0);
                string requestedStatus = body.GetString("approvalStatus", "approval_status", null, "Pending_QS");
                string approvalStatus = requestedStatus is "Draft" or "مسودة" or "Pending_QS" or "Pending_QM" or "Pending_QM_Decision"
                    ? requestedStatus
                    : "Pending_QS";
                int branchId = body.GetInt("branchId", "branch_id", 1);
                if (effectiveBranchId.HasValue)
                    branchId = effectiveBranchId.Value;

                string branchName = body.GetString("branchName", "branch_name", null, "مصنع أرتل");
                int shiftId = body.GetInt("shiftId", "shift_id", 1);
                string shiftName = body.GetString("shiftName", "shift_name", null, "الوردية الأولى");

                var secCtx = await ApprovalSecurityHelper.GetUserSecurityContextAsync(conn, trans, userId, role, effectiveBranchId);
                if (!secCtx.IsActive)
                    return Result<int>.Fail("غير مصرح: الحساب غير نشط أو غير موجود.");

                var caps = secCtx.Capabilities;
                var enforcedBranchId = secCtx.GetEffectiveBranchId(effectiveBranchId);
                if (enforcedBranchId.HasValue)
                    branchId = enforcedBranchId.Value;

                var existingRow = reportId > 0
                    ? await conn.QuerySingleOrDefaultAsync<dynamic>(
                        "SELECT id, branch_id, approval_status FROM HygieneReports WHERE id = @reportId",
                        new { reportId }, trans)
                    : null;

                bool existsInDb = existingRow != null;
                bool canSave = secCtx.HasAnyPermission("create_hygiene_reports", "fill_rpt_hygiene", "fill_health_reports") ||
                               (existsInDb && (secCtx.HasPermission("edit_reports") || caps.CanCorrectiveSubmit));
                if (!canSave)
                    return Result<int>.Fail("غير مصرح: لا تملك صلاحية إنشاء أو تعديل تقارير النظافة.");

                string existingStatus = "Draft";
                bool isResubmission = false;
                bool isNewReviewCycle = false;

                if (existsInDb)
                {
                    if (enforcedBranchId.HasValue)
                    {
                        int repBranch = ApprovalSecurityHelper.ResolveRecordBranchId((object?)existingRow!.branch_id);
                        if (repBranch != enforcedBranchId.Value)
                            return Result<int>.Fail("غير مصرح لك بتعديل تقرير تابع لمصنع آخر.");
                    }

                    existingStatus = !string.IsNullOrWhiteSpace((string?)existingRow!.approval_status)
                        ? ((string)existingRow.approval_status).Trim()
                        : "Draft";

                    bool isEditable = existingStatus is "Draft" or "مسودة"
                        or "Rejected" or "Returned" or "Corrective_In_Progress";

                    if (!isEditable && !caps.IsAdmin)
                        return Result<int>.Fail($"لا يمكن تعديل بيانات التقرير في حالته الحالية ({existingStatus}).");

                    isNewReviewCycle = (existingStatus is "Rejected" or "Returned" or "Corrective_In_Progress") &&
                                       (approvalStatus is "Pending_QS" or "Pending_QM");
                    isResubmission = isNewReviewCycle ||
                                     ((existingStatus is "Rejected" or "Returned" or "Corrective_In_Progress") &&
                                      approvalStatus == "Pending_QM_Decision");

                    await conn.ExecuteAsync(@"
                        UPDATE HygieneReports SET 
                            supervisor_name = @SupervisorName, employee_count = @EmployeeCount, approval_status = @ApprovalStatus, 
                            branch_id = @BranchId, branch_name = @BranchName, shift_id = @ShiftId, shift_name = @ShiftName,
                            qm_approved_by = CASE WHEN @ClearStamps = 1 THEN NULL ELSE qm_approved_by END,
                            qm_approved_at = CASE WHEN @ClearStamps = 1 THEN NULL ELSE qm_approved_at END,
                            gm_approved_by = CASE WHEN @ClearStamps = 1 THEN NULL ELSE gm_approved_by END,
                            gm_approved_at = CASE WHEN @ClearStamps = 1 THEN NULL ELSE gm_approved_at END,
                            rejected_by = CASE WHEN @ClearStamps = 1 THEN NULL ELSE rejected_by END,
                            rejected_at = CASE WHEN @ClearStamps = 1 THEN NULL ELSE rejected_at END,
                            rejection_reason = CASE WHEN @ClearStamps = 1 THEN NULL ELSE rejection_reason END,
                            gm_decision = CASE WHEN @ClearStamps = 1 THEN NULL ELSE gm_decision END,
                            gm_decision_by = CASE WHEN @ClearStamps = 1 THEN NULL ELSE gm_decision_by END,
                            gm_decision_at = CASE WHEN @ClearStamps = 1 THEN NULL ELSE gm_decision_at END,
                            gm_decision_notes = CASE WHEN @ClearStamps = 1 THEN NULL ELSE gm_decision_notes END
                        WHERE id = @Id",
                        new
                        {
                            Id = reportId,
                            SupervisorName = supervisorName,
                            EmployeeCount = employeeCount,
                            ApprovalStatus = approvalStatus,
                            BranchId = branchId,
                            BranchName = branchName,
                            ShiftId = shiftId,
                            ShiftName = shiftName,
                            ClearStamps = isNewReviewCycle ? 1 : 0
                        }, trans);

                    var oldLogIds = await conn.QueryAsync<int>("SELECT id FROM HygieneLogs WHERE report_id = @Id", new { Id = reportId }, trans);
                    if (oldLogIds.Any())
                    {
                        await conn.ExecuteAsync("DELETE FROM HygieneLogDetails WHERE hygiene_log_id IN @Ids", new { Ids = oldLogIds }, trans);
                        await conn.ExecuteAsync("DELETE FROM HygieneLogs WHERE report_id = @ReportId", new { ReportId = reportId }, trans);
                    }

                    if (isResubmission)
                    {
                        var actorCtx = await ApprovalSecurityHelper.ResolveActorAndSignatureAsync(conn, trans, userId, username, role);
                        await ApprovalSecurityHelper.InsertApprovalHistoryAsync(
                            conn,
                            trans,
                            "Hygiene",
                            reportId,
                            null,
                            approvalStatus == "Pending_QM_Decision" ? "رفع الإجراء التصحيحي" : "إعادة إرسال بعد التعديل",
                            "Resubmitted",
                            actorCtx,
                            role,
                            DateTime.UtcNow.ToString("o"),
                            "تم تعديل التقرير وإعادة إرساله للاعتماد",
                            existingStatus,
                            approvalStatus,
                            ApprovalSecurityHelper.ComputeSha256Hex($"{reportId}|{supervisorName}|{employeeCount}|{approvalStatus}"));
                    }
                }
                else
                {
                    if (approvalStatus == "Pending_QM_Decision") approvalStatus = "Pending_QS";
                    if (userId > 0)
                    {
                        var actorFullName = await conn.QuerySingleOrDefaultAsync<string?>(
                            "SELECT full_name FROM Users WHERE id = @Id",
                            new { Id = userId }, trans);
                        if (!string.IsNullOrWhiteSpace(actorFullName))
                            supervisorName = actorFullName.Trim();
                    }
                    reportId = await conn.QuerySingleAsync<int>(@"
                        INSERT INTO HygieneReports (
                            created_at, supervisor_name, employee_count, approval_status, branch_id, branch_name, shift_id, shift_name
                        ) VALUES (
                            @CreatedAt, @SupervisorName, @EmployeeCount, @ApprovalStatus, @BranchId, @BranchName, @ShiftId, @ShiftName
                        );
                        SELECT CAST(SCOPE_IDENTITY() AS INT);",
                        new { CreatedAt = createdAt, SupervisorName = supervisorName, EmployeeCount = employeeCount, ApprovalStatus = approvalStatus, BranchId = branchId, BranchName = branchName, ShiftId = shiftId, ShiftName = shiftName }, trans);
                }

                if (body.TryGetProperty("details", out var detailsProp) && detailsProp.ValueKind == JsonValueKind.Array)
                {
                    var groupedByEmp = new Dictionary<int, List<JsonElement>>();
                    foreach (var d in detailsProp.EnumerateArray())
                    {
                        int empId = d.GetInt("employeeId", "employee_id", 0);
                        if (!groupedByEmp.ContainsKey(empId))
                            groupedByEmp[empId] = new List<JsonElement>();
                        groupedByEmp[empId].Add(d);
                    }

                    foreach (var kvp in groupedByEmp)
                    {
                        int empId = kvp.Key;
                        int logId = await conn.QuerySingleAsync<int>(@"
                            INSERT INTO HygieneLogs (report_id, branch_id, shift_id, shift_name, checklist_id, employee_id, created_at, approval_status)
                            VALUES (@ReportId, @BranchId, @ShiftId, @ShiftName, 1, @EmployeeId, @CreatedAt, @ApprovalStatus);
                            SELECT CAST(SCOPE_IDENTITY() AS INT);",
                            new { ReportId = reportId, BranchId = branchId, ShiftId = shiftId, ShiftName = shiftName, EmployeeId = empId, CreatedAt = createdAt, ApprovalStatus = approvalStatus }, trans);

                        foreach (var item in kvp.Value)
                        {
                            int critId = item.GetInt("checklistItemId", "checklist_item_id", 0);
                            bool isCompliant = item.GetBool("isCompliant", "is_compliant", true);
                            string? notes = item.GetStringOrNull("notes");

                            await conn.ExecuteAsync(@"
                                INSERT INTO HygieneLogDetails (hygiene_log_id, checklist_item_id, is_compliant, notes)
                                VALUES (@LogId, @ChecklistItemId, @IsCompliant, @Notes)",
                                new { LogId = logId, ChecklistItemId = critId, IsCompliant = isCompliant ? 1 : 0, Notes = notes }, trans);
                        }
                    }
                }

                trans.Commit();

                try
                {
                    string auditAction = isResubmission ? "ResubmitReport" : (existsInDb ? "UpdateReport" : "CreateReport");
                    await _audit.LogActionAsync(
                        "HygieneReport",
                        reportId,
                        auditAction,
                        userId > 0 ? userId : null,
                        string.IsNullOrWhiteSpace(username) ? null : username,
                        existsInDb ? JsonSerializer.Serialize(new { approval_status = existingStatus }) : null,
                        JsonSerializer.Serialize(new { supervisor_name = supervisorName, employee_count = employeeCount, approval_status = approvalStatus }));
                }
                catch { }

                return Result<int>.Ok(reportId, "تم حفظ تقرير النظافة بنجاح.");
            }
            catch (Exception ex)
            {
                trans.Rollback();
                return Result<int>.Fail($"حدث خطأ أثناء حفظ التقرير: {ex.Message}");
            }
        }

        public async Task<Result<bool>> UpdateReportStatusAsync(
            int id,
            UpdateStatusRequest dto,
            int? effectiveBranchId = null,
            int userId = 0,
            string username = "",
            string role = "")
        {
            using var conn = _db.CreateConnection();
            conn.Open();
            using var trans = conn.BeginTransaction();

            try
            {
                var existing = await conn.QuerySingleOrDefaultAsync<dynamic>(
                    "SELECT * FROM HygieneReports WHERE id = @Id", new { Id = id }, trans);

                if (existing == null)
                    return Result<bool>.Fail("لم يتم العثور على تقرير النظافة.");

                if (effectiveBranchId.HasValue)
                {
                    int repBranch = ApprovalSecurityHelper.ResolveRecordBranchId((object?)existing.branch_id);
                    if (repBranch != effectiveBranchId.Value)
                        return Result<bool>.Fail("غير مصرح لك باعتماد أو رفض تقارير تابعة لمصنع آخر.");
                }

                string previousStatus = !string.IsNullOrWhiteSpace((string?)existing.approval_status)
                    ? ((string)existing.approval_status).Trim()
                    : "Draft";

                if (!string.IsNullOrWhiteSpace(dto.ExpectedCurrentStatus) &&
                    !string.Equals(dto.ExpectedCurrentStatus.Trim(), previousStatus, StringComparison.OrdinalIgnoreCase))
                {
                    return Result<bool>.Fail($"تغيرت حالة التقرير من ({dto.ExpectedCurrentStatus.Trim()}) إلى ({previousStatus}) من قبل مستخدم آخر، يرجى تحديث الصفحة.");
                }

                string finalStatus = ApprovalSecurityHelper.NormalizeTargetStatus(dto.Status, dto.GmDecision, previousStatus);
                if (string.IsNullOrWhiteSpace(finalStatus))
                    return Result<bool>.Fail("يرجى تحديد حالة الاعتماد المطلوبة.");

                if (ApprovalSecurityHelper.IsTerminalStatus(previousStatus))
                    return Result<bool>.Fail($"لا يمكن تنفيذ أي إجراء لأن التقرير في حالة نهائية مغلقة ({previousStatus}).");

                if (!ApprovalSecurityHelper.IsValidTransition(previousStatus, finalStatus, isSingleLevel: true))
                    return Result<bool>.Fail($"انتقال الحالة من ({previousStatus}) إلى ({finalStatus}) غير مسموح به.");

                bool isRejection = ApprovalSecurityHelper.IsRejectionTransition(previousStatus, finalStatus, dto.GmDecision);
                string action = finalStatus == "Returned" ? "Returned" : (isRejection ? "Rejected" : "Approved");

                bool isSpecialistCorrective = !isRejection &&
                    (previousStatus is "Rejected" or "Corrective_In_Progress") &&
                    (finalStatus is "Corrective_In_Progress" or "Pending_QM_Decision" or "Pending_GM_Decision");

                if (!string.IsNullOrWhiteSpace(role) || userId > 0)
                {
                    var caps = await ApprovalSecurityHelper.GetRoleCapabilitiesAsync(conn, trans, role);
                    if (!ApprovalSecurityHelper.CanActOnStage(caps, previousStatus, action, isSpecialistCorrective))
                        return Result<bool>.Fail($"دور المستخدم ({role}) لا يملك صلاحية تنفيذ هذا الإجراء في المرحلة الحالية ({previousStatus}).");
                }

                if (action == "Rejected" &&
                    string.IsNullOrWhiteSpace(dto.RejectionReason) &&
                    string.IsNullOrWhiteSpace(dto.GmDecisionNotes) &&
                    string.IsNullOrWhiteSpace(dto.RejectionNotes))
                {
                    return Result<bool>.Fail("يرجى كتابة سبب الرفض أو الملاحظات قبل المتابعة.");
                }

                var actorCtx = await ApprovalSecurityHelper.ResolveActorAndSignatureAsync(conn, trans, userId, username, role);
                string? approvedBy = userId > 0 ? actorCtx.ActorStamp : dto.ApprovedBy;
                string? gmDecisionBy = userId > 0 && (!string.IsNullOrEmpty(dto.GmDecision) || finalStatus is "Closed" or "Rejected_By_GM" or "Rejected_Final")
                    ? actorCtx.ActorStamp
                    : dto.GmDecisionBy;
                string? rejectionReason = dto.RejectionReason;

                int dbRejectionCount = (int?)existing.rejection_count ?? 0;
                int? rejectionCount = isRejection
                    ? ApprovalSecurityHelper.ComputeNextRejectionCount(dbRejectionCount, previousStatus, finalStatus)
                    : dto.RejectionCount;

                string nowIso = DateTime.UtcNow.ToString("o");
                var detailsSnapshot = await conn.QueryAsync<dynamic>(
                    @"SELECT d.hygiene_log_id, d.checklist_item_id, d.is_compliant
                      FROM HygieneLogDetails d
                      INNER JOIN HygieneLogs l ON d.hygiene_log_id = l.id
                      WHERE l.report_id = @Id ORDER BY d.id",
                    new { Id = id }, trans);
                string docHash = ApprovalSecurityHelper.ComputeSha256Hex(
                    JsonSerializer.Serialize(new { report_id = id, supervisor = (string?)existing.supervisor_name, detailsSnapshot }));

                string stepName = action switch
                {
                    "Rejected" => "رفض",
                    "Returned" => "إرجاع",
                    _ when isSpecialistCorrective => "رفع الإجراء التصحيحي",
                    _ when previousStatus == "Pending_QS" => "اعتماد مشرف الجودة",
                    _ when previousStatus is "Pending_QM" or "Pending_QM_Decision" => "اعتماد مدير الجودة",
                    _ => "اعتماد"
                };
                string? comments = rejectionReason ?? dto.GmDecisionNotes ?? dto.RejectionNotes ?? dto.CorrectiveAction;

                await ApprovalSecurityHelper.InsertApprovalHistoryAsync(
                    conn,
                    trans,
                    "Hygiene",
                    id,
                    null,
                    stepName,
                    action,
                    actorCtx,
                    role,
                    nowIso,
                    comments,
                    previousStatus,
                    finalStatus,
                    docHash);

                string sql = "UPDATE HygieneReports SET approval_status = @Status";

                if (finalStatus == "Pending_GM" || finalStatus == "Pending_Micro_QM" || finalStatus == "Pending_Micro_GM")
                {
                    sql += ", qm_approved_by = @ApprovedBy, qm_approved_at = @Now";
                }
                else if (finalStatus == "Approved")
                {
                    if (previousStatus is "Pending_QM" or "Pending_QM_Decision")
                    {
                        sql += ", qm_approved_by = @ApprovedBy, qm_approved_at = @Now";
                    }
                    else
                    {
                        sql += ", gm_approved_by = @ApprovedBy, gm_approved_at = @Now";
                    }
                }
                else if (finalStatus == "Closed")
                {
                    if (previousStatus == "Pending_QM_Decision")
                    {
                        sql += ", qm_approved_by = COALESCE(@ApprovedBy, qm_approved_by), qm_approved_at = @Now, gm_decision = COALESCE(@GmDecision, 'Approved'), gm_decision_by = COALESCE(@GmDecisionBy, @ApprovedBy), gm_decision_at = @Now";
                    }
                    else
                    {
                        sql += ", gm_approved_by = COALESCE(@ApprovedBy, gm_approved_by), gm_approved_at = @Now, gm_decision = COALESCE(@GmDecision, 'Approved'), gm_decision_by = COALESCE(@GmDecisionBy, @ApprovedBy), gm_decision_at = @Now";
                    }
                    if (!string.IsNullOrEmpty(dto.GmDecisionNotes) || !string.IsNullOrEmpty(rejectionReason))
                    {
                        sql += ", gm_decision_notes = COALESCE(@GmDecisionNotes, @RejectionReason)";
                    }
                }
                else if (finalStatus == "Rejected_By_GM")
                {
                    sql += ", gm_decision = COALESCE(@GmDecision, 'Rejected'), gm_decision_by = COALESCE(@GmDecisionBy, @ApprovedBy), gm_decision_at = @Now, gm_decision_notes = COALESCE(@GmDecisionNotes, @RejectionReason)";
                }
                else if (finalStatus == "Rejected_Final")
                {
                    sql += ", gm_decision = COALESCE(@GmDecision, 'Rejected'), gm_decision_by = COALESCE(@GmDecisionBy, @ApprovedBy), gm_decision_at = @Now, gm_decision_notes = COALESCE(@GmDecisionNotes, @RejectionReason)";
                    if (!string.IsNullOrEmpty(rejectionReason)) sql += ", rejection_reason = COALESCE(rejection_reason, @RejectionReason)";
                    if (!string.IsNullOrEmpty(approvedBy)) sql += ", rejected_by = COALESCE(rejected_by, @ApprovedBy), rejected_at = COALESCE(rejected_at, @Now)";
                }
                else if (finalStatus == "Pending_GM_Decision")
                {
                    if (!string.IsNullOrEmpty(approvedBy))
                        sql += ", qm_approved_by = COALESCE(@ApprovedBy, qm_approved_by), qm_approved_at = @Now";
                }
                else if (finalStatus == "Pending_QM_Decision")
                {
                    // رفع الإجراء التصحيحي لمراجعة مدير الجودة
                }
                else if (finalStatus == "Rejected" || finalStatus == "Corrective_In_Progress" || finalStatus == "Returned")
                {
                    if (!string.IsNullOrEmpty(rejectionReason)) sql += ", rejection_reason = @RejectionReason";
                    bool isInitialRejection = isRejection && previousStatus != "Pending_QM_Decision" && previousStatus != "Pending_GM_Decision";
                    if (!string.IsNullOrEmpty(approvedBy) && (isInitialRejection || finalStatus == "Returned"))
                    {
                        sql += ", rejected_by = @ApprovedBy, rejected_at = @Now";
                    }
                }

                if (!string.IsNullOrEmpty(dto.RejectionCategory)) sql += ", rejection_category = @RejectionCategory";
                if (!string.IsNullOrEmpty(dto.SeverityLevel)) sql += ", severity_level = @SeverityLevel";
                if (!string.IsNullOrEmpty(dto.RejectionNotes)) sql += ", rejection_notes = @RejectionNotes";
                if (!string.IsNullOrEmpty(dto.AffectedProducts)) sql += ", affected_products = @AffectedProducts";
                if (!string.IsNullOrEmpty(dto.ImmediateAction)) sql += ", immediate_action = @ImmediateAction";
                if (!string.IsNullOrEmpty(dto.CorrectiveAction)) sql += ", corrective_action = @CorrectiveAction";
                if (!string.IsNullOrEmpty(dto.CorrectiveOwner)) sql += ", corrective_owner = @CorrectiveOwner";
                if (!string.IsNullOrEmpty(dto.CorrectiveDueDate)) sql += ", corrective_due_date = @CorrectiveDueDate";

                if (!string.IsNullOrEmpty(dto.GmDecision) && finalStatus != "Closed" && finalStatus != "Rejected_By_GM" && finalStatus != "Rejected_Final")
                {
                    sql += ", gm_decision = @GmDecision, gm_decision_by = @GmDecisionBy, gm_decision_at = @Now, gm_decision_notes = @GmDecisionNotes";
                }

                if (rejectionCount.HasValue) sql += ", rejection_count = @RejectionCount";

                sql += @" WHERE id = @Id
                          AND COALESCE(NULLIF(LTRIM(RTRIM(approval_status)), ''), 'Draft') = @PreviousStatus";

                int rowsAffected = await conn.ExecuteAsync(sql, new
                {
                    Status = finalStatus,
                    PreviousStatus = previousStatus,
                    ApprovedBy = approvedBy,
                    RejectionReason = rejectionReason,
                    RejectionCount = rejectionCount,
                    dto.RejectionCategory,
                    dto.SeverityLevel,
                    dto.RejectionNotes,
                    dto.AffectedProducts,
                    dto.ImmediateAction,
                    dto.CorrectiveAction,
                    dto.CorrectiveOwner,
                    dto.CorrectiveDueDate,
                    dto.GmDecision,
                    GmDecisionBy = gmDecisionBy,
                    dto.GmDecisionNotes,
                    Now = nowIso,
                    Id = id
                }, trans);

                if (rowsAffected == 0)
                {
                    trans.Rollback();
                    return Result<bool>.Fail("تغيرت حالة التقرير من قبل مستخدم آخر، يرجى تحديث الصفحة والمحاولة مرة أخرى.");
                }

                await conn.ExecuteAsync(
                    "UPDATE HygieneLogs SET approval_status = @Status WHERE report_id = @Id",
                    new { Status = finalStatus, Id = id }, trans);

                trans.Commit();

                try
                {
                    await _audit.LogActionAsync(
                        "HygieneApproval",
                        id,
                        action,
                        userId > 0 ? userId : null,
                        actorCtx.ActorName,
                        JsonSerializer.Serialize(new { approval_status = previousStatus }),
                        JsonSerializer.Serialize(new { approval_status = finalStatus, comments }));
                }
                catch { }

                return Result<bool>.Ok(true, "تم تحديث حالة تقرير النظافة وسجل الاعتماد والإجراء التصحيحي بنجاح.");
            }
            catch (Exception ex)
            {
                trans.Rollback();
                return Result<bool>.Fail($"حدث خطأ أثناء تحديث الحالة: {ex.Message}");
            }
        }

        public async Task<Result<bool>> DeleteReportAsync(
            int id,
            int? effectiveBranchId = null,
            int userId = 0,
            string username = "",
            string role = "")
        {
            using var conn = _db.CreateConnection();
            conn.Open();
            using var trans = conn.BeginTransaction();

            try
            {
                var existing = await conn.QuerySingleOrDefaultAsync<dynamic>(
                    "SELECT id, branch_id, approval_status FROM HygieneReports WHERE id = @Id", new { Id = id }, trans);

                if (existing == null)
                    return Result<bool>.Fail("لم يتم العثور على التقرير.");

                if (effectiveBranchId.HasValue)
                {
                    int repBranch = ApprovalSecurityHelper.ResolveRecordBranchId((object?)existing.branch_id);
                    if (repBranch != effectiveBranchId.Value)
                        return Result<bool>.Fail("غير مصرح لك بحذف تقرير تابع لمصنع آخر.");
                }

                string existingStatus = !string.IsNullOrWhiteSpace((string?)existing.approval_status)
                    ? ((string)existing.approval_status).Trim()
                    : "Draft";

                if (!string.IsNullOrWhiteSpace(role) || userId > 0)
                {
                    var caps = await ApprovalSecurityHelper.GetRoleCapabilitiesAsync(conn, trans, role);
                    if (!caps.IsAdmin && !caps.IsGeneralManager && !caps.IsQualityManager)
                        return Result<bool>.Fail("غير مصرح لك بحذف تقارير النظافة.");

                    if (ApprovalSecurityHelper.IsTerminalStatus(existingStatus) && !caps.IsAdmin && !caps.IsGeneralManager)
                        return Result<bool>.Fail("غير مصرح لك بحذف تقرير معتمد أو مغلق نهائياً.");
                }

                await conn.ExecuteAsync(
                    "DELETE FROM report_approvals WHERE entity_type = 'Hygiene' AND record_id = @Id",
                    new { Id = id }, trans);

                await conn.ExecuteAsync(@"
                    DELETE FROM HygieneLogDetails
                    WHERE hygiene_log_id IN (SELECT id FROM HygieneLogs WHERE report_id = @Id)", new { Id = id }, trans);

                await conn.ExecuteAsync("DELETE FROM HygieneLogs WHERE report_id = @Id", new { Id = id }, trans);
                await conn.ExecuteAsync("DELETE FROM HygieneReports WHERE id = @Id", new { Id = id }, trans);

                trans.Commit();

                try
                {
                    await _audit.LogActionAsync(
                        "HygieneReport",
                        id,
                        "Delete",
                        userId > 0 ? userId : null,
                        string.IsNullOrWhiteSpace(username) ? null : username,
                        JsonSerializer.Serialize(new { approval_status = existingStatus }),
                        null);
                }
                catch { }

                return Result<bool>.Ok(true, "تم حذف التقرير بنجاح.");
            }
            catch (Exception ex)
            {
                trans.Rollback();
                return Result<bool>.Fail($"حدث خطأ أثناء الحذف: {ex.Message}");
            }
        }

        public async Task<IEnumerable<dynamic>> GetChecklistsAsync()
        {
            using var conn = _db.CreateConnection();
            var checklists = await conn.QueryAsync<dynamic>("SELECT * FROM Checklists ORDER BY id");
            var items = await conn.QueryAsync<dynamic>("SELECT * FROM ChecklistItems ORDER BY id");

            var result = checklists.Select(c => new
            {
                Id = c.id,
                Title = c.title,
                Type = c.type,
                Items = items.Where(i => (int)i.checklist_id == (int)c.id).ToList()
            });

            return result;
        }

        public async Task<IEnumerable<dynamic>> GetHygieneLogsAsync(int? reportId, int? branchId)
        {
            using var conn = _db.CreateConnection();
            string sql = "SELECT * FROM HygieneLogs WHERE 1=1";
            if (reportId.HasValue) sql += " AND report_id = @ReportId";
            if (branchId.HasValue) sql += " AND branch_id = @BranchId";
            sql += " ORDER BY id DESC";
            return await conn.QueryAsync<dynamic>(sql, new { ReportId = reportId, BranchId = branchId });
        }
    }
}
