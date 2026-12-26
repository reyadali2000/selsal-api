using Dapper;
using WadiAlAin.Application.Common.Interfaces;
using WadiAlAin.Application.Common.Models;
using WadiAlAin.Application.Interfaces;
using WadiAlAin.Application.Common.Helpers;
using System.Data;
using System.Text.Json;

namespace WadiAlAin.Infrastructure.Services
{
    public class DynamicReportService : IDynamicReportService
    {
        private readonly IDbConnectionFactory _db;
        private readonly IAuditService _audit;

        public DynamicReportService(IDbConnectionFactory db, IAuditService audit)
        {
            _db = db;
            _audit = audit;
        }

        public async Task<IEnumerable<dynamic>> GetCategoriesAsync()
        {
            using var conn = _db.CreateConnection();
            return await conn.QueryAsync<dynamic>("SELECT * FROM dr_categories WHERE is_active = 1 ORDER BY sort_order, id");
        }

        public async Task<IEnumerable<dynamic>> GetTemplatesAsync(int? categoryId)
        {
            using var conn = _db.CreateConnection();
            string sql = "SELECT * FROM dr_reports WHERE is_active = 1";
            if (categoryId.HasValue) sql += " AND category_id = @CategoryId";
            sql += " ORDER BY sort_order, id";
            return await conn.QueryAsync<dynamic>(sql, new { CategoryId = categoryId });
        }

        public async Task<Result<dynamic>> GetTemplateDetailsAsync(int id)
        {
            using var conn = _db.CreateConnection();
            var report = await conn.QuerySingleOrDefaultAsync<dynamic>(
                "SELECT * FROM dr_reports WHERE id = @Id", new { Id = id });

            if (report == null)
                return Result<dynamic>.Fail("لم يتم العثور على القالب.");

            var sections = await conn.QueryAsync<dynamic>(
                "SELECT * FROM dr_sections WHERE report_id = @ReportId ORDER BY sort_order, id", new { ReportId = id });

            var fields = await conn.QueryAsync<dynamic>(
                "SELECT * FROM dr_fields WHERE report_id = @ReportId ORDER BY sort_order, id", new { ReportId = id });

            var versions = await conn.QueryAsync<dynamic>(
                "SELECT * FROM dr_report_versions WHERE report_id = @ReportId ORDER BY version_number DESC", new { ReportId = id });

            return Result<dynamic>.Ok(new
            {
                Template = report,
                Report = report,
                Sections = sections,
                Fields = fields,
                Versions = versions
            });
        }

        public async Task<IEnumerable<dynamic>> GetRecordsAsync(int? reportId, int? branchId)
        {
            using var conn = _db.CreateConnection();
            string sql = @"
                SELECT r.*, COALESCE(u.full_name, r.created_by) AS created_by
                FROM dr_records r
                LEFT JOIN Users u ON r.created_by = u.username
                WHERE 1=1";
            if (reportId.HasValue) sql += " AND r.report_id = @ReportId";
            if (branchId.HasValue)
            {
                if (branchId.Value == 1)
                    sql += " AND (r.branch_id = 1 OR r.branch_id IS NULL OR r.branch_id = 0)";
                else
                    sql += " AND r.branch_id = @BranchId";
            }
            sql += " ORDER BY r.id DESC";
            return await conn.QueryAsync<dynamic>(sql, new { ReportId = reportId, BranchId = branchId });
        }

        public async Task<object> GetDynamicReportStatsAsync(string? timeframe, int? branchId)
        {
            using var conn = _db.CreateConnection();
            int totalReports = await conn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dr_reports WHERE is_active = 1");

            string whereSql = "WHERE 1=1";
            if (branchId.HasValue && branchId.Value > 0)
            {
                if (branchId.Value == 1)
                    whereSql += " AND (branch_id = 1 OR branch_id IS NULL OR branch_id = 0)";
                else
                    whereSql += " AND branch_id = @BranchId";
            }

            DateTime? minDate = null;
            string tf = (timeframe ?? "all").Trim().ToLowerInvariant();
            if (tf == "today" || tf == "day") minDate = DateTime.UtcNow.Date;
            else if (tf == "week") minDate = DateTime.UtcNow.Date.AddDays(-7);
            else if (tf == "month") minDate = DateTime.UtcNow.Date.AddDays(-30);

            if (minDate.HasValue)
            {
                whereSql += " AND created_at >= @MinDate";
            }

            string statsSql = $@"
                SELECT
                    COUNT(*) AS TotalRecords,
                    SUM(CASE WHEN approval_status IN ('Approved', 'Closed', 'Approved_GM', 'Approved_QM') THEN 1 ELSE 0 END) AS ApprovedRecords,
                    SUM(CASE WHEN approval_status = 'Pending_QS' THEN 1 ELSE 0 END) AS PendingQS,
                    SUM(CASE WHEN approval_status = 'Pending_QM' THEN 1 ELSE 0 END) AS PendingQM,
                    SUM(CASE WHEN approval_status = 'Pending_GM' THEN 1 ELSE 0 END) AS PendingGM,
                    SUM(CASE WHEN approval_status IN ('Rejected', 'Rejected_By_GM', 'Rejected_Final') THEN 1 ELSE 0 END) AS RejectedRecords,
                    SUM(CASE WHEN approval_status = 'Corrective_In_Progress' THEN 1 ELSE 0 END) AS CorrectiveInProgress,
                    SUM(CASE WHEN approval_status = 'Pending_QM_Decision' THEN 1 ELSE 0 END) AS PendingQMDecision,
                    SUM(CASE WHEN approval_status = 'Pending_GM_Decision' THEN 1 ELSE 0 END) AS PendingGMDecision,
                    SUM(CASE WHEN COALESCE(is_compliant, 1) = 1 AND approval_status NOT IN ('Rejected', 'Rejected_By_GM', 'Rejected_Final', 'Corrective_In_Progress') THEN 1 ELSE 0 END) AS CompliantRecords
                FROM dr_records
                {whereSql}";

            var row = await conn.QuerySingleOrDefaultAsync<dynamic>(statsSql, new
            {
                BranchId = branchId,
                MinDate = minDate?.ToString("yyyy-MM-dd")
            });

            return new
            {
                totalReports,
                totalRecords = (int?)(row?.TotalRecords) ?? 0,
                approvedRecords = (int?)(row?.ApprovedRecords) ?? 0,
                pendingQS = (int?)(row?.PendingQS) ?? 0,
                pendingQM = (int?)(row?.PendingQM) ?? 0,
                pendingGM = (int?)(row?.PendingGM) ?? 0,
                rejectedRecords = (int?)(row?.RejectedRecords) ?? 0,
                correctiveInProgress = (int?)(row?.CorrectiveInProgress) ?? 0,
                pendingQMDecision = (int?)(row?.PendingQMDecision) ?? 0,
                pendingGMDecision = (int?)(row?.PendingGMDecision) ?? 0,
                compliantRecords = (int?)(row?.CompliantRecords) ?? 0
            };
        }

