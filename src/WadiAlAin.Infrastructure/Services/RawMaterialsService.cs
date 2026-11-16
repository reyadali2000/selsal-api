using Dapper;
using WadiAlAin.Application.Common.Interfaces;
using WadiAlAin.Application.Common.Models;
using WadiAlAin.Application.Interfaces;
using WadiAlAin.Application.Common.Helpers;
using WadiAlAin.Application.DTOs.Common;
using System.Text.Json;

namespace WadiAlAin.Infrastructure.Services
{
    public class RawMaterialsService : IRawMaterialsService
    {
        private readonly IDbConnectionFactory _db;
        private readonly IAuditService _audit;

        public RawMaterialsService(IDbConnectionFactory db, IAuditService audit)
        {
            _db = db;
            _audit = audit;
        }

        public async Task<IEnumerable<dynamic>> GetReportsAsync(int? branchId)
        {
            using var conn = _db.CreateConnection();
            string sql = "SELECT * FROM RawMaterialReports";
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
                "SELECT * FROM RawMaterialReports WHERE id = @Id", new { Id = id });

            if (report == null)
                return Result<dynamic>.Fail("لم يتم العثور على التقرير.");

            if (effectiveBranchId.HasValue)
            {
                int recBranch = ApprovalSecurityHelper.ResolveRecordBranchId((object?)report.branch_id);
                if (recBranch != effectiveBranchId.Value)
                    return Result<dynamic>.Fail("غير مصرح لك بالاطلاع على تقارير تابعة لمصنع آخر.");
            }

            var general = await conn.QueryAsync<dynamic>(
                "SELECT * FROM RawMaterialGeneralResults WHERE report_id = @ReportId", new { ReportId = id });

            var annex = await conn.QueryAsync<dynamic>(
                "SELECT * FROM RawMaterialAnnexResults WHERE report_id = @ReportId", new { ReportId = id });

            var approvals = await conn.QueryAsync<dynamic>(
                "SELECT * FROM report_approvals WHERE entity_type = 'RawMaterial' AND record_id = @ReportId ORDER BY id",
                new { ReportId = id });

            return Result<dynamic>.Ok(new { Report = report, GeneralResults = general, AnnexResults = annex, Approvals = approvals });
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
                JsonElement reportElem = body;
                if (body.ValueKind == JsonValueKind.Object && body.TryGetProperty("report", out var nestedRep))
                {
                    reportElem = nestedRep;
                }

                int reportId = reportElem.GetInt("id", null, 0);
                string createdAt = reportElem.GetString("createdAt", "created_at", null, DateTime.UtcNow.ToString("o"));
                string supplierName = reportElem.GetString("supplierName", "supplier_name", null, "");
                string poNumber = reportElem.GetString("poNumber", "po_number", null, "");
                string materialName = reportElem.GetString("materialName", "material_name", "material_type", "");
                string receiptNumber = reportElem.GetString("receiptNumber", "receipt_number", "invoice_number", "");
                string receivedQuantity = reportElem.GetString("receivedQuantity", "received_quantity", null, "");
                string inspectedQuantity = reportElem.GetString("inspectedQuantity", "inspected_quantity", "sample_size", "");
                string acceptedQuantity = reportElem.GetString("acceptedQuantity", "accepted_quantity", null, "");
                string rejectedQuantity = reportElem.GetString("rejectedQuantity", "rejected_quantity", null, "");
                string inspectorName = reportElem.GetString("inspectorName", "inspector_name", null, "");
                string batchNumber = reportElem.GetString("batchNumber", "batch_number", "lot_number", "");
                string qualityDecision = reportElem.GetString("qualityDecision", "quality_decision", null, "Accepted");
                bool actionHold = reportElem.GetBool("actionHold", "action_hold", false);
                bool actionReject = reportElem.GetBool("actionReject", "action_reject", false);
                bool actionReturnToSupplier = reportElem.GetBool("actionReturnToSupplier", "action_return_to_supplier", false);
                bool actionNcr = reportElem.GetBool("actionNcr", "action_ncr", false);
                string? ncrNumber = reportElem.GetStringOrNull("ncrNumber", "ncr_number");
                string generalNotes = reportElem.GetString("generalNotes", "general_notes", null, "");
                string annexNotes = reportElem.GetString("annexNotes", "annex_notes", null, "");
                string approvalStatus = reportElem.GetString("approvalStatus", "approval_status", null, "Pending_QM");
                string categoryKey = reportElem.GetString("categoryKey", "category_key", null, "raw_material");
                string annexCode = reportElem.GetString("annexCode", "annex_code", null, "");
                string annexTitle = reportElem.GetString("annexTitle", "annex_title", null, "");
                string dateStr = reportElem.GetString("dateStr", "date_str", "received_date", "");
                string timeStr = reportElem.GetString("timeStr", "time_str", null, "");
                int branchId = reportElem.GetInt("branchId", "branch_id", 1);
                if (effectiveBranchId.HasValue)
                    branchId = effectiveBranchId.Value;

