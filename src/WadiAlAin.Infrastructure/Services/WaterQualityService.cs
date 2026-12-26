using Dapper;
using WadiAlAin.Application.Common.Interfaces;
using WadiAlAin.Application.Common.Models;
using WadiAlAin.Application.Interfaces;
using WadiAlAin.Domain.Entities;
using WadiAlAin.Application.Common.Helpers;
using System.Text.Json;

namespace WadiAlAin.Infrastructure.Services
{
    public class WaterQualityService : IWaterQualityService
    {
        private readonly IDbConnectionFactory _db;
        private readonly IAuditService _audit;

        public WaterQualityService(IDbConnectionFactory db, IAuditService audit)
        {
            _db = db;
            _audit = audit;
        }

        public async Task<IEnumerable<WaterQualityReport>> GetLogsAsync(int? branchId, string? category, string? fromDate, string? toDate)
        {
            using var conn = _db.CreateConnection();
            string sql = @"
                SELECT 
                    id, branch_id AS BranchId, branch_name AS BranchName, shift_id AS ShiftId, shift_name AS ShiftName,
                    created_by AS CreatedBy, report_category AS ReportCategory, water_type AS WaterType, batch_number AS BatchNumber,
                    is_compliant AS IsCompliant, general_notes AS GeneralNotes, created_at AS CreatedAt, approval_status AS ApprovalStatus,
                    approved_by AS ApprovedBy, approved_at AS ApprovedAt, rejection_reason AS RejectionReason,
                    water_source AS WaterSource, well_number AS WellNumber, sample_taker AS SampleTaker,
                    manager_notified AS ManagerNotified, source_suspended AS SourceSuspended, ncr_number AS NcrNumber,
                    qm_approved_by AS QmApprovedBy, qm_approved_at AS QmApprovedAt, gm_approved_by AS GmApprovedBy, gm_approved_at AS GmApprovedAt,
                    rejected_by AS RejectedBy, rejected_at AS RejectedAt, rejection_count AS RejectionCount,
                    product_name AS ProductName, bottle_size AS BottleSize, production_date AS ProductionDate,
                    sampling_time AS SamplingTime, sampling_location AS SamplingLocation, produced_quantity AS ProducedQuantity,
                    is_isolated AS IsIsolated, is_hold_issued AS IsHoldIssued, is_reject_issued AS IsRejectIssued,
                    micro_results_pending AS MicroResultsPending, micro_entered_by AS MicroEnteredBy, micro_entered_at AS MicroEnteredAt,
                    stage1_qm_approved_by AS Stage1QmApprovedBy, stage1_qm_approved_at AS Stage1QmApprovedAt,
                    stage1_gm_approved_by AS Stage1GmApprovedBy, stage1_gm_approved_at AS Stage1GmApprovedAt,
                    micro_qm_approved_by AS MicroQmApprovedBy, micro_qm_approved_at AS MicroQmApprovedAt,
                    micro_gm_approved_by AS MicroGmApprovedBy, micro_gm_approved_at AS MicroGmApprovedAt,
                    rejection_category AS RejectionCategory, severity_level AS SeverityLevel, rejection_notes AS RejectionNotes,
                    affected_products AS AffectedProducts, immediate_action AS ImmediateAction, corrective_action AS CorrectiveAction,
                    corrective_owner AS CorrectiveOwner, corrective_due_date AS CorrectiveDueDate,
                    gm_decision AS GmDecision, gm_decision_by AS GmDecisionBy, gm_decision_at AS GmDecisionAt, gm_decision_notes AS GmDecisionNotes,
                    micro_rejection_reason AS MicroRejectionReason, micro_rejected_by AS MicroRejectedBy, micro_rejected_at AS MicroRejectedAt, micro_rejection_action AS MicroRejectionAction
                FROM WaterQualityLogs
                WHERE 1=1";

            if (branchId.HasValue && branchId.Value > 0)
            {
                if (branchId.Value == 1)
                    sql += " AND (branch_id = 1 OR branch_id IS NULL OR branch_id = 0)";
                else
                    sql += " AND branch_id = @BranchId";
            }
            if (!string.IsNullOrWhiteSpace(category)) sql += " AND report_category = @Category";
            if (!string.IsNullOrWhiteSpace(fromDate)) sql += " AND created_at >= @FromDate";
            if (!string.IsNullOrWhiteSpace(toDate)) sql += " AND created_at <= @ToDate";

            sql += " ORDER BY id DESC";

            return await conn.QueryAsync<WaterQualityReport>(sql, new { BranchId = branchId, Category = category, FromDate = fromDate, ToDate = toDate });
        }