        public async Task<Result<dynamic>> GetRecordDetailsAsync(int id, int? effectiveBranchId = null)
        {
            using var conn = _db.CreateConnection();
            var record = await conn.QuerySingleOrDefaultAsync<dynamic>(@"
                SELECT r.*, COALESCE(u.full_name, r.created_by) AS created_by
                FROM dr_records r
                LEFT JOIN Users u ON r.created_by = u.username
                WHERE r.id = @Id", new { Id = id });

            if (record == null)
                return Result<dynamic>.Fail("لم يتم العثور على السجل.");

            if (effectiveBranchId.HasValue)
            {
                var dict = (IDictionary<string, object>)record;
                int recBranch = dict.TryGetValue("branch_id", out var bVal) && bVal != null && int.TryParse(bVal.ToString(), out int b) && b > 0 ? b : 1;
                if (recBranch != effectiveBranchId.Value)
                {
                    return Result<dynamic>.Fail("غير مصرح لك بالاطلاع على سجلات تابعة لمصنع آخر.");
                }
            }

            var values = await conn.QueryAsync<dynamic>(@"
                SELECT v.*, f.field_key, f.label, f.field_type, f.unit
                FROM dr_values v
                INNER JOIN dr_fields f ON v.field_id = f.id
                WHERE v.record_id = @RecordId", new { RecordId = id });

            var approvals = await conn.QueryAsync<dynamic>(
                "SELECT * FROM report_approvals WHERE entity_type = 'DynamicReport' AND record_id = @RecordId ORDER BY id", new { RecordId = id });

            return Result<dynamic>.Ok(new { Record = record, Values = values, Approvals = approvals });
        }

        public async Task<Result<int>> SaveRecordAsync(int userId, string username, string role, JsonElement body, int? effectiveBranchId = null)
        {
            using var conn = _db.CreateConnection();
            conn.Open();
            using var trans = conn.BeginTransaction();

            string? clientUuid = null;
            int? resolvedBranchRestriction = null;
            try
            {
                int recordId = body.GetInt("id", null, 0);
                bool requestedByExplicitId = recordId > 0;
                int reportId = body.GetInt("report_id", "reportId", 0);
                int? branchId = body.GetIntOrNull("branch_id", "branchId");
                string? branchName = body.GetStringOrNull("branch_name", "branchName");
                int? shiftId = body.GetIntOrNull("shift_id", "shiftId");
                string? shiftName = body.GetStringOrNull("shift_name", "shiftName");
                int? reportVersionId = body.GetIntOrNull("report_version_id", "reportVersionId");
                string? dataJson = body.GetStringOrNull("data_json", "dataJson");
                string? title = body.GetStringOrNull("title");
                string? notes = body.GetStringOrNull("notes");
                clientUuid = body.GetStringOrNull("client_uuid", "clientUuid");
                int isCompliant = (body.GetBoolOrNull("is_compliant", "isCompliant") ?? (body.GetIntOrNull("is_compliant", "isCompliant") != 0)) ? 1 : 0;
                string createdAt = body.GetString("created_at", "createdAt", null, DateTime.UtcNow.ToString("o"));
                string status = body.GetString("status", null, null, "Draft");
                string approvalStatus = body.GetString("approval_status", "approvalStatus", null, status);

                var secCtx = await ApprovalSecurityHelper.GetUserSecurityContextAsync(conn, trans, userId, role, effectiveBranchId);
                if (!secCtx.IsActive)
                    return Result<int>.Fail("غير مصرح: حساب المستخدم موقوف أو غير نشط.");

                var caps = secCtx.Capabilities;
                resolvedBranchRestriction = secCtx.GetEffectiveBranchId(effectiveBranchId);
                if (resolvedBranchRestriction.HasValue)
                    branchId = resolvedBranchRestriction.Value;

                var creatorUser = await conn.QuerySingleOrDefaultAsync<dynamic>(
                    "SELECT full_name, job_title FROM Users WHERE id = @UserId", new { UserId = userId }, trans);
                string creatorName = (string?)creatorUser?.full_name
                    ?? body.GetStringOrNull("created_by", "createdBy")
                    ?? username;
                string creatorPosition = (string?)creatorUser?.job_title ?? role;

                var report = await conn.QuerySingleOrDefaultAsync<dynamic>(
                    "SELECT id, category_id, current_version_id, doc_number, code, approval_type FROM dr_reports WHERE id = @ReportId AND is_active = 1",
                    new { ReportId = reportId }, trans);

                if (report == null)
                    return Result<int>.Fail("لم يتم العثور على النموذج الديناميكي أو غير نشط.");

                reportVersionId ??= (int?)report.current_version_id;
                string approvalType = ((string?)report.approval_type ?? "two_level").Trim().ToLowerInvariant();

                // استخراج السنة من تاريخ إنشاء السجل لتسلسل سنوي مستقل
                string yearStr = DateTime.UtcNow.Year.ToString();
                if (!string.IsNullOrWhiteSpace(createdAt) && createdAt.Length >= 4)
                {
                    yearStr = createdAt.Substring(0, 4);
                }

                // تحديد البادئة الرسمية لكود التقرير (doc_number أو code أو كود افتراضي)
                string? repCodeOrDoc = (string?)report.code;
                if (string.IsNullOrWhiteSpace(repCodeOrDoc))
                {
                    repCodeOrDoc = (string?)report.doc_number;
                }
                if (string.IsNullOrWhiteSpace(repCodeOrDoc))
                {
                    repCodeOrDoc = $"SEL-RPT-{reportId}";
                }
                else
                {
                    repCodeOrDoc = repCodeOrDoc.Trim();
                }

                bool existsInDb = recordId > 0 &&
                    (await conn.ExecuteScalarAsync<int>("SELECT COUNT(1) FROM dr_records WHERE id = @recordId", new { recordId }, trans)) > 0;

                // منع التكرار (Idempotency): إذا تم إرسال client_uuid وكان موجوداً مسبقاً، نقوم بتحديث نفس السجل بدلاً من إنشاء مكرر
                if (!existsInDb && !string.IsNullOrWhiteSpace(clientUuid))
                {
                    var existingIdByUuid = await conn.QuerySingleOrDefaultAsync<int?>(
                        "SELECT id FROM dr_records WHERE client_uuid = @clientUuid",
                        new { clientUuid }, trans);
                    if (existingIdByUuid.HasValue && existingIdByUuid.Value > 0)
                    {
                        recordId = existingIdByUuid.Value;
                        existsInDb = true;
                    }
                }

                string? reportCategoryStr = Convert.ToString((object?)report.category_id);
                bool canFillTemplate = caps.CanFillDynamicReport(reportId, reportCategoryStr);
                bool canEditExisting = existsInDb && (secCtx.HasPermission("edit_reports") || caps.CanCorrectiveSubmit);
                if (!canFillTemplate && !canEditExisting)
                    return Result<int>.Fail("غير مصرح: لا يملك صلاحية تعبئة أو تعديل هذا النموذج الديناميكي.");

                string existingStatus = "Draft";
                bool isResubmission = false;
                if (existsInDb)
                {
                    var existingRow = await conn.QuerySingleOrDefaultAsync<dynamic>(
                        "SELECT id, branch_id, status, approval_status, client_uuid FROM dr_records WHERE id = @recordId",
                        new { recordId }, trans);

                    if (existingRow == null)
                        return Result<int>.Fail("لم يتم العثور على السجل.");

                    if (resolvedBranchRestriction.HasValue)
                    {
                        int recBranch = ApprovalSecurityHelper.ResolveRecordBranchId((object?)existingRow.branch_id);
                        if (recBranch != resolvedBranchRestriction.Value)
                            return Result<int>.Fail("غير مصرح لك بتعديل سجل تابع لمصنع آخر.");
                    }

                    existingStatus = (string?)existingRow.approval_status ?? (string?)existingRow.status ?? "Draft";
                    string? existingUuid = (string?)existingRow.client_uuid;

                    bool isEditable = existingStatus is "Draft" or "Rejected" or "Returned" or "Corrective_In_Progress";
                    if (!isEditable && !caps.IsAdmin)
                    {
                        if (!requestedByExplicitId && !string.IsNullOrWhiteSpace(clientUuid) &&
                            string.Equals(clientUuid, existingUuid, StringComparison.OrdinalIgnoreCase))
                        {
                            trans.Commit();
                            return Result<int>.Ok(recordId, "السجل محفوظ مسبقاً.");
                        }
                        return Result<int>.Fail($"لا يمكن تعديل بيانات التقرير في حالته الحالية ({existingStatus}).");
                    }
                }

                if (!caps.IsAdmin)
                {
                    if (!string.Equals(approvalStatus, "Draft", StringComparison.OrdinalIgnoreCase))
                    {
                        if (existsInDb && existingStatus == "Corrective_In_Progress" &&
                            (approvalStatus == "Corrective_In_Progress" || approvalStatus == "Pending_QM_Decision"))
                        {
                            status = approvalStatus;
                        }
                        else
                        {
                            approvalStatus = approvalType == "none"
                                ? "Approved"
                                : (approvalType is "three_level" or "three_level_qm" ? "Pending_QS" : "Pending_QM");
                            status = approvalStatus;
                        }
                    }
                    else
                    {
                        approvalStatus = "Draft";
                        status = "Draft";
                    }
                }

                string nowIso = DateTime.UtcNow.ToString("o");
                if (existsInDb)
                {
                    isResubmission = (existingStatus is "Rejected" or "Returned") &&
                                     (approvalStatus is "Pending_QS" or "Pending_QM" or "Approved");

                    await conn.ExecuteAsync(@"
                        UPDATE dr_records SET
                            report_id = @reportId,
                            branch_id = COALESCE(@branchId, branch_id),
                            branch_name = COALESCE(@branchName, branch_name),
                            shift_id = COALESCE(@shiftId, shift_id),
                            shift_name = COALESCE(@shiftName, shift_name),
                            report_version_id = COALESCE(@reportVersionId, report_version_id),
                            data_json = COALESCE(@dataJson, data_json),
                            title = COALESCE(@title, title),
                            notes = COALESCE(@notes, notes),
                            client_uuid = COALESCE(client_uuid, @clientUuid),
                            is_compliant = @isCompliant,
                            status = @status,
                            approval_status = @approvalStatus,
                            qs_approved_by = CASE WHEN @isResubmission = 1 THEN NULL ELSE qs_approved_by END,
                            qs_approved_at = CASE WHEN @isResubmission = 1 THEN NULL ELSE qs_approved_at END,
                            qm_approved_by = CASE WHEN @isResubmission = 1 THEN NULL ELSE qm_approved_by END,
                            qm_approved_at = CASE WHEN @isResubmission = 1 THEN NULL ELSE qm_approved_at END,
                            gm_approved_by = CASE WHEN @isResubmission = 1 THEN NULL ELSE gm_approved_by END,
                            gm_approved_at = CASE WHEN @isResubmission = 1 THEN NULL ELSE gm_approved_at END,
                            rejection_reason = CASE WHEN @isResubmission = 1 THEN NULL ELSE rejection_reason END,
                            rejected_by = CASE WHEN @isResubmission = 1 THEN NULL ELSE rejected_by END,
                            rejected_at = CASE WHEN @isResubmission = 1 THEN NULL ELSE rejected_at END,
                            rejection_category = CASE WHEN @isResubmission = 1 THEN NULL ELSE rejection_category END,
                            severity_level = CASE WHEN @isResubmission = 1 THEN NULL ELSE severity_level END,
                            rejection_notes = CASE WHEN @isResubmission = 1 THEN NULL ELSE rejection_notes END,
                            affected_products = CASE WHEN @isResubmission = 1 THEN NULL ELSE affected_products END,
                            immediate_action = CASE WHEN @isResubmission = 1 THEN NULL ELSE immediate_action END,
                            corrective_action = CASE WHEN @isResubmission = 1 THEN NULL ELSE corrective_action END,
                            corrective_owner = CASE WHEN @isResubmission = 1 THEN NULL ELSE corrective_owner END,
                            corrective_due_date = CASE WHEN @isResubmission = 1 THEN NULL ELSE corrective_due_date END,
                            gm_decision = CASE WHEN @isResubmission = 1 THEN NULL ELSE gm_decision END,
                            gm_decision_by = CASE WHEN @isResubmission = 1 THEN NULL ELSE gm_decision_by END,
                            gm_decision_at = CASE WHEN @isResubmission = 1 THEN NULL ELSE gm_decision_at END,
                            gm_decision_notes = CASE WHEN @isResubmission = 1 THEN NULL ELSE gm_decision_notes END,
                            created_by = CASE WHEN created_by = @username OR created_by IS NULL THEN @creatorName ELSE created_by END,
                            updated_at = @now
                        WHERE id = @recordId",
                        new { recordId, reportId, branchId, branchName, shiftId, shiftName, reportVersionId, dataJson, title, notes, clientUuid, isCompliant, status, approvalStatus, isResubmission = isResubmission ? 1 : 0, username, creatorName, now = nowIso }, trans);

                    await conn.ExecuteAsync("DELETE FROM dr_values WHERE record_id = @recordId", new { recordId }, trans);

                    if (isResubmission)
                    {
                        await ApprovalSecurityHelper.InsertApprovalHistoryAsync(
                            conn,
                            trans,
                            "DynamicReport",
                            recordId,
                            null,
                            "إعادة إرسال بعد التعديل",
                            "Resubmitted",
                            new ActorSignatureContext
                            {
                                UserId = userId,
                                ActorName = creatorName,
                                ActorPosition = creatorPosition
                            },
                            role,
                            nowIso,
                            "تم تعديل التقرير وإعادة إرساله للاعتماد",
                            existingStatus,
                            approvalStatus,
                            ApprovalSecurityHelper.ComputeSha256Hex(dataJson ?? string.Empty));
                    }
                }
                else
                {
                    // احتساب الرقم التسلسلي المستقل لهذا التقرير داخل نفس السنة بشكل ذري
                    int nextSerial = await conn.ExecuteScalarAsync<int>(@"
                        SELECT COALESCE(MAX(record_serial), 0) + 1 
                        FROM dr_records WITH (UPDLOCK, HOLDLOCK)
                        WHERE report_id = @reportId AND LEFT(created_at, 4) = @yearStr",
                        new { reportId, yearStr }, trans);

                    string recordCode = $"{repCodeOrDoc}-{yearStr}-{nextSerial.ToString().PadLeft(4, '0')}";

                    recordId = await conn.QuerySingleAsync<int>(@"
                        INSERT INTO dr_records (
                            report_id, branch_id, branch_name, shift_id, shift_name,
                            report_version_id, data_json, title, notes, client_uuid, is_compliant,
                            record_serial, record_code,
                            created_by, created_at, status, approval_status)
                        VALUES (
                            @reportId, @branchId, @branchName, @shiftId, @shiftName,
                            @reportVersionId, @dataJson, @title, @notes, @clientUuid, @isCompliant,
                            @nextSerial, @recordCode,
                            @createdBy, @createdAt, @status, @approvalStatus);
                        SELECT CAST(SCOPE_IDENTITY() AS INT);",
                        new { reportId, branchId, branchName, shiftId, shiftName, reportVersionId, dataJson, title, notes, clientUuid, isCompliant, nextSerial, recordCode, createdBy = creatorName, createdAt, status, approvalStatus }, trans);
                }

                if (body.TryGetProperty("values", out var valArr) && valArr.ValueKind == JsonValueKind.Array)
                {
                    var validFieldIds = (await conn.QueryAsync<int>(
                        "SELECT id FROM dr_fields WHERE report_id = @ReportId", new { ReportId = reportId }, trans)).ToHashSet();

                    foreach (var val in valArr.EnumerateArray())
                    {
                        int fieldId = val.GetInt("field_id", "fieldId", 0);
                        if (fieldId <= 0 || !validFieldIds.Contains(fieldId))
                            continue;

                        string? strVal = val.GetStringOrNull("string_value", "stringValue") ?? val.GetStringOrNull("value");
                        decimal? numVal = val.GetDecimalOrNull("numeric_value", "numericValue");
                        bool? boolVal = val.GetBoolOrNull("bool_value", "boolValue");
                        string? dateVal = val.GetStringOrNull("date_value", "dateValue");
                        string? jsonVal = val.GetStringOrNull("json_value", "jsonValue");

                        await conn.ExecuteAsync(@"
                            INSERT INTO dr_values (record_id, field_id, value, string_value, numeric_value, bool_value, date_value, json_value)
                            VALUES (@recordId, @fieldId, @strVal, @strVal, @numVal, @boolVal, @dateVal, @jsonVal)",
                            new { recordId, fieldId, strVal, numVal, boolVal, dateVal, jsonVal }, trans);
                    }
                }

                trans.Commit();

                try
                {
                    string auditAction = isResubmission ? "ResubmitRecord" : (existsInDb ? "UpdateRecord" : "CreateRecord");
                    await _audit.LogActionAsync(
                        "DynamicReportRecord",
                        recordId,
                        auditAction,
                        userId,
                        creatorName,
                        existsInDb ? JsonSerializer.Serialize(new { approval_status = existingStatus }) : null,
                        JsonSerializer.Serialize(new { report_id = reportId, status, approval_status = approvalStatus }));
                }
                catch { }

                return Result<int>.Ok(recordId, "تم حفظ السجل بنجاح.");
            }
            catch (Microsoft.Data.SqlClient.SqlException sqlEx) when (
                (sqlEx.Number == 2601 || sqlEx.Number == 2627) &&
                !string.IsNullOrWhiteSpace(clientUuid))
            {
                trans.Rollback();
                var existingByUuid = await conn.QuerySingleOrDefaultAsync<dynamic>(
                    "SELECT id, branch_id FROM dr_records WHERE client_uuid = @clientUuid",
                    new { clientUuid });
                if (existingByUuid != null)
                {
                    int existingId = Convert.ToInt32((object)existingByUuid.id);
                    if (resolvedBranchRestriction.HasValue)
                    {
                        int recBranch = ApprovalSecurityHelper.ResolveRecordBranchId((object?)existingByUuid.branch_id);
                        if (recBranch != resolvedBranchRestriction.Value)
                            return Result<int>.Fail("غير مصرح: معرّف السجل مسجل لمصنع آخر.");
                    }
                    return Result<int>.Ok(existingId, "تم حفظ السجل مسبقاً.");
                }
                return Result<int>.Fail($"حدث خطأ أثناء حفظ السجل: {sqlEx.Message}");
            }
            catch (Exception ex)
            {
                trans.Rollback();
                return Result<int>.Fail($"حدث خطأ أثناء حفظ السجل: {ex.Message}");
            }
        }

        public async Task<IEnumerable<dynamic>> GetWorkflowsAsync()
        {
            using var conn = _db.CreateConnection();
            var workflows = await conn.QueryAsync<dynamic>("SELECT * FROM report_workflows WHERE is_active = 1 ORDER BY id");
            var steps = await conn.QueryAsync<dynamic>("SELECT * FROM report_workflow_steps ORDER BY workflow_id, step_order");

            return workflows.Select(w => new
            {
                Id = w.id,
                Name = w.name,
                Code = w.code,
                Description = w.description,
                Steps = steps.Where(s => (int)s.workflow_id == (int)w.id).ToList()
            });
        }

        public async Task<IEnumerable<dynamic>> GetRecordApprovalsAsync(int recordId, int? effectiveBranchId = null)
        {
            using var conn = _db.CreateConnection();
            if (effectiveBranchId.HasValue && effectiveBranchId.Value > 0)
            {
                var recordBranch = await conn.QuerySingleOrDefaultAsync<int?>(
                    "SELECT branch_id FROM dr_records WHERE id = @RecordId",
                    new { RecordId = recordId });
                if (recordBranch.HasValue && recordBranch.Value > 0 && recordBranch.Value != effectiveBranchId.Value)
                {
                    return Enumerable.Empty<dynamic>();
                }
            }
            return await conn.QueryAsync<dynamic>(
                "SELECT * FROM report_approvals WHERE entity_type = 'DynamicReport' AND record_id = @RecordId ORDER BY id",
                new { RecordId = recordId });
        }

        public async Task<IEnumerable<dynamic>> GetPendingRecordsForRoleAsync(string roleStatus, int? branchId)
        {
            using var conn = _db.CreateConnection();
            string sql = @"
                SELECT r.id AS record_id, r.report_id, rep.name AS report_name, rep.category_id,
                       r.branch_id, r.created_at, COALESCE(u.full_name, r.created_by) AS created_by,
                       r.approval_status
                FROM dr_records r
                INNER JOIN dr_reports rep ON r.report_id = rep.id
                LEFT JOIN Users u ON r.created_by = u.username
                WHERE r.approval_status = @RoleStatus";

            if (branchId.HasValue && branchId.Value > 0)
            {
                if (branchId.Value == 1)
                    sql += " AND (r.branch_id = 1 OR r.branch_id IS NULL OR r.branch_id = 0)";
                else
                    sql += " AND r.branch_id = @BranchId";
            }
            sql += " ORDER BY r.id DESC";

            return await conn.QueryAsync<dynamic>(sql, new { RoleStatus = roleStatus, BranchId = branchId });
        }

        public async Task<IEnumerable<dynamic>> GetCorrectiveActionRecordsAsync(int? branchId)
        {
            using var conn = _db.CreateConnection();
            string sql = @"
                SELECT r.id AS record_id, r.report_id, rep.name AS report_name, rep.category_id,
                       r.branch_id, r.created_at, COALESCE(u.full_name, r.created_by) AS created_by,
                       r.approval_status, r.rejection_reason, r.rejected_by, r.rejected_at,
                       r.rejection_category, r.severity_level, r.rejection_notes,
                       r.affected_products, r.immediate_action,
                       r.corrective_action, r.corrective_owner, r.corrective_due_date,
                       r.gm_decision, r.gm_decision_by, r.gm_decision_at, r.gm_decision_notes
                FROM dr_records r
                INNER JOIN dr_reports rep ON r.report_id = rep.id
                LEFT JOIN Users u ON r.created_by = u.username
                WHERE r.approval_status IN ('Rejected', 'Corrective_In_Progress', 'Pending_QM_Decision', 'Pending_GM_Decision', 'Rejected_By_GM', 'Rejected_Final')";

            if (branchId.HasValue && branchId.Value > 0)
            {
                if (branchId.Value == 1)
                    sql += " AND (r.branch_id = 1 OR r.branch_id IS NULL OR r.branch_id = 0)";
                else
                    sql += " AND r.branch_id = @BranchId";
            }
            sql += " ORDER BY r.id DESC";

            return await conn.QueryAsync<dynamic>(sql, new { BranchId = branchId });
        }

        public async Task<Result<bool>> AddApprovalDecisionAsync(int id, int userId, string username, string role, JsonElement body, int? effectiveBranchId = null)
        {
            using var conn = _db.CreateConnection();
            conn.Open();
            using var trans = conn.BeginTransaction();

            try
            {
                var record = await conn.QuerySingleOrDefaultAsync<dynamic>(@"
                    SELECT r.id, r.report_id, r.branch_id, r.status, r.approval_status,
                           COALESCE(NULLIF(LTRIM(RTRIM(r.approval_status)), ''), NULLIF(LTRIM(RTRIM(r.status)), ''), 'Draft') AS effective_status,
                           r.report_version_id, r.rejection_count, r.data_json,
                           rep.workflow_id, rep.approval_type
                    FROM dr_records r
                    INNER JOIN dr_reports rep ON r.report_id = rep.id
                    WHERE r.id = @Id", new { Id = id }, trans);

                if (record == null)
                    return Result<bool>.Fail("لم يتم العثور على السجل.");

                if (effectiveBranchId.HasValue)
                {
                    int recBranch = ApprovalSecurityHelper.ResolveRecordBranchId((object?)record.branch_id);
                    if (recBranch != effectiveBranchId.Value)
                        return Result<bool>.Fail("غير مصرح لك باعتماد أو رفض تقارير تابعة لمصنع آخر.");
                }

                string rawAction = body.TryGetProperty("action", out var ac) ? (ac.GetString() ?? "Approved") : "Approved";
                string action = rawAction.ToLowerInvariant() switch
                {
                    "reject" or "rejected" => "Rejected",
                    "return" or "returned" => "Returned",
                    _ => "Approved"
                };
                string? comments = body.TryGetProperty("comments", out var cm) ? cm.GetString() : null;
                string? signatureHash = body.TryGetProperty("signature_hash", out var sh) ? sh.GetString() : null;
                string? signatureType = body.TryGetProperty("signature_type", out var st) ? st.GetString() : null;

                var workflowId = (int?)record.workflow_id;
                string approvalType = ((string?)record.approval_type)?.Trim().ToLowerInvariant() ?? "two_level";
                bool isSingleLevel = approvalType == "single_level" || approvalType == "three_level_qm" || approvalType == "none";

                string requestedAppStatus = body.TryGetProperty("approval_status", out var reqSt) ? (reqSt.GetString() ?? "") : "";
                string currentAppStatus = (string?)record.effective_status ?? "Draft";

                string? expectedStatus = body.GetStringOrNull("expected_current_status", "expectedCurrentStatus");
                if (!string.IsNullOrWhiteSpace(expectedStatus) &&
                    !string.Equals(expectedStatus.Trim(), currentAppStatus, StringComparison.OrdinalIgnoreCase))
                {
                    return Result<bool>.Fail($"تغيرت حالة التقرير من ({expectedStatus.Trim()}) إلى ({currentAppStatus}) من قبل مستخدم آخر، يرجى تحديث الصفحة.");
                }

                if (ApprovalSecurityHelper.IsTerminalStatus(currentAppStatus))
                    return Result<bool>.Fail($"لا يمكن تنفيذ أي إجراء لأن التقرير في حالة نهائية مغلقة ({currentAppStatus}).");

                string previousStatus = currentAppStatus;
                string newStatus;

                string? gmDecisionInput = body.GetStringOrNull("gm_decision", "gmDecision");
                string? rejectionReasonInput = body.GetStringOrNull("rejection_reason", "rejectionReason");
                string? gmDecisionNotesInput = body.GetStringOrNull("gm_decision_notes", "gmDecisionNotes");

                bool isCorrectiveRejection =
                    action != "Rejected" &&
                    currentAppStatus is "Pending_QS" or "Pending_QM" or "Pending_GM" or "Pending_QM_Decision" or "Pending_GM_Decision" &&
                    (requestedAppStatus is "Rejected" or "Corrective_In_Progress" or "Rejected_By_GM" or "Rejected_Final" ||
                     (requestedAppStatus == "Pending_GM_Decision" && string.Equals(gmDecisionInput, "Rejected", StringComparison.OrdinalIgnoreCase)));

                if (action == "Rejected" || isCorrectiveRejection || requestedAppStatus is "Rejected_By_GM" or "Rejected_Final" or "Rejected")
                {
                    action = "Rejected";
                    if (requestedAppStatus == "Corrective_In_Progress")
                    {
                        newStatus = "Corrective_In_Progress";
                    }
                    else if (requestedAppStatus == "Rejected_Final")
                    {
                        newStatus = "Rejected_Final";
                    }
                    else if (currentAppStatus == "Pending_GM_Decision" || requestedAppStatus == "Rejected_By_GM")
                    {
                        newStatus = "Rejected_By_GM";
                    }
                    else if (requestedAppStatus == "Pending_GM_Decision" && string.Equals(gmDecisionInput, "Rejected", StringComparison.OrdinalIgnoreCase))
                    {
                        newStatus = "Pending_GM_Decision";
                    }
                    else if (isSingleLevel && currentAppStatus == "Pending_QM_Decision")
                    {
                        newStatus = "Rejected_Final";
                    }
                    else
                    {
                        newStatus = "Rejected";
                    }
                }
                else if (action == "Returned")
                {
                    newStatus = "Returned";
                }
                else
                {
                    if (!string.IsNullOrEmpty(requestedAppStatus) && requestedAppStatus != "Rejected")
                    {
                        if (isSingleLevel && currentAppStatus == "Pending_QM" && requestedAppStatus == "Pending_GM")
                        {
                            newStatus = "Approved";
                        }
                        else if (isSingleLevel && currentAppStatus == "Pending_QM_Decision" && requestedAppStatus == "Pending_GM_Decision")
                        {
                            newStatus = "Closed";
                        }
                        else
                        {
                            newStatus = requestedAppStatus;
                        }
                    }
                    else if (isSingleLevel)
                    {
                        if (currentAppStatus == "Pending_QS")
                            newStatus = "Pending_QM";
                        else if (currentAppStatus == "Pending_QM_Decision")
                            newStatus = "Closed";
                        else
                            newStatus = "Approved";
                    }
                    else
                    {
                        newStatus = (role == "FactoryManager" || role == "GM" || role == "GeneralManager")
                            ? (currentAppStatus == "Pending_GM_Decision" ? "Closed" : "Approved")
                            : (role == "QualitySupervisor" || role == "QS" || currentAppStatus == "Pending_QS")
                                ? "Pending_QM"
                                : (currentAppStatus == "Pending_QM_Decision" ? "Pending_GM_Decision" : "Pending_GM");
                    }
                }

                if (action == "Rejected" &&
                    string.IsNullOrWhiteSpace(rejectionReasonInput) &&
                    string.IsNullOrWhiteSpace(comments) &&
                    string.IsNullOrWhiteSpace(gmDecisionNotesInput))
                {
                    return Result<bool>.Fail("يرجى كتابة سبب الرفض أو الملاحظات قبل المتابعة.");
                }

                if (!ApprovalSecurityHelper.IsValidTransition(currentAppStatus, newStatus, isSingleLevel))
                    return Result<bool>.Fail($"انتقال الحالة من ({currentAppStatus}) إلى ({newStatus}) غير مسموح به.");

                bool isSpecialistSubmittingCorrective =
                    (currentAppStatus is "Rejected" or "Corrective_In_Progress")
                    && (newStatus is "Pending_QM_Decision" or "Pending_GM_Decision" or "Corrective_In_Progress")
                    && action != "Rejected";

                var caps = await ApprovalSecurityHelper.GetRoleCapabilitiesAsync(conn, trans, role);
                if (!ApprovalSecurityHelper.CanActOnStage(caps, currentAppStatus, action, isSpecialistSubmittingCorrective))
                    return Result<bool>.Fail($"دور المستخدم ({role}) لا يملك صلاحية تنفيذ هذا الإجراء في المرحلة الحالية ({currentAppStatus}).");

                int currentStepOrder = ApprovalSecurityHelper.GetStepOrderForStatus(currentAppStatus, approvalType);
                int? stepId = null;

                if (workflowId.HasValue && !isSpecialistSubmittingCorrective &&
                    currentAppStatus is "Pending_QS" or "Pending_QM" or "Pending_GM" or "Pending_QM_Decision" or "Pending_GM_Decision")
                {
                    var step = await conn.QuerySingleOrDefaultAsync<dynamic>(@"
                        SELECT TOP 1 s.id, s.step_name, s.required_role, s.step_order
                        FROM report_workflow_steps s
                        WHERE s.workflow_id = @WorkflowId
                          AND s.step_order = @StepOrder
                        ORDER BY s.step_order",
                        new { WorkflowId = workflowId.Value, StepOrder = currentStepOrder }, trans);

                    if (step != null)
                    {
                        stepId = (int?)step.id;
                        if (!string.IsNullOrEmpty((string?)step.required_role))
                        {
                            var requiredRole = (string)step.required_role;
                            if (!ApprovalSecurityHelper.MatchesWorkflowStepRole(caps, requiredRole))
                                return Result<bool>.Fail($"دور المستخدم ({role}) لا يملك صلاحية الاعتماد في هذه الخطوة ({requiredRole}).");
                        }
                    }
                }

                string stepName = action switch
                {
                    "Approved" => isSpecialistSubmittingCorrective ? "رفع الإجراء التصحيحي" : "اعتماد",
                    "Rejected" => "رفض",
                    "Returned" => "إرجاع",
                    _ => "اعتماد"
                };

                var actorCtx = await ApprovalSecurityHelper.ResolveActorAndSignatureAsync(
                    conn, trans, userId, username, role, signatureHash, signatureType);
                string actorName = actorCtx.ActorName;
                string actorPosition = actorCtx.ActorPosition;

                string? recordDataJson = (string?)record.data_json;
                if (string.IsNullOrWhiteSpace(recordDataJson))
                {
                    var vals = await conn.QueryAsync<dynamic>(
                        "SELECT field_id, COALESCE(string_value, value) AS val FROM dr_values WHERE record_id = @RecordId ORDER BY field_id",
                        new { RecordId = id }, trans);
                    recordDataJson = JsonSerializer.Serialize(vals);
                }
                string documentHash = ApprovalSecurityHelper.ComputeSha256Hex(recordDataJson ?? string.Empty);

                string nowIso = DateTime.UtcNow.ToString("o");

                await ApprovalSecurityHelper.InsertApprovalHistoryAsync(
                    conn,
                    trans,
                    "DynamicReport",
                    id,
                    stepId,
                    stepName,
                    action,
                    actorCtx,
                    role,
                    nowIso,
                    comments,
                    previousStatus,
                    newStatus,
                    documentHash);

                bool isQsApprove = currentAppStatus == "Pending_QS" && action == "Approved" && newStatus != "Rejected" && newStatus != "Returned";
                string? qsApprovedBy = isQsApprove ? $"{actorName} ({actorPosition})" : null;
                string? qsApprovedAt = isQsApprove ? nowIso : null;

                bool isQmApprove = (currentAppStatus == "Pending_QM" || currentAppStatus == "Pending_QM_Decision")
                    && action == "Approved" && newStatus != "Rejected" && newStatus != "Returned" && newStatus != "Corrective_In_Progress";
                string? qmApprovedBy = isQmApprove ? $"{actorName} ({actorPosition})" : null;
                string? qmApprovedAt = isQmApprove ? nowIso : null;

                bool isGmApprove = !isSingleLevel &&
                    (currentAppStatus == "Pending_GM" || currentAppStatus == "Pending_GM_Decision") &&
                    action == "Approved" && (newStatus == "Approved" || newStatus == "Closed");
                string? gmApprovedBy = isGmApprove ? $"{actorName} ({actorPosition})" : null;
                string? gmApprovedAt = isGmApprove ? nowIso : null;

                string? correctiveAction = body.GetStringOrNull("corrective_action", "correctiveAction");
                string? correctiveOwner = body.GetStringOrNull("corrective_owner", "correctiveOwner");
                string? correctiveDueDate = body.GetStringOrNull("corrective_due_date", "correctiveDueDate");
                string? rejectionCategory = body.GetStringOrNull("rejection_category", "rejectionCategory");
                string? severityLevel = body.GetStringOrNull("severity_level", "severityLevel");
                string? rejectionNotes = body.GetStringOrNull("rejection_notes", "rejectionNotes");
                string? affectedProducts = body.GetStringOrNull("affected_products", "affectedProducts");
                string? immediateAction = body.GetStringOrNull("immediate_action", "immediateAction");

                string? rejectionReason = rejectionReasonInput ?? (action == "Rejected" ? comments : null);

                // أولوية الحساب في الخادم لبيانات الرافض والقرار النهائي وعداد الرفض
                bool isInitialRejection = action == "Rejected" && currentAppStatus != "Pending_QM_Decision" && currentAppStatus != "Pending_GM_Decision";
                string? rejectedBy = isInitialRejection
                    ? $"{actorName} ({actorPosition})"
                    : body.GetStringOrNull("rejected_by", "rejectedBy");
                string? rejectedAt = isInitialRejection
                    ? nowIso
                    : body.GetStringOrNull("rejected_at", "rejectedAt");

                bool isFinalDecisionStage = currentAppStatus == "Pending_GM_Decision"
                    || (currentAppStatus == "Pending_QM_Decision" && (isSingleLevel || action == "Rejected"))
                    || newStatus == "Closed"
                    || newStatus == "Rejected_By_GM"
                    || newStatus == "Rejected_Final";

                bool isFinalRejected = newStatus is "Rejected_By_GM" or "Rejected_Final" || (newStatus == "Pending_GM_Decision" && action == "Rejected");
                string? gmDecision = isFinalDecisionStage
                    ? (isFinalRejected ? "Rejected" : "Approved")
                    : gmDecisionInput;
                string? gmDecisionBy = isFinalDecisionStage
                    ? $"{actorName} ({actorPosition})"
                    : body.GetStringOrNull("gm_decision_by", "gmDecisionBy");
                string? gmDecisionAt = isFinalDecisionStage
                    ? nowIso
                    : body.GetStringOrNull("gm_decision_at", "gmDecisionAt");
                string? gmDecisionNotes = isFinalDecisionStage
                    ? (gmDecisionNotesInput ?? comments)
                    : gmDecisionNotesInput;

                int dbRejectionCount = (int?)record.rejection_count ?? 0;
                int? rejectionCount = null;
                if (action == "Rejected")
                {
                    if (newStatus is "Pending_GM_Decision" or "Rejected_By_GM" or "Rejected_Final")
                    {
                        if (currentAppStatus == "Pending_GM_Decision")
                            rejectionCount = dbRejectionCount < 2 ? 2 : dbRejectionCount;
                        else
                            rejectionCount = dbRejectionCount < 1 ? 2 : dbRejectionCount + 1;
                    }
                    else
                    {
                        rejectionCount = dbRejectionCount + 1;
                    }
                }

                int rowsAffected = await conn.ExecuteAsync(@"
                    UPDATE dr_records SET
                        status = @newStatus,
                        approval_status = @newStatus,
                        rejection_count = COALESCE(@rejectionCount, rejection_count),
                        corrective_action = COALESCE(@correctiveAction, corrective_action),
                        corrective_owner = COALESCE(@correctiveOwner, corrective_owner),
                        corrective_due_date = COALESCE(@correctiveDueDate, corrective_due_date),
                        rejection_reason = COALESCE(@rejectionReason, rejection_reason),
                        rejected_by = COALESCE(@rejectedBy, rejected_by),
                        rejected_at = COALESCE(@rejectedAt, rejected_at),
                        rejection_category = COALESCE(@rejectionCategory, rejection_category),
                        severity_level = COALESCE(@severityLevel, severity_level),
                        rejection_notes = COALESCE(@rejectionNotes, rejection_notes),
                        affected_products = COALESCE(@affectedProducts, affected_products),
                        immediate_action = COALESCE(@immediateAction, immediate_action),
                        gm_decision = COALESCE(@gmDecision, gm_decision),
                        gm_decision_by = COALESCE(@gmDecisionBy, gm_decision_by),
                        gm_decision_at = COALESCE(@gmDecisionAt, gm_decision_at),
                        gm_decision_notes = COALESCE(@gmDecisionNotes, gm_decision_notes),
                        qs_approved_by = COALESCE(@qsApprovedBy, qs_approved_by),
                        qs_approved_at = COALESCE(@qsApprovedAt, qs_approved_at),
                        qm_approved_by = COALESCE(@qmApprovedBy, qm_approved_by),
                        qm_approved_at = COALESCE(@qmApprovedAt, qm_approved_at),
                        gm_approved_by = COALESCE(@gmApprovedBy, gm_approved_by),
                        gm_approved_at = COALESCE(@gmApprovedAt, gm_approved_at),
                        updated_at = @actedAt
                    WHERE id = @Id
                      AND COALESCE(NULLIF(LTRIM(RTRIM(approval_status)), ''), NULLIF(LTRIM(RTRIM(status)), ''), 'Draft') = @previousStatus",
                    new
                    {
                        Id = id,
                        previousStatus,
                        newStatus,
                        correctiveAction,
                        correctiveOwner,
                        correctiveDueDate,
                        rejectionReason,
                        rejectedBy,
                        rejectedAt,
                        rejectionCategory,
                        severityLevel,
                        rejectionNotes,
                        affectedProducts,
                        immediateAction,
                        gmDecision,
                        gmDecisionBy,
                        gmDecisionAt,
                        gmDecisionNotes,
                        qsApprovedBy,
                        qsApprovedAt,
                        qmApprovedBy,
                        qmApprovedAt,
                        gmApprovedBy,
                        gmApprovedAt,
                        rejectionCount,
                        actedAt = nowIso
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
                        "DynamicReportApproval",
                        id,
                        action,
                        userId,
                        actorName,
                        JsonSerializer.Serialize(new { approval_status = previousStatus }),
                        JsonSerializer.Serialize(new { approval_status = newStatus, comments, stepName }));
                }
                catch { }

                return Result<bool>.Ok(true, "تم تسجيل قرار الاعتماد بنجاح.");
            }
            catch (Exception ex)
            {
                trans.Rollback();
                return Result<bool>.Fail($"حدث خطأ: {ex.Message}");
            }
        }

        public async Task<Result<bool>> DeleteTemplateAsync(int id, int userId = 0, string username = "", string role = "")
        {
            using var conn = _db.CreateConnection();
            conn.Open();
            using var trans = conn.BeginTransaction();
            try
            {
                var secCtx = await ApprovalSecurityHelper.GetUserSecurityContextAsync(conn, trans, userId, role);
                if (!secCtx.IsActive)
                    return Result<bool>.Fail("غير مصرح: الحساب غير نشط أو غير موجود.");

                var caps = secCtx.Capabilities;
                if (!caps.IsAdmin && !caps.IsGeneralManager && !caps.IsQualityManager && !caps.CanDesignReports && !secCtx.HasPermission("design_dynamic_reports"))
                    return Result<bool>.Fail("غير مصرح لك بحذف قوالب التقارير.");

                var report = await conn.QuerySingleOrDefaultAsync<dynamic>(
                    "SELECT id, name FROM dr_reports WHERE id = @Id", new { Id = id }, trans);

                if (report == null)
                    return Result<bool>.Fail("لم يتم العثور على التقرير.");

                var recordCount = await conn.ExecuteScalarAsync<int>(
                    "SELECT COUNT(1) FROM dr_records WHERE report_id = @Id",
                    new { Id = id }, trans);

                if (recordCount > 0)
                {
                    await conn.ExecuteAsync(
                        "UPDATE dr_reports SET is_active = 0 WHERE id = @Id",
                        new { Id = id }, trans);

                    trans.Commit();

                    try
                    {
                        await _audit.LogActionAsync(
                            "DynamicReportTemplate",
                            id,
                            "ArchiveTemplate",
                            userId,
                            username,
                            JsonSerializer.Serialize(new { name = (string?)report.name, record_count = recordCount }),
                            JsonSerializer.Serialize(new { is_active = 0 }));
                    }
                    catch { }

                    return Result<bool>.Ok(true, "تم تعطيل/أرشفة التقرير مع الحفاظ على كافة السجلات التاريخية.");
                }

                // 1. Delete values for all records belonging to this report
                await conn.ExecuteAsync(@"
                    DELETE FROM dr_values 
                    WHERE record_id IN (SELECT id FROM dr_records WHERE report_id = @Id)",
                    new { Id = id }, trans);

                // 2. Delete approvals for all records belonging to this report
                await conn.ExecuteAsync(@"
                    DELETE FROM report_approvals 
                    WHERE entity_type = 'DynamicReport'
                      AND record_id IN (SELECT id FROM dr_records WHERE report_id = @Id)",
                    new { Id = id }, trans);

                // 3. Delete records belonging to this report
                await conn.ExecuteAsync(@"
                    DELETE FROM dr_records WHERE report_id = @Id",
                    new { Id = id }, trans);

                // 4. Delete any remaining values referencing fields of this report
                await conn.ExecuteAsync(@"
                    DELETE FROM dr_values 
                    WHERE field_id IN (SELECT id FROM dr_fields WHERE report_id = @Id)",
                    new { Id = id }, trans);

                // 5. Delete fields belonging to this report
                await conn.ExecuteAsync(@"
                    DELETE FROM dr_fields WHERE report_id = @Id",
                    new { Id = id }, trans);

                // 6. Delete sections belonging to this report
                await conn.ExecuteAsync(@"
                    DELETE FROM dr_sections WHERE report_id = @Id",
                    new { Id = id }, trans);

                // 7. Break circular foreign key between dr_reports and dr_report_versions
                await conn.ExecuteAsync(@"
                    UPDATE dr_reports SET current_version_id = NULL WHERE id = @Id",
                    new { Id = id }, trans);

                // 8. Delete report versions
                await conn.ExecuteAsync(@"
                    DELETE FROM dr_report_versions WHERE report_id = @Id",
                    new { Id = id }, trans);

                // 9. Delete the report itself
                await conn.ExecuteAsync(@"
                    DELETE FROM dr_reports WHERE id = @Id",
                    new { Id = id }, trans);

                trans.Commit();

                try
                {
                    await _audit.LogActionAsync("DynamicReportTemplate", id, "DeleteTemplate", userId, username, JsonSerializer.Serialize(new { name = (string?)report.name }), null);
                }
                catch { }

                return Result<bool>.Ok(true, "تم حذف التقرير وكافة بياناته وسجلاته بنجاح.");
            }
            catch (Exception ex)
            {
                trans.Rollback();
                return Result<bool>.Fail($"حدث خطأ أثناء حذف التقرير: {ex.Message}");
            }
        }

        public async Task<Result<bool>> DeleteRecordAsync(int id, int userId = 0, string username = "", string role = "", int? effectiveBranchId = null)
        {
            using var conn = _db.CreateConnection();
            conn.Open();
            using var trans = conn.BeginTransaction();
            try
            {
                var secCtx = await ApprovalSecurityHelper.GetUserSecurityContextAsync(conn, trans, userId, role, effectiveBranchId);
                if (!secCtx.IsActive)
                    return Result<bool>.Fail("غير مصرح: الحساب غير نشط أو غير موجود.");

                var record = await conn.QuerySingleOrDefaultAsync<dynamic>(
                    "SELECT id, branch_id, approval_status, status, created_by FROM dr_records WHERE id = @Id", new { Id = id }, trans);

                if (record == null)
                    return Result<bool>.Fail("لم يتم العثور على السجل.");

                var caps = secCtx.Capabilities;
                int? resolvedBranchRestriction = secCtx.GetEffectiveBranchId(effectiveBranchId);
                if (resolvedBranchRestriction.HasValue)
                {
                    int recBranch = ApprovalSecurityHelper.ResolveRecordBranchId((object?)record.branch_id);
                    if (recBranch != resolvedBranchRestriction.Value)
                        return Result<bool>.Fail("غير مصرح لك بحذف سجل تابع لمصنع آخر.");
                }

                string existingStatus = (string?)record.approval_status ?? (string?)record.status ?? "Draft";
                if (!caps.IsAdmin && !caps.IsGeneralManager)
                {
                    var userObj = await conn.QuerySingleOrDefaultAsync<dynamic>(
                        "SELECT full_name FROM Users WHERE id = @UserId", new { UserId = userId }, trans);
                    string fullName = (string?)userObj?.full_name ?? username;
                    string createdBy = (string?)record.created_by ?? string.Empty;

                    bool isCreator = string.Equals(createdBy, username, StringComparison.OrdinalIgnoreCase) ||
                                     string.Equals(createdBy, fullName, StringComparison.OrdinalIgnoreCase);

                    if (existingStatus != "Draft" || !isCreator)
                        return Result<bool>.Fail("غير مصرح لك بحذف هذا السجل أو تم إرساله للاعتماد بالفعل.");
                }

                // 1. Delete values for this record
                await conn.ExecuteAsync(@"
                    DELETE FROM dr_values WHERE record_id = @Id",
                    new { Id = id }, trans);

                // 2. Delete approvals for this record
                await conn.ExecuteAsync(@"
                    DELETE FROM report_approvals WHERE entity_type = 'DynamicReport' AND record_id = @Id",
                    new { Id = id }, trans);

                // 3. Delete the record itself
                await conn.ExecuteAsync(@"
                    DELETE FROM dr_records WHERE id = @Id",
                    new { Id = id }, trans);

                trans.Commit();

                try
                {
                    await _audit.LogActionAsync("DynamicReportRecord", id, "DeleteRecord", userId, username, JsonSerializer.Serialize(new { approval_status = existingStatus }), null);
                }
                catch { }

                return Result<bool>.Ok(true, "تم حذف سجل التقرير بنجاح.");
            }
            catch (Exception ex)
            {
                trans.Rollback();
                return Result<bool>.Fail($"حدث خطأ أثناء حذف السجل: {ex.Message}");
            }
        }

        public async Task<Result<bool>> UpdateTemplateAsync(int id, JsonElement body, int userId = 0, string username = "", string role = "")
        {
            using var conn = _db.CreateConnection();
            try
            {
                var secCtx = await ApprovalSecurityHelper.GetUserSecurityContextAsync(conn, null, userId, role);
                if (!secCtx.IsActive)
                    return Result<bool>.Fail("غير مصرح: الحساب غير نشط أو غير موجود.");
                if (!secCtx.HasPermission("design_dynamic_reports") && !secCtx.Capabilities.CanDesignReports)
                    return Result<bool>.Fail("غير مصرح لك بتعديل قوالب التقارير.");

                var report = await conn.QuerySingleOrDefaultAsync<dynamic>(
                    "SELECT id FROM dr_reports WHERE id = @Id", new { Id = id });

                if (report == null)
                    return Result<bool>.Fail("لم يتم العثور على التقرير.");

                bool? isActive = body.GetBoolOrNull("is_active", "isActive");
                string? name = body.GetStringOrNull("name");
                string? description = body.GetStringOrNull("description");
                string? icon = body.GetStringOrNull("icon");
                string? orientation = body.GetStringOrNull("orientation");
                string? approvalType = body.GetStringOrNull("approval_type", "approvalType");
                string? docNumber = body.GetStringOrNull("doc_number", "docNumber");
                string? versionNumber = body.GetStringOrNull("version_number", "versionNumber");
                string? issueDate = body.GetStringOrNull("issue_date", "issueDate");
                string? headerConfigJson = body.GetStringOrNull("header_config_json", "headerConfigJson");
                int? sortOrder = body.GetIntOrNull("sort_order", "sortOrder");
                int? rawCatId = body.GetIntOrNull("category_id", "categoryId");
                int? categoryId = (rawCatId.HasValue && rawCatId.Value > 0) ? rawCatId : null;
                int? rawWfId = body.GetIntOrNull("workflow_id", "workflowId");
                int? workflowId = (rawWfId.HasValue && rawWfId.Value > 0)
                    ? rawWfId
                    : (!string.IsNullOrWhiteSpace(approvalType) ? ApprovalSecurityHelper.ResolveWorkflowIdForApprovalType(approvalType) : null);
                bool clearWorkflow = string.Equals(approvalType?.Trim(), "none", StringComparison.OrdinalIgnoreCase);

                await conn.ExecuteAsync(@"
                    UPDATE dr_reports SET
                        is_active = COALESCE(@isActive, is_active),
                        name = COALESCE(@name, name),
                        description = COALESCE(@description, description),
                        icon = COALESCE(@icon, icon),
                        sort_order = COALESCE(@sortOrder, sort_order),
                        category_id = COALESCE(@categoryId, category_id),
                        workflow_id = CASE WHEN @clearWorkflow = 1 THEN NULL ELSE COALESCE(@workflowId, workflow_id) END,
                        orientation = COALESCE(@orientation, orientation),
                        approval_type = COALESCE(@approvalType, approval_type),
                        doc_number = COALESCE(@docNumber, doc_number),
                        version_number = COALESCE(@versionNumber, version_number),
                        issue_date = COALESCE(@issueDate, issue_date),
                        header_config_json = COALESCE(@headerConfigJson, header_config_json),
                        updated_at = @now
                    WHERE id = @Id",
                    new
                    {
                        Id = id,
                        isActive,
                        name,
                        description,
                        icon,
                        sortOrder,
                        categoryId,
                        workflowId,
                        clearWorkflow = clearWorkflow ? 1 : 0,
                        orientation,
                        approvalType,
                        docNumber,
                        versionNumber,
                        issueDate,
                        headerConfigJson,
                        now = DateTime.UtcNow.ToString("o")
                    });

                return Result<bool>.Ok(true, "تم تحديث التقرير بنجاح.");
            }
            catch (Exception ex)
            {
                return Result<bool>.Fail($"حدث خطأ أثناء تحديث التقرير: {ex.Message}");
            }
        }

        public async Task<Result<int>> SaveTemplateAsync(JsonElement body, int userId = 0, string username = "", string role = "")
        {
            using var conn = _db.CreateConnection();
            conn.Open();
            using var trans = conn.BeginTransaction();
            try
            {
                var secCtx = await ApprovalSecurityHelper.GetUserSecurityContextAsync(conn, trans, userId, role);
                if (!secCtx.IsActive)
                    return Result<int>.Fail("غير مصرح: الحساب غير نشط أو غير موجود.");
                if (!secCtx.HasPermission("design_dynamic_reports") && !secCtx.Capabilities.CanDesignReports)
                    return Result<int>.Fail("غير مصرح لك بإنشاء قوالب التقارير.");
                int reportId = body.GetInt("id", null, 0);
                bool isNewReport = reportId <= 0;
                int? rawCatId = body.GetIntOrNull("category_id", "categoryId");
                int? categoryId = (rawCatId.HasValue && rawCatId.Value > 0) ? rawCatId : null;
                string name = body.GetString("name", null, null, "تقرير جديد");
                string? description = body.GetStringOrNull("description");
                string? icon = body.GetStringOrNull("icon");
                int sortOrder = body.GetInt("sort_order", "sortOrder", 0);
                bool isActive = body.GetBool("is_active", "isActive", true);
                string approvalType = body.GetString("approval_type", "approvalType", null, "two_level");
                string orientation = body.GetString("orientation", null, null, "portrait");
                string? docNumber = body.GetStringOrNull("doc_number", "docNumber");
                string? versionNumber = body.GetStringOrNull("version_number", "versionNumber");
                string? issueDate = body.GetStringOrNull("issue_date", "issueDate");
                string? headerConfigJson = body.GetStringOrNull("header_config_json", "headerConfigJson");
                int? rawWfId = body.GetIntOrNull("workflow_id", "workflowId");
                int? workflowId = (rawWfId.HasValue && rawWfId.Value > 0)
                    ? rawWfId
                    : ApprovalSecurityHelper.ResolveWorkflowIdForApprovalType(approvalType);
                string now = DateTime.UtcNow.ToString("o");

                if (reportId > 0)
                {
                    await conn.ExecuteAsync(@"
                        UPDATE dr_reports SET
                            category_id = @categoryId,
                            name = @name,
                            description = @description,
                            icon = @icon,
                            sort_order = @sortOrder,
                            is_active = @isActive,
                            approval_type = @approvalType,
                            orientation = @orientation,
                            doc_number = @docNumber,
                            version_number = @versionNumber,
                            issue_date = @issueDate,
                            header_config_json = @headerConfigJson,
                            workflow_id = @workflowId,
                            updated_at = @now
                        WHERE id = @reportId",
                        new { reportId, categoryId, name, description, icon, sortOrder, isActive, approvalType, orientation, docNumber, versionNumber, issueDate, headerConfigJson, workflowId, now }, trans);
                }
                else
                {
                    reportId = await conn.QuerySingleAsync<int>(@"
                        INSERT INTO dr_reports (
                            category_id, name, description, icon, sort_order, is_active,
                            approval_type, orientation, doc_number, version_number, issue_date, header_config_json, workflow_id,
                            created_at, updated_at
                        ) VALUES (
                            @categoryId, @name, @description, @icon, @sortOrder, @isActive,
                            @approvalType, @orientation, @docNumber, @versionNumber, @issueDate, @headerConfigJson, @workflowId,
                            @now, @now
                        );
                        SELECT CAST(SCOPE_IDENTITY() AS INT);",
                        new { categoryId, name, description, icon, sortOrder, isActive, approvalType, orientation, docNumber, versionNumber, issueDate, headerConfigJson, workflowId, now }, trans);
                }

                if (body.TryGetProperty("sections", out var secArr) && secArr.ValueKind == JsonValueKind.Array)
                {
                    var existingSectionIds = (await conn.QueryAsync<int>(
                        "SELECT id FROM dr_sections WHERE report_id = @reportId", new { reportId }, trans)).ToHashSet();
                    var existingFields = (await conn.QueryAsync<(int Id, string? FieldKey)>(
                        "SELECT id AS Id, field_key AS FieldKey FROM dr_fields WHERE report_id = @reportId", new { reportId }, trans)).ToList();
                    var existingFieldIds = existingFields.Select(f => f.Id).ToHashSet();
                    var existingFieldByKey = existingFields
                        .Where(f => !string.IsNullOrWhiteSpace(f.FieldKey))
                        .GroupBy(f => f.FieldKey!, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(g => g.Key, g => g.First().Id, StringComparer.OrdinalIgnoreCase);

                    var processedSectionIds = new HashSet<int>();
                    var processedFieldIds = new HashSet<int>();

                    int secSort = 1;
                    foreach (var sec in secArr.EnumerateArray())
                    {
                        int rawSecId = sec.GetInt("id", null, 0);
                        string title = sec.GetString("title", null, null, "قسم");
                        string? secDesc = sec.GetStringOrNull("description");
                        bool isCollapsible = sec.GetBool("is_collapsible", "isCollapsible", false);

                        int sectionId;
                        if (rawSecId > 0 && existingSectionIds.Contains(rawSecId))
                        {
                            sectionId = rawSecId;
                            await conn.ExecuteAsync(@"
                                UPDATE dr_sections SET
                                    title = @title,
                                    description = @secDesc,
                                    sort_order = @secSort,
                                    is_collapsible = @isCollapsible,
                                    updated_at = @now
                                WHERE id = @sectionId AND report_id = @reportId",
                                new { sectionId, reportId, title, secDesc, secSort, isCollapsible, now }, trans);
                        }
                        else
                        {
                            sectionId = await conn.QuerySingleAsync<int>(@"
                                INSERT INTO dr_sections (report_id, title, description, sort_order, is_collapsible, created_at, updated_at)
                                VALUES (@reportId, @title, @secDesc, @secSort, @isCollapsible, @now, @now);
                                SELECT CAST(SCOPE_IDENTITY() AS INT);",
                                new { reportId, title, secDesc, secSort, isCollapsible, now }, trans);
                        }

                        processedSectionIds.Add(sectionId);
                        secSort++;

                        if (sec.TryGetProperty("fields", out var fieldsArr) && fieldsArr.ValueKind == JsonValueKind.Array)
                        {
                            int fldSort = 1;
                            foreach (var fld in fieldsArr.EnumerateArray())
                            {
                                int rawFldId = fld.GetInt("id", null, 0);
                                string fieldKey = fld.GetString("field_key", "fieldKey", null, $"f_{sectionId}_{fldSort}");
                                string label = fld.GetString("label", null, null, "حقل");
                                string? hint = fld.GetStringOrNull("hint");
                                string fieldType = fld.GetString("field_type", "fieldType", null, "Text");
                                bool isRequired = fld.GetBool("is_required", "isRequired", false);
                                string? defaultValue = fld.GetStringOrNull("default_value", "defaultValue");
                                string? optionsJson = fld.GetStringOrNull("options_json", "optionsJson");
                                string? validationJson = fld.GetStringOrNull("validation_json", "validationJson");
                                decimal? minValue = fld.GetDecimalOrNull("min_value", "minValue");
                                decimal? maxValue = fld.GetDecimalOrNull("max_value", "maxValue");
                                string? unit = fld.GetStringOrNull("unit");
                                bool isVisible = fld.GetBool("is_visible", "isVisible", true);
                                int? parameterId = fld.GetIntOrNull("parameter_id", "parameterId");
                                int? standardId = fld.GetIntOrNull("standard_id", "standardId");

                                int matchedFieldId = 0;
                                if (rawFldId > 0 && existingFieldIds.Contains(rawFldId))
                                {
                                    matchedFieldId = rawFldId;
                                }
                                else if (!string.IsNullOrWhiteSpace(fieldKey) &&
                                         existingFieldByKey.TryGetValue(fieldKey, out int byKeyId) &&
                                         !processedFieldIds.Contains(byKeyId))
                                {
                                    matchedFieldId = byKeyId;
                                }

                                int fieldId;
                                if (matchedFieldId > 0)
                                {
                                    fieldId = matchedFieldId;
                                    await conn.ExecuteAsync(@"
                                        UPDATE dr_fields SET
                                            section_id = @sectionId,
                                            field_key = @fieldKey,
                                            label = @label,
                                            hint = @hint,
                                            field_type = @fieldType,
                                            is_required = @isRequired,
                                            sort_order = @fldSort,
                                            default_value = @defaultValue,
                                            options_json = @optionsJson,
                                            validation_json = @validationJson,
                                            min_value = @minValue,
                                            max_value = @maxValue,
                                            unit = @unit,
                                            is_visible = @isVisible,
                                            parameter_id = @parameterId,
                                            standard_id = @standardId,
                                            updated_at = @now
                                        WHERE id = @fieldId AND report_id = @reportId",
                                        new { fieldId, reportId, sectionId, fieldKey, label, hint, fieldType, isRequired, fldSort, defaultValue, optionsJson, validationJson, minValue, maxValue, unit, isVisible, parameterId, standardId, now }, trans);
                                }
                                else
                                {
                                    fieldId = await conn.QuerySingleAsync<int>(@"
                                        INSERT INTO dr_fields (
                                            report_id, section_id, field_key, label, hint, field_type,
                                            is_required, sort_order, default_value, options_json,
                                            validation_json,
                                            min_value, max_value, unit, is_visible, parameter_id, standard_id,
                                            created_at, updated_at
                                        ) VALUES (
                                            @reportId, @sectionId, @fieldKey, @label, @hint, @fieldType,
                                            @isRequired, @fldSort, @defaultValue, @optionsJson,
                                            @validationJson,
                                            @minValue, @maxValue, @unit, @isVisible, @parameterId, @standardId,
                                            @now, @now
                                        );
                                        SELECT CAST(SCOPE_IDENTITY() AS INT);",
                                        new { reportId, sectionId, fieldKey, label, hint, fieldType, isRequired, fldSort, defaultValue, optionsJson, validationJson, minValue, maxValue, unit, isVisible, parameterId, standardId, now }, trans);
                                }

                                processedFieldIds.Add(fieldId);
                                fldSort++;
                            }
                        }
                    }

                    // Delete removed fields that are NOT referenced by any dr_values
                    var removedFieldIds = existingFieldIds.Except(processedFieldIds).ToList();
                    if (removedFieldIds.Any())
                    {
                        await conn.ExecuteAsync(@"
                            DELETE FROM dr_fields 
                            WHERE id IN @removedFieldIds 
                              AND id NOT IN (SELECT DISTINCT field_id FROM dr_values WHERE field_id IS NOT NULL)",
                            new { removedFieldIds }, trans);

                        // Mark any un-deletable removed fields as hidden
                        await conn.ExecuteAsync(@"
                            UPDATE dr_fields 
                            SET is_visible = 0, updated_at = @now 
                            WHERE id IN @removedFieldIds",
                            new { removedFieldIds, now }, trans);
                    }

                    // Delete removed sections that no longer contain any fields
                    var removedSectionIds = existingSectionIds.Except(processedSectionIds).ToList();
                    if (removedSectionIds.Any())
                    {
                        await conn.ExecuteAsync(@"
                            DELETE FROM dr_sections 
                            WHERE id IN @removedSectionIds 
                              AND id NOT IN (SELECT DISTINCT section_id FROM dr_fields WHERE section_id IS NOT NULL)",
                            new { removedSectionIds }, trans);
                    }
                }

                // منح صلاحيات التقرير الجديد تلقائياً للأدوار المخولة في جدول CustomRoles
                if (isNewReport && reportId > 0)
                {
                    try
                    {
                        var roles = (await conn.QueryAsync<(int Id, string? Code, string? PermissionsJson)>(
                            "SELECT id AS Id, code AS Code, permissions_json AS PermissionsJson FROM CustomRoles",
                            transaction: trans)).ToList();

                        foreach (var customRole in roles)
                        {
                            var perms = new List<string>();
                            if (!string.IsNullOrWhiteSpace(customRole.PermissionsJson))
                            {
                                try
                                {
                                    perms = JsonSerializer.Deserialize<List<string>>(customRole.PermissionsJson) ?? new List<string>();
                                }
                                catch { }
                            }

                            var codeLower = (customRole.Code ?? "").Trim().ToLowerInvariant();
                            bool isAdminOrManager = codeLower == "admin" ||
                                                    codeLower == "qualitymanager" ||
                                                    codeLower == "factorymanager" ||
                                                    codeLower == "generalmanager" ||
                                                    codeLower == "qualitysupervisor";
                            bool hasDynamicPerm = perms.Contains("design_dynamic_reports") ||
                                                  perms.Contains("fill_dynamic_reports") ||
                                                  perms.Contains("fill_quality_dynamic_reports") ||
                                                  perms.Contains("fill_food_safety_dynamic_reports") ||
                                                  perms.Contains("view_reports");

                            if (isAdminOrManager || hasDynamicPerm)
                            {
                                string[] newPerms = new[]
                                {
                                    $"enabled_dyn_rpt_{reportId}",
                                    $"view_dyn_rpt_{reportId}",
                                    $"fill_dyn_rpt_{reportId}",
                                    $"print_dyn_rpt_{reportId}"
                                };
                                bool changed = false;
                                foreach (var np in newPerms)
                                {
                                    if (!perms.Contains(np))
                                    {
                                        perms.Add(np);
                                        changed = true;
                                    }
                                }
                                if (changed)
                                {
                                    string updatedJson = JsonSerializer.Serialize(perms);
                                    await conn.ExecuteAsync(
                                        "UPDATE CustomRoles SET permissions_json = @PermissionsJson WHERE id = @RoleId",
                                        new { PermissionsJson = updatedJson, RoleId = customRole.Id }, trans);
                                }
                            }
                        }
                    }
                    catch { }
                }

                trans.Commit();
                return Result<int>.Ok(reportId, "تم حفظ قالب التقرير بنجاح.");
            }
            catch (Exception ex)
            {
                trans.Rollback();
                return Result<int>.Fail($"حدث خطأ أثناء حفظ القالب: {ex.Message}");
            }
        }
    }
}