                string branchName = reportElem.GetString("branchName", "branch_name", null, "مصنع أرتل");

                string? labResponsibleName = reportElem.GetStringOrNull("labResponsibleName", "lab_responsible_name");
                string? labResponsibleAt = reportElem.GetStringOrNull("labResponsibleAt", "lab_responsible_at");
                string? qmApprovedBy = reportElem.GetStringOrNull("qmApprovedBy", "qm_approved_by");
                string? qmApprovedAt = reportElem.GetStringOrNull("qmApprovedAt", "qm_approved_at");
                string? gmApprovedBy = reportElem.GetStringOrNull("gmApprovedBy", "gm_approved_by");
                string? gmApprovedAt = reportElem.GetStringOrNull("gmApprovedAt", "gm_approved_at");
                string? rejectedBy = reportElem.GetStringOrNull("rejectedBy", "rejected_by");
                string? rejectionReason = reportElem.GetStringOrNull("rejectionReason", "rejection_reason");
                string? rejectionCategory = reportElem.GetStringOrNull("rejectionCategory", "rejection_category");
                string? severityLevel = reportElem.GetStringOrNull("severityLevel", "severity_level");
                string? rejectionNotes = reportElem.GetStringOrNull("rejectionNotes", "rejection_notes");
                string? affectedProducts = reportElem.GetStringOrNull("affectedProducts", "affected_products");
                string? immediateAction = reportElem.GetStringOrNull("immediateAction", "immediate_action");
                string? correctiveAction = reportElem.GetStringOrNull("correctiveAction", "corrective_action");
                string? correctiveOwner = reportElem.GetStringOrNull("correctiveOwner", "corrective_owner");
                string? correctiveDueDate = reportElem.GetStringOrNull("correctiveDueDate", "corrective_due_date");
                string? gmDecision = reportElem.GetStringOrNull("gmDecision", "gm_decision");
                string? gmDecisionBy = reportElem.GetStringOrNull("gmDecisionBy", "gm_decision_by");
                string? gmDecisionAt = reportElem.GetStringOrNull("gmDecisionAt", "gm_decision_at");
                string? gmDecisionNotes = reportElem.GetStringOrNull("gmDecisionNotes", "gm_decision_notes");

                var secCtx = await ApprovalSecurityHelper.GetUserSecurityContextAsync(conn, trans, userId, role, effectiveBranchId);
                if (!secCtx.IsActive)
                    return Result<int>.Fail("غير مصرح: الحساب غير نشط أو غير موجود.");

                var caps = secCtx.Capabilities;
                var enforcedBranchId = secCtx.GetEffectiveBranchId(effectiveBranchId);
                if (enforcedBranchId.HasValue)
                    branchId = enforcedBranchId.Value;

                var existingRow = reportId > 0
                    ? await conn.QuerySingleOrDefaultAsync<dynamic>(
                        "SELECT id, branch_id, approval_status FROM RawMaterialReports WHERE id = @reportId",
                        new { reportId }, trans)
                    : null;

                bool existsInDb = existingRow != null;
                bool canSave = secCtx.HasAnyPermission("create_raw_material_reports", "fill_rpt_raw_material") ||
                               (existsInDb && (secCtx.HasPermission("edit_reports") || caps.CanCorrectiveSubmit));
                if (!canSave)
                    return Result<int>.Fail("غير مصرح: لا تملك صلاحية إنشاء أو تعديل تقارير فحص المواد الخام.");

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
                        or "Rejected" or "Returned" or "Corrective_In_Progress";