        public async Task<Result<dynamic>> GetLogByIdAsync(int id, int? effectiveBranchId = null)
        {
            using var conn = _db.CreateConnection();
            var log = await conn.QuerySingleOrDefaultAsync<dynamic>(
                "SELECT * FROM WaterQualityLogs WHERE id = @Id", new { Id = id });

            if (log == null)
                return Result<dynamic>.Fail("لم يتم العثور على التقرير.");

            if (effectiveBranchId.HasValue)
            {
                int recBranch = ApprovalSecurityHelper.ResolveRecordBranchId((object?)log.branch_id);
                if (recBranch != effectiveBranchId.Value)
                    return Result<dynamic>.Fail("غير مصرح لك بالاطلاع على تقارير تابعة لمصنع آخر.");
            }

            var results = await conn.QueryAsync<dynamic>(@"
                SELECT r.*, p.name_ar, p.unit, p.input_type, p.category 
                FROM WaterQualityResults r
                LEFT JOIN TestParameters p ON r.parameter_id = p.id
                WHERE r.log_id = @LogId", new { LogId = id });

            var approvals = await conn.QueryAsync<dynamic>(
                "SELECT * FROM report_approvals WHERE entity_type = 'WaterQuality' AND record_id = @LogId ORDER BY id",
                new { LogId = id });

            return Result<dynamic>.Ok(new { Log = log, Results = results, Approvals = approvals });
        }

        public async Task<Result<int>> SaveLogAsync(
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
                JsonElement logElem = body;
                if (body.ValueKind == JsonValueKind.Object && body.TryGetProperty("log", out var nestedLog))
                {
                    logElem = nestedLog;
                }

                int logId = logElem.GetInt("id", null, 0);
                bool requestedByExplicitId = logId > 0;
                int branchId = logElem.GetInt("branchId", "branch_id", 1);
                if (effectiveBranchId.HasValue)
                    branchId = effectiveBranchId.Value;

                string branchName = logElem.GetString("branchName", "branch_name", null, "مصنع أرتل");
                int? shiftId = logElem.GetIntOrNull("shiftId", "shift_id");
                string? shiftName = logElem.GetStringOrNull("shiftName", "shift_name");
                int? createdByUserId = userId > 0 ? userId : null;
                string reportCategory = logElem.GetString("reportCategory", "report_category", null, "Microbiological");
                string waterType = logElem.GetString("waterType", "water_type", null, "Treated");
                string batchNumber = logElem.GetString("batchNumber", "batch_number", null, "");
                bool isCompliant = logElem.GetBool("isCompliant", "is_compliant", true);
                string generalNotes = logElem.GetString("generalNotes", "general_notes", null, "");
                string createdAt = logElem.GetString("createdAt", "created_at", null, DateTime.UtcNow.ToString("o"));
                string requestedStatus = logElem.GetString("approvalStatus", "approval_status", null, "Pending_QS");
                string approvalStatus = requestedStatus is "Draft" or "مسودة" or "Pending_QS" or "Pending_QM" or "Pending_QM_Decision"
                    ? requestedStatus
                    : "Pending_QS";
                string? rejectionReason = logElem.GetStringOrNull("rejectionReason", "rejection_reason");
                string waterSource = logElem.GetString("waterSource", "water_source", null, "");
                string wellNumber = logElem.GetString("wellNumber", "well_number", null, "");
                string sampleTaker = logElem.GetString("sampleTaker", "sample_taker", null, "");
                bool managerNotified = logElem.GetBool("managerNotified", "manager_notified", false);
                bool sourceSuspended = logElem.GetBool("sourceSuspended", "source_suspended", false);
                string ncrNumber = logElem.GetString("ncrNumber", "ncr_number", null, "");
                string productName = logElem.GetString("productName", "product_name", null, "");
                string bottleSize = logElem.GetString("bottleSize", "bottle_size", null, "");
                string productionDate = logElem.GetString("productionDate", "production_date", null, "");
                string samplingTime = logElem.GetString("samplingTime", "sampling_time", null, "");
                string samplingLocation = logElem.GetString("samplingLocation", "sampling_location", null, "");
                string producedQuantity = logElem.GetString("producedQuantity", "produced_quantity", null, "");
                bool isIsolated = logElem.GetBool("isIsolated", "is_isolated", false);
                bool isHoldIssued = logElem.GetBool("isHoldIssued", "is_hold_issued", false);
                bool isRejectIssued = logElem.GetBool("isRejectIssued", "is_reject_issued", false);
                bool microResultsPending = logElem.GetBool("microResultsPending", "micro_results_pending", false);
                string rejectionCategory = logElem.GetString("rejectionCategory", "rejection_category", null, "");
                string severityLevel = logElem.GetString("severityLevel", "severity_level", null, "");
                string rejectionNotes = logElem.GetString("rejectionNotes", "rejection_notes", null, "");
                string affectedProducts = logElem.GetString("affectedProducts", "affected_products", null, "");
                string immediateAction = logElem.GetString("immediateAction", "immediate_action", null, "");
                string correctiveAction = logElem.GetString("correctiveAction", "corrective_action", null, "");
                string correctiveOwner = logElem.GetString("correctiveOwner", "corrective_owner", null, "");
                string? correctiveDueDate = logElem.GetStringOrNull("correctiveDueDate", "corrective_due_date");
                if (string.IsNullOrWhiteSpace(correctiveDueDate)) correctiveDueDate = null;
                string? gmDecision = logElem.GetStringOrNull("gmDecision", "gm_decision");
                if (string.IsNullOrWhiteSpace(gmDecision)) gmDecision = null;
                string? gmDecisionBy = logElem.GetStringOrNull("gmDecisionBy", "gm_decision_by");
                if (string.IsNullOrWhiteSpace(gmDecisionBy)) gmDecisionBy = null;
                string? gmDecisionAt = logElem.GetStringOrNull("gmDecisionAt", "gm_decision_at");
                if (string.IsNullOrWhiteSpace(gmDecisionAt)) gmDecisionAt = null;
                string? gmDecisionNotes = logElem.GetStringOrNull("gmDecisionNotes", "gm_decision_notes");
                if (string.IsNullOrWhiteSpace(gmDecisionNotes)) gmDecisionNotes = null;

                var secCtx = await ApprovalSecurityHelper.GetUserSecurityContextAsync(conn, trans, userId, role, effectiveBranchId);
                if (!secCtx.IsActive)
                    return Result<int>.Fail("غير مصرح: الحساب غير نشط أو غير موجود.");

                var caps = secCtx.Capabilities;
                var enforcedBranchId = secCtx.GetEffectiveBranchId(effectiveBranchId);
                if (enforcedBranchId.HasValue)
                    branchId = enforcedBranchId.Value;

                // حماية من التكرار اللحظي (Idempotency)
                if (logId == 0 && !string.IsNullOrWhiteSpace(batchNumber))
                {
                    var existingId = await conn.QuerySingleOrDefaultAsync<int?>(@"
                        SELECT TOP 1 id FROM WaterQualityLogs 
                        WHERE batch_number = @batchNumber 
                          AND branch_id = @branchId 
                          AND report_category = @reportCategory 
                          AND TRY_CONVERT(datetime2, created_at) >= DATEADD(minute, -3, SYSUTCDATETIME())
                        ORDER BY id DESC", new { batchNumber, branchId, reportCategory }, trans);

                    if (existingId.HasValue && existingId.Value > 0)
                    {
                        logId = existingId.Value;
                    }
                }

                var existingRow = logId > 0
                    ? await conn.QuerySingleOrDefaultAsync<dynamic>(
                        "SELECT id, branch_id, approval_status FROM WaterQualityLogs WHERE id = @logId",
                        new { logId }, trans)
                    : null;

                bool existsInDb = existingRow != null;
                bool canSave = secCtx.HasAnyPermission("create_water_reports", "fill_rpt_raw_water", "fill_rpt_final_product") ||
                               (existsInDb && (secCtx.HasPermission("edit_reports") || caps.CanCorrectiveSubmit));
                if (!canSave)
                    return Result<int>.Fail("غير مصرح: لا تملك صلاحية إنشاء أو تعديل تقارير فحص المياه.");

                string existingStatus = "Draft";
                bool isResubmission = false;
                bool isNewReviewCycle = false;

                if (existsInDb)
                {
                    if (enforcedBranchId.HasValue)
                    {
                        int recBranch = ApprovalSecurityHelper.ResolveRecordBranchId((object?)existingRow!.branch_id);
                        if (recBranch != enforcedBranchId.Value)
                            return Result<int>.Fail("غير مصرح لك بتعديل تقرير تابع لمصنع آخر.");
                    }

                    existingStatus = !string.IsNullOrWhiteSpace((string?)existingRow!.approval_status)
                        ? ((string)existingRow.approval_status).Trim()
                        : "Draft";

                    bool isEditable = existingStatus is "Draft" or "مسودة"
                        or "Rejected" or "Returned" or "Corrective_In_Progress"
                        or "Micro_Rejected" or "Micro_Resample_Pending" or "Micro_Corrective_In_Progress";

                    if (!isEditable && !caps.IsAdmin)
                    {
                        if (!requestedByExplicitId)
                        {
                            trans.Commit();
                            return Result<int>.Ok(logId, "تم حفظ التقرير مسبقاً.");
                        }
                        return Result<int>.Fail($"لا يمكن تعديل بيانات التقرير في حالته الحالية ({existingStatus}).");
                    }

                    // عند التحديث من شاشة الإدخال لا نسمح بالكتابة فوق قرارات الإدارة/الاعتمادات؛ تُمسح فقط عند دورة مراجعة جديدة
                    isNewReviewCycle = (existingStatus is "Rejected" or "Returned" or "Corrective_In_Progress") &&
                                       (approvalStatus is "Pending_QS" or "Pending_QM");
                    isResubmission = isNewReviewCycle ||
                                     ((existingStatus is "Rejected" or "Returned" or "Corrective_In_Progress") &&
                                      approvalStatus == "Pending_QM_Decision");

                    await conn.ExecuteAsync(@"
                        UPDATE WaterQualityLogs SET
                            branch_id = @branchId, branch_name = @branchName, shift_id = @shiftId, shift_name = @shiftName,
                            report_category = @reportCategory, water_type = @waterType, batch_number = @batchNumber,
                            is_compliant = @isCompliant, general_notes = @generalNotes, approval_status = @approvalStatus,
                            water_source = @waterSource, well_number = @wellNumber, sample_taker = @sampleTaker,
                            manager_notified = @managerNotified, source_suspended = @sourceSuspended, ncr_number = @ncrNumber,
                            product_name = @productName, bottle_size = @bottleSize, production_date = @productionDate,
                            sampling_time = @samplingTime, sampling_location = @samplingLocation, produced_quantity = @producedQuantity,
                            is_isolated = @isIsolated, is_hold_issued = @isHoldIssued, is_reject_issued = @isRejectIssued,
                            micro_results_pending = @microResultsPending, rejection_category = @rejectionCategory,
                            severity_level = @severityLevel, rejection_notes = @rejectionNotes, affected_products = @affectedProducts,
                            immediate_action = @immediateAction, corrective_action = @correctiveAction,
                            corrective_owner = @correctiveOwner, corrective_due_date = @correctiveDueDate,
                            gm_decision = CASE WHEN @clearStamps = 1 THEN NULL ELSE gm_decision END,
                            gm_decision_by = CASE WHEN @clearStamps = 1 THEN NULL ELSE gm_decision_by END,
                            gm_decision_at = CASE WHEN @clearStamps = 1 THEN NULL ELSE gm_decision_at END,
                            gm_decision_notes = CASE WHEN @clearStamps = 1 THEN NULL ELSE gm_decision_notes END,
                            qm_approved_by = CASE WHEN @clearStamps = 1 THEN NULL ELSE qm_approved_by END,
                            qm_approved_at = CASE WHEN @clearStamps = 1 THEN NULL ELSE qm_approved_at END,
                            gm_approved_by = CASE WHEN @clearStamps = 1 THEN NULL ELSE gm_approved_by END,
                            gm_approved_at = CASE WHEN @clearStamps = 1 THEN NULL ELSE gm_approved_at END,
                            stage1_qm_approved_by = CASE WHEN @clearStamps = 1 THEN NULL ELSE stage1_qm_approved_by END,
                            stage1_qm_approved_at = CASE WHEN @clearStamps = 1 THEN NULL ELSE stage1_qm_approved_at END,
                            stage1_gm_approved_by = CASE WHEN @clearStamps = 1 THEN NULL ELSE stage1_gm_approved_by END,
                            stage1_gm_approved_at = CASE WHEN @clearStamps = 1 THEN NULL ELSE stage1_gm_approved_at END,
                            rejection_reason = CASE WHEN @clearStamps = 1 THEN NULL ELSE COALESCE(@rejectionReason, rejection_reason) END,
                            rejected_by = CASE WHEN @clearStamps = 1 THEN NULL ELSE rejected_by END,
                            rejected_at = CASE WHEN @clearStamps = 1 THEN NULL ELSE rejected_at END
                        WHERE id = @logId", new
                    {
                        logId,
                        branchId,
                        branchName,
                        shiftId,
                        shiftName,
                        reportCategory,
                        waterType,
                        batchNumber,
                        isCompliant,
                        generalNotes,
                        approvalStatus,
                        rejectionReason,
                        waterSource,
                        wellNumber,
                        sampleTaker,
                        managerNotified,
                        sourceSuspended,
                        ncrNumber,
                        productName,
                        bottleSize,
                        productionDate,
                        samplingTime,
                        samplingLocation,
                        producedQuantity,
                        isIsolated,
                        isHoldIssued,
                        isRejectIssued,
                        microResultsPending,
                        rejectionCategory,
                        severityLevel,
                        rejectionNotes,
                        affectedProducts,
                        immediateAction,
                        correctiveAction,
                        correctiveOwner,
                        correctiveDueDate,
                        gmDecision = isNewReviewCycle ? null : gmDecision,
                        gmDecisionBy = isNewReviewCycle ? null : gmDecisionBy,
                        gmDecisionAt = isNewReviewCycle ? null : gmDecisionAt,
                        gmDecisionNotes = isNewReviewCycle ? null : gmDecisionNotes,
                        clearStamps = isNewReviewCycle ? 1 : 0
                    }, trans);

                    await conn.ExecuteAsync("DELETE FROM WaterQualityResults WHERE log_id = @logId", new { logId }, trans);

                    if (isResubmission)
                    {
                        var actorCtx = await ApprovalSecurityHelper.ResolveActorAndSignatureAsync(conn, trans, userId, username, role);
                        await ApprovalSecurityHelper.InsertApprovalHistoryAsync(
                            conn,
                            trans,
                            "WaterQuality",
                            logId,
                            null,
                            approvalStatus == "Pending_QM_Decision" ? "رفع الإجراء التصحيحي" : "إعادة إرسال بعد التعديل",
                            "Resubmitted",
                            actorCtx,
                            role,
                            DateTime.UtcNow.ToString("o"),
                            "تم تعديل التقرير وإعادة إرساله للاعتماد",
                            existingStatus,
                            approvalStatus,
                            ApprovalSecurityHelper.ComputeSha256Hex($"{batchNumber}|{reportCategory}|{waterType}|{approvalStatus}"));
                    }
                }
                else
                {
                    // عند الإنشاء الجديد يُمنع إدخال حالة اعتماد متقدمة أو قرارات إدارة قادمة من العميل
                    if (approvalStatus == "Pending_QM_Decision") approvalStatus = "Pending_QS";
                    logId = await conn.QuerySingleAsync<int>(@"
                        INSERT INTO WaterQualityLogs (
                            branch_id, branch_name, shift_id, shift_name, created_by, report_category, water_type,
                            batch_number, is_compliant, general_notes, created_at, approval_status,
                            water_source, well_number, sample_taker, manager_notified, source_suspended, ncr_number,
                            product_name, bottle_size, production_date, sampling_time, sampling_location, produced_quantity,
                            is_isolated, is_hold_issued, is_reject_issued, micro_results_pending,
                            rejection_category, severity_level, rejection_notes, affected_products, immediate_action,
                            corrective_action, corrective_owner, corrective_due_date
                        ) VALUES (
                            @branchId, @branchName, @shiftId, @shiftName, @createdByUserId, @reportCategory, @waterType,
                            @batchNumber, @isCompliant, @generalNotes, @createdAt, @approvalStatus,
                            @waterSource, @wellNumber, @sampleTaker, @managerNotified, @sourceSuspended, @ncrNumber,
                            @productName, @bottleSize, @productionDate, @samplingTime, @samplingLocation, @producedQuantity,
                            @isIsolated, @isHoldIssued, @isRejectIssued, @microResultsPending,
                            @rejectionCategory, @severityLevel, @rejectionNotes, @affectedProducts, @immediateAction,
                            @correctiveAction, @correctiveOwner, @correctiveDueDate
                        );
                        SELECT CAST(SCOPE_IDENTITY() AS INT);", new
                    {
                        branchId,
                        branchName,
                        shiftId,
                        shiftName,
                        createdByUserId,
                        reportCategory,
                        waterType,
                        batchNumber,
                        isCompliant,
                        generalNotes,
                        createdAt,
                        approvalStatus,
                        waterSource,
                        wellNumber,
                        sampleTaker,
                        managerNotified,
                        sourceSuspended,
                        ncrNumber,
                        productName,
                        bottleSize,
                        productionDate,
                        samplingTime,
                        samplingLocation,
                        producedQuantity,
                        isIsolated,
                        isHoldIssued,
                        isRejectIssued,
                        microResultsPending,
                        rejectionCategory,
                        severityLevel,
                        rejectionNotes,
                        affectedProducts,
                        immediateAction,
                        correctiveAction,
                        correctiveOwner,
                        correctiveDueDate,
                        gmDecision,
                        gmDecisionBy,
                        gmDecisionAt,
                        gmDecisionNotes
                    }, trans);
                }

                JsonElement resultsElem = default;
                if (body.TryGetProperty("results", out var resArr) && resArr.ValueKind == JsonValueKind.Array)
                {
                    resultsElem = resArr;
                }
                else if (logElem.TryGetProperty("results", out var resArr2) && resArr2.ValueKind == JsonValueKind.Array)
                {
                    resultsElem = resArr2;
                }

                if (resultsElem.ValueKind == JsonValueKind.Array)
                {
                    foreach (var res in resultsElem.EnumerateArray())
                    {
                        int parameterId = res.GetInt("parameter_id", "parameterId", 0);
                        decimal? numRes = res.GetDecimalOrNull("numeric_result", "numericResult");
                        string? textRes = res.GetStringOrNull("text_result", "textResult");
                        bool? isComp = res.GetBoolOrNull("is_compliant", "isCompliant");
                        string? notes = res.GetStringOrNull("notes");

                        await conn.ExecuteAsync(@"
                            INSERT INTO WaterQualityResults (log_id, parameter_id, numeric_result, text_result, is_compliant, notes)
                            VALUES (@logId, @parameterId, @numRes, @textRes, @isComp, @notes)",
                            new { logId, parameterId, numRes, textRes, isComp, notes }, trans);
                    }
                }

                trans.Commit();

                try
                {
                    string auditAction = isResubmission ? "ResubmitLog" : (existsInDb ? "UpdateLog" : "CreateLog");
                    await _audit.LogActionAsync(
                        "WaterQualityLog",
                        logId,
                        auditAction,
                        userId > 0 ? userId : null,
                        string.IsNullOrWhiteSpace(username) ? null : username,
                        existsInDb ? JsonSerializer.Serialize(new { approval_status = existingStatus }) : null,
                        JsonSerializer.Serialize(new { report_category = reportCategory, batch_number = batchNumber, approval_status = approvalStatus }));
                }
                catch { }

                return Result<int>.Ok(logId, "تم حفظ تقرير فحص المياه بنجاح.");
            }
            catch (Exception ex)
            {
                trans.Rollback();
                return Result<int>.Fail($"حدث خطأ أثناء حفظ التقرير: {ex.Message}");
            }
        }

        public async Task<Result<bool>> UpdateLogStatusAsync(
            int id,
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
                var existing = await conn.QuerySingleOrDefaultAsync<dynamic>(
                    "SELECT * FROM WaterQualityLogs WHERE id = @Id", new { Id = id }, trans);

                if (existing == null)
                    return Result<bool>.Fail("لم يتم العثور على تقرير فحص المياه.");

                if (effectiveBranchId.HasValue)
                {
                    int recBranch = ApprovalSecurityHelper.ResolveRecordBranchId((object?)existing.branch_id);
                    if (recBranch != effectiveBranchId.Value)
                        return Result<bool>.Fail("غير مصرح لك باعتماد أو رفض تقارير تابعة لمصنع آخر.");
                }

                string previousStatus = !string.IsNullOrWhiteSpace((string?)existing.approval_status)
                    ? ((string)existing.approval_status).Trim()
                    : "Draft";

                string? expectedStatus = body.GetStringOrNull("expectedCurrentStatus", "expected_current_status");
                if (!string.IsNullOrWhiteSpace(expectedStatus) &&
                    !string.Equals(expectedStatus.Trim(), previousStatus, StringComparison.OrdinalIgnoreCase))
                {
                    return Result<bool>.Fail($"تغيرت حالة التقرير من ({expectedStatus.Trim()}) إلى ({previousStatus}) من قبل مستخدم آخر، يرجى تحديث الصفحة.");
                }

                string? rawStatus = body.TryGetProperty("status", out var stProp)
                    ? stProp.GetString()
                    : (body.TryGetProperty("approvalStatus", out var asProp) ? asProp.GetString() : null);
                string? approvedBy = body.TryGetProperty("approvedBy", out var abProp) ? abProp.GetString() : null;
                string? rejectionReason = body.TryGetProperty("rejectionReason", out var rrProp) ? rrProp.GetString() : null;
                string? rejectionCategory = body.TryGetProperty("rejectionCategory", out var rcProp) ? rcProp.GetString() : null;
                string? severityLevel = body.TryGetProperty("severityLevel", out var slProp) ? slProp.GetString() : null;
                string? rejectionNotes = body.TryGetProperty("rejectionNotes", out var rnProp) ? rnProp.GetString() : null;
                string? affectedProducts = body.TryGetProperty("affectedProducts", out var apProp) ? apProp.GetString() : null;
                string? immediateAction = body.TryGetProperty("immediateAction", out var iaProp) ? iaProp.GetString() : null;
                string? correctiveAction = body.TryGetProperty("correctiveAction", out var caProp) ? caProp.GetString() : null;
                string? correctiveOwner = body.TryGetProperty("correctiveOwner", out var coProp) ? coProp.GetString() : null;
                string? correctiveDueDate = body.TryGetProperty("correctiveDueDate", out var cdProp) ? cdProp.GetString() : null;
                string? gmDecision = body.TryGetProperty("gmDecision", out var gdProp) ? gdProp.GetString() : null;
                string? gmDecisionBy = body.TryGetProperty("gmDecisionBy", out var gdbProp) ? gdbProp.GetString() : null;
                string? gmDecisionNotes = body.TryGetProperty("gmDecisionNotes", out var gdnProp) ? gdnProp.GetString() : null;
                string? microRejectionReason = body.TryGetProperty("microRejectionReason", out var mrrProp) ? mrrProp.GetString() : rejectionReason;
                string? microRejectedBy = body.TryGetProperty("microRejectedBy", out var mrbProp) ? mrbProp.GetString() : approvedBy;
                string? microRejectionAction = body.TryGetProperty("microRejectionAction", out var mraProp) ? mraProp.GetString() : null;
                int? rejectionCount = body.TryGetProperty("rejectionCount", out var rCountProp) && rCountProp.TryGetInt32(out var rci)
                    ? rci
                    : (body.TryGetProperty("rejection_count", out var rCountProp2) && rCountProp2.TryGetInt32(out var rci2) ? rci2 : (int?)null);

                string finalStatus = ApprovalSecurityHelper.NormalizeTargetStatus(rawStatus, gmDecision, previousStatus);
                if (string.IsNullOrWhiteSpace(finalStatus))
                    return Result<bool>.Fail("يرجى تحديد حالة الاعتماد المطلوبة.");

                if (ApprovalSecurityHelper.IsTerminalStatus(previousStatus) &&
                    !(previousStatus == "Closed" && finalStatus is "Pending_Micro_QM" or "Awaiting_Micro_Results"))
                {
                    return Result<bool>.Fail($"لا يمكن تنفيذ أي إجراء لأن التقرير في حالة نهائية مغلقة ({previousStatus}).");
                }

                if (!ApprovalSecurityHelper.IsValidTransition(previousStatus, finalStatus, isSingleLevel: true))
                    return Result<bool>.Fail($"انتقال الحالة من ({previousStatus}) إلى ({finalStatus}) غير مسموح به.");

                bool isRejection = ApprovalSecurityHelper.IsRejectionTransition(previousStatus, finalStatus, gmDecision);
                string action = finalStatus == "Returned" ? "Returned" : (isRejection ? "Rejected" : "Approved");

                bool isSpecialistCorrective = !isRejection &&
                    (previousStatus is "Rejected" or "Corrective_In_Progress" or "Micro_Rejected" or "Micro_Resample_Pending" or "Micro_Corrective_In_Progress") &&
                    (finalStatus is "Corrective_In_Progress" or "Pending_QM_Decision" or "Pending_GM_Decision" or "Pending_Micro_QM" or "Micro_Corrective_In_Progress");

                if (!string.IsNullOrWhiteSpace(role) || userId > 0)
                {
                    var caps = await ApprovalSecurityHelper.GetRoleCapabilitiesAsync(conn, trans, role);
                    if (!ApprovalSecurityHelper.CanActOnStage(caps, previousStatus, action, isSpecialistCorrective))
                        return Result<bool>.Fail($"دور المستخدم ({role}) لا يملك صلاحية تنفيذ هذا الإجراء في المرحلة الحالية ({previousStatus}).");
                }

                if (action == "Rejected" &&
                    string.IsNullOrWhiteSpace(rejectionReason) &&
                    string.IsNullOrWhiteSpace(gmDecisionNotes) &&
                    string.IsNullOrWhiteSpace(rejectionNotes) &&
                    string.IsNullOrWhiteSpace(microRejectionReason))
                {
                    return Result<bool>.Fail("يرجى كتابة سبب الرفض أو الملاحظات قبل المتابعة.");
                }

                var actorCtx = await ApprovalSecurityHelper.ResolveActorAndSignatureAsync(conn, trans, userId, username, role);
                if (userId > 0)
                {
                    approvedBy = actorCtx.ActorStamp;
                    if (!string.IsNullOrEmpty(gmDecision) || finalStatus is "Closed" or "Rejected_By_GM" or "Rejected_Final")
                        gmDecisionBy = actorCtx.ActorStamp;
                    if (finalStatus is "Micro_Rejected" or "Micro_Resample_Pending" or "Micro_Corrective_In_Progress")
                        microRejectedBy = actorCtx.ActorStamp;
                }

                int dbRejectionCount = (int?)existing.rejection_count ?? 0;
                if (isRejection)
                {
                    rejectionCount = ApprovalSecurityHelper.ComputeNextRejectionCount(dbRejectionCount, previousStatus, finalStatus);
                }

                string nowIso = DateTime.UtcNow.ToString("o");
                var resultsSnapshot = await conn.QueryAsync<dynamic>(
                    "SELECT parameter_id, numeric_result, text_result, is_compliant FROM WaterQualityResults WHERE log_id = @Id ORDER BY id",
                    new { Id = id }, trans);
                string docHash = ApprovalSecurityHelper.ComputeSha256Hex(
                    JsonSerializer.Serialize(new { log_id = id, batch = (string?)existing.batch_number, results = resultsSnapshot }));

                string stepName = action switch
                {
                    "Rejected" => "رفض",
                    "Returned" => "إرجاع",
                    _ when isSpecialistCorrective => "رفع الإجراء التصحيحي",
                    _ when previousStatus == "Pending_QS" => "اعتماد مشرف الجودة",
                    _ when previousStatus is "Pending_QM" or "Pending_QM_Decision" or "Pending_Micro_QM" => "اعتماد مدير الجودة",
                    _ => "اعتماد"
                };
                string? comments = rejectionReason ?? gmDecisionNotes ?? rejectionNotes ?? microRejectionReason ?? correctiveAction;

                await ApprovalSecurityHelper.InsertApprovalHistoryAsync(
                    conn,
                    trans,
                    "WaterQuality",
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

                string sql = "UPDATE WaterQualityLogs SET approval_status = @Status";

                if (finalStatus == "Pending_Micro_QM")
                {
                    sql += ", micro_results_pending = 0, micro_entered_by = COALESCE(@ApprovedBy, micro_entered_by), micro_entered_at = @Now";
                }
                else if (finalStatus == "Pending_GM" || finalStatus == "Pending_Micro_GM")
                {
                    sql += ", qm_approved_by = @ApprovedBy, qm_approved_at = @Now";
                    if (rawStatus == "Approved_Stage1_QM") sql += ", stage1_qm_approved_by = @ApprovedBy, stage1_qm_approved_at = @Now";
                    if (finalStatus == "Pending_Micro_GM") sql += ", micro_qm_approved_by = @ApprovedBy, micro_qm_approved_at = @Now";
                }
                else if (finalStatus == "Approved" || finalStatus == "Awaiting_Micro_Results")
                {
                    if (previousStatus is "Pending_QM" or "Pending_QM_Decision")
                    {
                        sql += ", qm_approved_by = @ApprovedBy, qm_approved_at = @Now";
                        if (finalStatus == "Awaiting_Micro_Results")
                            sql += ", stage1_qm_approved_by = @ApprovedBy, stage1_qm_approved_at = @Now";
                    }
                    else if (previousStatus == "Pending_Micro_QM")
                    {
                        sql += ", micro_qm_approved_by = @ApprovedBy, micro_qm_approved_at = @Now";
                    }
                    else
                    {
                        sql += ", gm_approved_by = @ApprovedBy, gm_approved_at = @Now";
                        if (finalStatus == "Awaiting_Micro_Results") sql += ", stage1_gm_approved_by = @ApprovedBy, stage1_gm_approved_at = @Now";
                        if (finalStatus == "Approved") sql += ", micro_gm_approved_by = @ApprovedBy, micro_gm_approved_at = @Now";
                    }
                }
                else if (finalStatus == "Closed")
                {
                    if (previousStatus == "Pending_QM_Decision")
                    {
                        sql += ", qm_approved_by = COALESCE(@ApprovedBy, qm_approved_by), qm_approved_at = @Now";
                    }
                    else
                    {
                        sql += ", gm_approved_by = COALESCE(@ApprovedBy, gm_approved_by), gm_approved_at = @Now";
                    }
                }
                else if (finalStatus == "Micro_Rejected" || finalStatus == "Micro_Resample_Pending" || finalStatus == "Micro_Corrective_In_Progress")
                {
                    sql += ", micro_rejected_by = @MicroRejectedBy, micro_rejection_reason = @MicroRejectionReason, micro_rejected_at = @Now";
                    if (!string.IsNullOrEmpty(microRejectionAction)) sql += ", micro_rejection_action = @MicroRejectionAction";
                    if (finalStatus == "Micro_Resample_Pending") sql += ", micro_results_pending = 1";
                }
                else if (finalStatus == "Pending_GM_Decision")
                {
                    if (!string.IsNullOrEmpty(approvedBy))
                        sql += ", qm_approved_by = COALESCE(@ApprovedBy, qm_approved_by), qm_approved_at = @Now";
                }
                else if (finalStatus == "Pending_QM_Decision")
                {
                    // رفع الإجراء التصحيحي من أخصائي الجودة لمراجعة مدير الجودة
                }
                else if (finalStatus == "Rejected" || finalStatus == "Corrective_In_Progress" || finalStatus == "Rejected_By_GM" || finalStatus == "Rejected_Final" || finalStatus == "Returned")
                {
                    if (!string.IsNullOrEmpty(rejectionReason)) sql += ", rejection_reason = @RejectionReason";
                    bool isInitialRejection = isRejection && previousStatus != "Pending_QM_Decision" && previousStatus != "Pending_GM_Decision";
                    if (!string.IsNullOrEmpty(approvedBy) && (isInitialRejection || finalStatus == "Returned"))
                    {
                        sql += ", rejected_by = @ApprovedBy, rejected_at = @Now";
                    }
                }

                if (!string.IsNullOrEmpty(rejectionCategory)) sql += ", rejection_category = @RejectionCategory";
                if (!string.IsNullOrEmpty(severityLevel)) sql += ", severity_level = @SeverityLevel";
                if (!string.IsNullOrEmpty(rejectionNotes)) sql += ", rejection_notes = @RejectionNotes";
                if (!string.IsNullOrEmpty(affectedProducts)) sql += ", affected_products = @AffectedProducts";
                if (!string.IsNullOrEmpty(immediateAction)) sql += ", immediate_action = @ImmediateAction";
                if (!string.IsNullOrEmpty(correctiveAction)) sql += ", corrective_action = @CorrectiveAction";
                if (!string.IsNullOrEmpty(correctiveOwner)) sql += ", corrective_owner = @CorrectiveOwner";
                if (!string.IsNullOrEmpty(correctiveDueDate)) sql += ", corrective_due_date = @CorrectiveDueDate";
                if (!string.IsNullOrEmpty(gmDecision))
                {
                    sql += ", gm_decision = @GmDecision, gm_decision_by = @GmDecisionBy, gm_decision_at = @Now";
                    if (!string.IsNullOrEmpty(gmDecisionNotes)) sql += ", gm_decision_notes = @GmDecisionNotes";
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
                    RejectionCategory = rejectionCategory,
                    SeverityLevel = severityLevel,
                    RejectionNotes = rejectionNotes,
                    AffectedProducts = affectedProducts,
                    ImmediateAction = immediateAction,
                    CorrectiveAction = correctiveAction,
                    CorrectiveOwner = correctiveOwner,
                    CorrectiveDueDate = correctiveDueDate,
                    GmDecision = gmDecision,
                    GmDecisionBy = gmDecisionBy,
                    GmDecisionNotes = gmDecisionNotes,
                    MicroRejectionReason = microRejectionReason,
                    MicroRejectedBy = microRejectedBy,
                    MicroRejectionAction = microRejectionAction,
                    Now = nowIso,
                    Id = id
                }, trans);

                if (rowsAffected == 0)
                {
                    trans.Rollback();
                    return Result<bool>.Fail("تغيرت حالة التقرير من قبل مستخدم آخر، يرجى تحديث الصفحة والمحاولة مرة أخرى.");
                }

                trans.Commit();

                try
                {
                    await _audit.LogActionAsync(
                        "WaterQualityApproval",
                        id,
                        action,
                        userId > 0 ? userId : null,
                        actorCtx.ActorName,
                        JsonSerializer.Serialize(new { approval_status = previousStatus }),
                        JsonSerializer.Serialize(new { approval_status = finalStatus, comments }));
                }
                catch { }

                return Result<bool>.Ok(true, "تم تحديث الحالة بنجاح.");
            }
            catch (Exception ex)
            {
                trans.Rollback();
                return Result<bool>.Fail($"حدث خطأ أثناء تحديث الحالة: {ex.Message}");
            }
        }