                    if (!isEditable && !caps.IsAdmin)
                        return Result<int>.Fail($"لا يمكن تعديل بيانات التقرير في حالته الحالية ({existingStatus}).");

                    isNewReviewCycle = (existingStatus is "Rejected" or "Returned" or "Corrective_In_Progress") &&
                                       (approvalStatus is "Pending_Lab" or "Pending_QS" or "Pending_QM" or "Approved");
                    isResubmission = isNewReviewCycle ||
                                     ((existingStatus is "Rejected" or "Returned" or "Corrective_In_Progress") &&
                                      approvalStatus == "Pending_QM_Decision");

                    await conn.ExecuteAsync(@"
                        UPDATE RawMaterialReports SET
                            category_key = @categoryKey, annex_code = @annexCode, annex_title = @annexTitle,
                            date_str = @dateStr, time_str = @timeStr, supplier_name = @supplierName, po_number = @poNumber,
                            material_name = @materialName, receipt_number = @receiptNumber, received_quantity = @receivedQuantity,
                            inspected_quantity = @inspectedQuantity, accepted_quantity = @acceptedQuantity, rejected_quantity = @rejectedQuantity,
                            inspector_name = @inspectorName, batch_number = @batchNumber, quality_decision = @qualityDecision,
                            action_hold = @actionHold, action_reject = @actionReject, action_return_to_supplier = @actionReturnToSupplier, action_ncr = @actionNcr,
                            ncr_number = @ncrNumber, general_notes = @generalNotes, annex_notes = @annexNotes,
                            approval_status = @approvalStatus, branch_id = @branchId, branch_name = @branchName,
                            lab_responsible_name = CASE WHEN @clearStamps = 1 THEN NULL ELSE COALESCE(@labResponsibleName, lab_responsible_name) END,
                            lab_responsible_at = CASE WHEN @clearStamps = 1 THEN NULL ELSE COALESCE(@labResponsibleAt, lab_responsible_at) END,
                            qm_approved_by = CASE WHEN @clearStamps = 1 THEN NULL ELSE COALESCE(@qmApprovedBy, qm_approved_by) END,
                            qm_approved_at = CASE WHEN @clearStamps = 1 THEN NULL ELSE COALESCE(@qmApprovedAt, qm_approved_at) END,
                            gm_approved_by = CASE WHEN @clearStamps = 1 THEN NULL ELSE COALESCE(@gmApprovedBy, gm_approved_by) END,
                            gm_approved_at = CASE WHEN @clearStamps = 1 THEN NULL ELSE COALESCE(@gmApprovedAt, gm_approved_at) END,
                            rejected_by = CASE WHEN @clearStamps = 1 THEN NULL ELSE COALESCE(@rejectedBy, rejected_by) END,
                            rejected_at = CASE WHEN @clearStamps = 1 THEN NULL ELSE rejected_at END,
                            rejection_reason = CASE WHEN @clearStamps = 1 THEN NULL ELSE COALESCE(@rejectionReason, rejection_reason) END,
                            rejection_category = COALESCE(@rejectionCategory, rejection_category),
                            severity_level = COALESCE(@severityLevel, severity_level),
                            rejection_notes = COALESCE(@rejectionNotes, rejection_notes),
                            affected_products = COALESCE(@affectedProducts, affected_products),
                            immediate_action = COALESCE(@immediateAction, immediate_action),
                            corrective_action = COALESCE(@correctiveAction, corrective_action),
                            corrective_owner = COALESCE(@correctiveOwner, corrective_owner),
                            corrective_due_date = COALESCE(@correctiveDueDate, corrective_due_date),
                            gm_decision = CASE WHEN @clearStamps = 1 THEN NULL ELSE COALESCE(@gmDecision, gm_decision) END,
                            gm_decision_by = CASE WHEN @clearStamps = 1 THEN NULL ELSE COALESCE(@gmDecisionBy, gm_decision_by) END,
                            gm_decision_at = CASE WHEN @clearStamps = 1 THEN NULL ELSE COALESCE(@gmDecisionAt, gm_decision_at) END,
                            gm_decision_notes = CASE WHEN @clearStamps = 1 THEN NULL ELSE COALESCE(@gmDecisionNotes, gm_decision_notes) END
                        WHERE id = @reportId",
                        new
                        {
                            categoryKey, annexCode, annexTitle, dateStr, timeStr, supplierName, poNumber, materialName, receiptNumber,
                            receivedQuantity, inspectedQuantity, acceptedQuantity, rejectedQuantity, inspectorName, batchNumber, qualityDecision,
                            actionHold, actionReject, actionReturnToSupplier, actionNcr, ncrNumber, generalNotes, annexNotes, approvalStatus,
                            branchId, branchName,
                            labResponsibleName = isNewReviewCycle ? null : labResponsibleName,
                            labResponsibleAt = isNewReviewCycle ? null : labResponsibleAt,
                            qmApprovedBy = isNewReviewCycle ? null : qmApprovedBy,
                            qmApprovedAt = isNewReviewCycle ? null : qmApprovedAt,
                            gmApprovedBy = isNewReviewCycle ? null : gmApprovedBy,
                            gmApprovedAt = isNewReviewCycle ? null : gmApprovedAt,
                            rejectedBy = isNewReviewCycle ? null : rejectedBy,
                            rejectionReason = isNewReviewCycle ? null : rejectionReason,
                            rejectionCategory, severityLevel, rejectionNotes, affectedProducts, immediateAction,
                            correctiveAction, correctiveOwner, correctiveDueDate,
                            gmDecision = isNewReviewCycle ? null : gmDecision,
                            gmDecisionBy = isNewReviewCycle ? null : gmDecisionBy,
                            gmDecisionAt = isNewReviewCycle ? null : gmDecisionAt,
                            gmDecisionNotes = isNewReviewCycle ? null : gmDecisionNotes,
                            clearStamps = isNewReviewCycle ? 1 : 0,
                            reportId
                        }, trans);