        public async Task<Result<bool>> SaveMicroResultsAsync(
            int id,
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
                var existing = await conn.QuerySingleOrDefaultAsync<dynamic>(
                    "SELECT id, branch_id, approval_status, batch_number FROM WaterQualityLogs WHERE id = @Id",
                    new { Id = id }, trans);

                if (existing == null)
                    return Result<bool>.Fail("لم يتم العثور على تقرير فحص المياه.");

                if (effectiveBranchId.HasValue)
                {
                    int recBranch = ApprovalSecurityHelper.ResolveRecordBranchId((object?)existing.branch_id);
                    if (recBranch != effectiveBranchId.Value)
                        return Result<bool>.Fail("غير مصرح لك بإدخال نتائج فحص لتقرير تابع لمصنع آخر.");
                }

                var secCtx = await ApprovalSecurityHelper.GetUserSecurityContextAsync(conn, trans, userId, role, effectiveBranchId);
                if (!secCtx.IsActive)
                    return Result<bool>.Fail("غير مصرح: الحساب غير نشط أو غير موجود.");
                var caps = secCtx.Capabilities;
                if (!caps.IsAdmin && !caps.IsGeneralManager && !caps.HasApproveQS && !caps.HasApproveQM && !caps.CanCorrectiveSubmit)
                    return Result<bool>.Fail($"دور المستخدم ({role}) لا يملك صلاحية إدخال نتائج الفحص الميكروبيولوجي.");

                string previousStatus = !string.IsNullOrWhiteSpace((string?)existing.approval_status)
                    ? ((string)existing.approval_status).Trim()
                    : "Draft";

                string? expectedStatus = body.GetStringOrNull("expectedCurrentStatus", "expected_current_status");
                if (!string.IsNullOrWhiteSpace(expectedStatus) &&
                    !string.Equals(expectedStatus.Trim(), previousStatus, StringComparison.OrdinalIgnoreCase))
                {
                    return Result<bool>.Fail($"تغيرت حالة التقرير من ({expectedStatus.Trim()}) إلى ({previousStatus}) من قبل مستخدم آخر، يرجى تحديث الصفحة.");
                }

                if (previousStatus != "Pending_Micro_QM" &&
                    !ApprovalSecurityHelper.IsValidTransition(previousStatus, "Pending_Micro_QM"))
                {
                    return Result<bool>.Fail($"لا يمكن إدخال نتائج الفحص الميكروبيولوجي في الحالة الحالية ({previousStatus}).");
                }

                var actorCtx = await ApprovalSecurityHelper.ResolveActorAndSignatureAsync(conn, trans, userId, username, role);
                string? enteredBy = userId > 0 ? actorCtx.ActorStamp : body.GetStringOrNull("enteredBy", "EnteredBy");
                string now = DateTime.UtcNow.ToString("o");

                int updatedRows = await conn.ExecuteAsync(@"
                    UPDATE WaterQualityLogs SET 
                        micro_results_pending = 0,
                        micro_entered_by = @EnteredBy,
                        micro_entered_at = @Now,
                        approval_status = 'Pending_Micro_QM'
                    WHERE id = @Id AND approval_status = @PreviousStatus",
                    new { Id = id, EnteredBy = enteredBy, Now = now, PreviousStatus = previousStatus }, trans);
                if (updatedRows == 0)
                {
                    return Result<bool>.Fail("تغيرت حالة التقرير من قبل مستخدم آخر، يرجى تحديث الصفحة وإعادة المحاولة.");
                }

                if (body.TryGetProperty("results", out var resArr) && resArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var res in resArr.EnumerateArray())
                    {
                        int parameterId = res.GetInt("parameter_id", "parameterId");
                        decimal? numRes = res.GetDecimalOrNull("numeric_result", "numericResult");
                        string? textRes = res.GetStringOrNull("text_result", "textResult");
                        bool? isComp = res.GetBoolOrNull("is_compliant", "isCompliant");
                        string? notes = res.GetStringOrNull("notes", "Notes");

                        await conn.ExecuteAsync(@"
                            DELETE FROM WaterQualityResults WHERE log_id = @Id AND parameter_id = @ParameterId;
                            INSERT INTO WaterQualityResults (log_id, parameter_id, numeric_result, text_result, is_compliant, notes)
                            VALUES (@Id, @ParameterId, @NumRes, @TextRes, @IsComp, @Notes)",
                            new { Id = id, ParameterId = parameterId, NumRes = numRes, TextRes = textRes, IsComp = isComp, Notes = notes }, trans);
                    }
                }