                    await conn.ExecuteAsync("DELETE FROM RawMaterialGeneralResults WHERE report_id = @reportId", new { reportId }, trans);
                    await conn.ExecuteAsync("DELETE FROM RawMaterialAnnexResults WHERE report_id = @reportId", new { reportId }, trans);

                    if (isResubmission)
                    {
                        var actorCtx = await ApprovalSecurityHelper.ResolveActorAndSignatureAsync(conn, trans, userId, username, role);
                        await ApprovalSecurityHelper.InsertApprovalHistoryAsync(
                            conn,
                            trans,
                            "RawMaterial",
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
                            ApprovalSecurityHelper.ComputeSha256Hex($"{materialName}|{batchNumber}|{poNumber}|{approvalStatus}"));
                    }
                }
                else
                {
                    reportId = await conn.QuerySingleAsync<int>(@"
                        INSERT INTO RawMaterialReports (
                            category_key, annex_code, annex_title, created_at, date_str, time_str, supplier_name, po_number,
                            material_name, receipt_number, received_quantity, inspected_quantity, accepted_quantity, rejected_quantity,
                            inspector_name, batch_number, quality_decision, action_hold, action_reject, action_return_to_supplier, action_ncr,
                            ncr_number, general_notes, annex_notes, approval_status, branch_id, branch_name,
                            lab_responsible_name, lab_responsible_at, qm_approved_by, qm_approved_at, gm_approved_by, gm_approved_at,
                            rejected_by, rejection_reason, rejection_category, severity_level, rejection_notes, affected_products,
                            immediate_action, corrective_action, corrective_owner, corrective_due_date,
                            gm_decision, gm_decision_by, gm_decision_at, gm_decision_notes
                        ) VALUES (
                            @categoryKey, @annexCode, @annexTitle, @createdAt, @dateStr, @timeStr, @supplierName, @poNumber,
                            @materialName, @receiptNumber, @receivedQuantity, @inspectedQuantity, @acceptedQuantity, @rejectedQuantity,
                            @inspectorName, @batchNumber, @qualityDecision, @actionHold, @actionReject, @actionReturnToSupplier, @actionNcr,
                            @ncrNumber, @generalNotes, @annexNotes, @approvalStatus, @branchId, @branchName,
                            @labResponsibleName, @labResponsibleAt, @qmApprovedBy, @qmApprovedAt, @gmApprovedBy, @gmApprovedAt,
                            @rejectedBy, @rejectionReason, @rejectionCategory, @severityLevel, @rejectionNotes, @affectedProducts,
                            @immediateAction, @correctiveAction, @correctiveOwner, @correctiveDueDate,
                            @gmDecision, @gmDecisionBy, @gmDecisionAt, @gmDecisionNotes
                        );
                        SELECT CAST(SCOPE_IDENTITY() AS INT);",
                        new
                        {
                            categoryKey, annexCode, annexTitle, createdAt, dateStr, timeStr, supplierName, poNumber, materialName, receiptNumber,
                            receivedQuantity, inspectedQuantity, acceptedQuantity, rejectedQuantity, inspectorName, batchNumber, qualityDecision,
                            actionHold, actionReject, actionReturnToSupplier, actionNcr, ncrNumber, generalNotes, annexNotes, approvalStatus,
                            branchId, branchName, labResponsibleName, labResponsibleAt, qmApprovedBy, qmApprovedAt, gmApprovedBy, gmApprovedAt,
                            rejectedBy, rejectionReason, rejectionCategory, severityLevel, rejectionNotes, affectedProducts, immediateAction,
                            correctiveAction, correctiveOwner, correctiveDueDate, gmDecision, gmDecisionBy, gmDecisionAt, gmDecisionNotes
                        }, trans);
                }

                JsonElement itemsElem = default;
                if (body.TryGetProperty("items", out var itArr) && itArr.ValueKind == JsonValueKind.Array) itemsElem = itArr;
                else if (reportElem.TryGetProperty("items", out var itArr2) && itArr2.ValueKind == JsonValueKind.Array) itemsElem = itArr2;

                if (itemsElem.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in itemsElem.EnumerateArray())
                    {
                        int itemId = item.GetInt("itemId", "item_id", 0);
                        string itemName = item.GetString("itemName", "item_name", null, "");
                        string acceptanceCriteria = item.GetString("acceptanceCriteria", "acceptance_criteria", null, "");
                        bool isCompliant = item.GetBool("isCompliant", "is_compliant", true);
                        string? resultValue = item.GetStringOrNull("resultValue", "result_value");
                        string? notes = item.GetStringOrNull("notes");
                        string itemType = item.GetString("itemType", "item_type", null, "general");

                        if (itemType.ToLower() == "annex" || itemType.ToLower() == "special")
                        {
                            await conn.ExecuteAsync(@"
                                INSERT INTO RawMaterialAnnexResults (report_id, item_id, item_name, acceptance_criteria, is_compliant, result_value, notes)
                                VALUES (@ReportId, @ItemId, @ItemName, @AcceptanceCriteria, @IsCompliant, @ResultValue, @Notes)",
                                new { ReportId = reportId, ItemId = itemId, ItemName = itemName, AcceptanceCriteria = acceptanceCriteria, IsCompliant = isCompliant ? 1 : 0, ResultValue = resultValue, Notes = notes }, trans);
                        }
                        else
                        {
                            await conn.ExecuteAsync(@"
                                INSERT INTO RawMaterialGeneralResults (report_id, item_id, item_name, acceptance_criteria, is_compliant, result_value, notes)
                                VALUES (@ReportId, @ItemId, @ItemName, @AcceptanceCriteria, @IsCompliant, @ResultValue, @Notes)",
                                new { ReportId = reportId, ItemId = itemId, ItemName = itemName, AcceptanceCriteria = acceptanceCriteria, IsCompliant = isCompliant ? 1 : 0, ResultValue = resultValue, Notes = notes }, trans);
                        }
                    }
                }

                trans.Commit();

                try
                {
                    string auditAction = isResubmission ? "ResubmitReport" : (existsInDb ? "UpdateReport" : "CreateReport");
                    await _audit.LogActionAsync(
                        "RawMaterialReport",
                        reportId,
                        auditAction,
                        userId > 0 ? userId : null,
                        string.IsNullOrWhiteSpace(username) ? null : username,
                        existsInDb ? JsonSerializer.Serialize(new { approval_status = existingStatus }) : null,
                        JsonSerializer.Serialize(new { material_name = materialName, batch_number = batchNumber, approval_status = approvalStatus }));
                }
                catch { }

                return Result<int>.Ok(reportId, "تم حفظ تقرير المواد الخام بنجاح.");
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
                    "SELECT * FROM RawMaterialReports WHERE id = @Id", new { Id = id }, trans);

                if (existing == null)
                    return Result<bool>.Fail("لم يتم العثور على تقرير المواد الأولية.");

                if (effectiveBranchId.HasValue)
                {
                    int recBranch = ApprovalSecurityHelper.ResolveRecordBranchId((object?)existing.branch_id);
                    if (recBranch != effectiveBranchId.Value)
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

                if (!ApprovalSecurityHelper.IsValidTransition(previousStatus, finalStatus))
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
                var genRows = await conn.QueryAsync<dynamic>(
                    "SELECT item_id, is_compliant, result_value FROM RawMaterialGeneralResults WHERE report_id = @Id ORDER BY id",
                    new { Id = id }, trans);
                var annexRows = await conn.QueryAsync<dynamic>(
                    "SELECT item_id, is_compliant, result_value FROM RawMaterialAnnexResults WHERE report_id = @Id ORDER BY id",
                    new { Id = id }, trans);
                string docHash = ApprovalSecurityHelper.ComputeSha256Hex(
                    JsonSerializer.Serialize(new { report_id = id, batch = (string?)existing.batch_number, genRows, annexRows }));

                string stepName = action switch
                {
                    "Rejected" => "رفض",
                    "Returned" => "إرجاع",
                    _ => isSpecialistCorrective ? "رفع الإجراء التصحيحي" : "اعتماد"
                };
                string? comments = rejectionReason ?? dto.GmDecisionNotes ?? dto.RejectionNotes ?? dto.CorrectiveAction;

                await ApprovalSecurityHelper.InsertApprovalHistoryAsync(
                    conn,
                    trans,
                    "RawMaterial",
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

                string sql = "UPDATE RawMaterialReports SET approval_status = @Status";

                if (finalStatus == "Pending_QM" && previousStatus is "Pending_QS" or "Pending_Lab" or "Draft")
                {
                    sql += ", lab_responsible_name = COALESCE(@ApprovedBy, lab_responsible_name), lab_responsible_at = @Now";
                }
                else if (finalStatus == "Pending_GM" || finalStatus == "Pending_Micro_QM" || finalStatus == "Pending_Micro_GM")
                {
                    sql += ", qm_approved_by = @ApprovedBy, qm_approved_at = @Now";
                }
                else if (finalStatus == "Approved")
                {
                    sql += ", gm_approved_by = @ApprovedBy, gm_approved_at = @Now";
                }
                else if (finalStatus == "Closed")
                {
                    sql += ", gm_approved_by = COALESCE(@ApprovedBy, gm_approved_by), gm_approved_at = @Now, gm_decision = COALESCE(@GmDecision, 'Approved'), gm_decision_by = COALESCE(@GmDecisionBy, @ApprovedBy), gm_decision_at = @Now";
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

                trans.Commit();

                try
                {
                    await _audit.LogActionAsync(
                        "RawMaterialApproval",
                        id,
                        action,
                        userId > 0 ? userId : null,
                        actorCtx.ActorName,
                        JsonSerializer.Serialize(new { approval_status = previousStatus }),
                        JsonSerializer.Serialize(new { approval_status = finalStatus, comments }));
                }
                catch { }

                return Result<bool>.Ok(true, "تم تحديث حالة تقرير المواد الأولية وسجل الاعتماد بنجاح.");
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
                    "SELECT id, branch_id, approval_status FROM RawMaterialReports WHERE id = @Id", new { Id = id }, trans);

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
                        return Result<bool>.Fail("غير مصرح لك بحذف تقارير المواد الأولية.");

                    if (ApprovalSecurityHelper.IsTerminalStatus(existingStatus) && !caps.IsAdmin && !caps.IsGeneralManager)
                        return Result<bool>.Fail("غير مصرح لك بحذف تقرير معتمد أو مغلق نهائياً.");
                }

                await conn.ExecuteAsync(
                    "DELETE FROM report_approvals WHERE entity_type = 'RawMaterial' AND record_id = @Id",
                    new { Id = id }, trans);
                await conn.ExecuteAsync("DELETE FROM RawMaterialGeneralResults WHERE report_id = @Id", new { Id = id }, trans);
                await conn.ExecuteAsync("DELETE FROM RawMaterialAnnexResults WHERE report_id = @Id", new { Id = id }, trans);
                await conn.ExecuteAsync("DELETE FROM RawMaterialReports WHERE id = @Id", new { Id = id }, trans);
                trans.Commit();

                try
                {
                    await _audit.LogActionAsync(
                        "RawMaterialReport",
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
    }
}