                await ApprovalSecurityHelper.InsertApprovalHistoryAsync(
                    conn,
                    trans,
                    "WaterQuality",
                    id,
                    null,
                    "إدخال نتائج الفحص الميكروبيولوجي",
                    "Approved",
                    actorCtx,
                    role,
                    now,
                    "تم إدخال نتائج الفحص الميكروبيولوجي ورفعها لاعتماد مدير الجودة",
                    previousStatus,
                    "Pending_Micro_QM",
                    ApprovalSecurityHelper.ComputeSha256Hex($"{id}|{(string?)existing.batch_number}|Pending_Micro_QM|{now}"));

                trans.Commit();

                try
                {
                    await _audit.LogActionAsync(
                        "WaterQualityMicro",
                        id,
                        "SaveMicroResults",
                        userId > 0 ? userId : null,
                        actorCtx.ActorName,
                        JsonSerializer.Serialize(new { approval_status = previousStatus }),
                        JsonSerializer.Serialize(new { approval_status = "Pending_Micro_QM" }));
                }
                catch { }

                return Result<bool>.Ok(true, "تم حفظ نتائج الفحص الميكروبيولوجي بنجاح.");
            }
            catch (Exception ex)
            {
                trans.Rollback();
                return Result<bool>.Fail($"حدث خطأ أثناء حفظ النتائج: {ex.Message}");
            }
        }

        public async Task<Result<bool>> DeleteLogAsync(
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
                    "SELECT id, branch_id, approval_status FROM WaterQualityLogs WHERE id = @Id", new { Id = id }, trans);

                if (existing == null)
                    return Result<bool>.Fail("لم يتم العثور على التقرير.");

                if (effectiveBranchId.HasValue)
                {
                    int recBranch = ApprovalSecurityHelper.ResolveRecordBranchId((object?)existing.branch_id);
                    if (recBranch != effectiveBranchId.Value)
                        return Result<bool>.Fail("غير مصرح لك بحذف تقرير تابع لمصنع آخر.");
                }

                string existingStatus = !string.IsNullOrWhiteSpace((string?)existing.approval_status)
                    ? ((string)existing.approval_status).Trim()
                    : "Draft";

                if (!string.IsNullOrWhiteSpace(role) || userId > 0)
                {
                    var caps = await ApprovalSecurityHelper.GetRoleCapabilitiesAsync(conn, trans, role);
                    if (!caps.IsAdmin && !caps.IsGeneralManager && !caps.IsQualityManager)
                        return Result<bool>.Fail("غير مصرح لك بحذف تقارير فحص المياه.");

                    if (ApprovalSecurityHelper.IsTerminalStatus(existingStatus) && !caps.IsAdmin && !caps.IsGeneralManager)
                        return Result<bool>.Fail("غير مصرح لك بحذف تقرير معتمد أو مغلق نهائياً.");
                }

                await conn.ExecuteAsync(
                    "DELETE FROM report_approvals WHERE entity_type = 'WaterQuality' AND record_id = @Id",
                    new { Id = id }, trans);
                await conn.ExecuteAsync("DELETE FROM WaterQualityResults WHERE log_id = @Id", new { Id = id }, trans);
                await conn.ExecuteAsync("DELETE FROM WaterQualityLogs WHERE id = @Id", new { Id = id }, trans);
                trans.Commit();

                try
                {
                    await _audit.LogActionAsync(
                        "WaterQualityLog",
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

        public async Task<IEnumerable<dynamic>> GetDailyWaterReportsAsync()
        {
            using var conn = _db.CreateConnection();
            return await conn.QueryAsync<dynamic>("SELECT * FROM daily_water_reports ORDER BY id DESC");
        }

        public async Task<Result<int>> SaveDailyWaterReportAsync(JsonElement reportData)
        {
            using var conn = _db.CreateConnection();
            string date = reportData.GetString("date", null, null, DateTime.UtcNow.ToString("yyyy-MM-dd"));
            string day = reportData.GetString("day", null, null, DateTime.UtcNow.DayOfWeek.ToString());

            var id = await conn.QuerySingleAsync<int>(@"
                INSERT INTO daily_water_reports (date, day)
                VALUES (@Date, @Day);
                SELECT CAST(SCOPE_IDENTITY() as int);",
                new { Date = date, Day = day });

            return Result<int>.Ok(id, "تم حفظ التقرير اليومي بنجاح.");
        }
    }
}
