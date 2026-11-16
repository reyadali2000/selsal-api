-- ==============================================================================
-- 03_sync_and_approval_upgrade.sql
-- Script: Synchronize Local & Docker DB schemas + Upgrade Approval Workflows
-- Safe to run multiple times (Idempotent) on both Docker & Local SQL Server.
-- ==============================================================================

SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET NOCOUNT ON;
GO

PRINT '>> Starting schema synchronization and approval upgrade...';
GO

-- 1. Ensure dr_records columns exist
IF COL_LENGTH('dbo.dr_records', 'client_uuid') IS NULL
BEGIN
    ALTER TABLE dbo.dr_records ADD client_uuid NVARCHAR(64) NULL;
    PRINT 'Added dr_records.client_uuid';
END
GO

IF COL_LENGTH('dbo.dr_records', 'rejection_count') IS NULL
BEGIN
    ALTER TABLE dbo.dr_records ADD rejection_count INT NOT NULL CONSTRAINT DF_dr_records_rejection_count DEFAULT 0;
    PRINT 'Added dr_records.rejection_count';
END
GO

IF COL_LENGTH('dbo.dr_records', 'record_serial') IS NULL
BEGIN
    ALTER TABLE dbo.dr_records ADD record_serial INT NULL;
    PRINT 'Added dr_records.record_serial';
END
GO

IF COL_LENGTH('dbo.dr_records', 'record_code') IS NULL
BEGIN
    ALTER TABLE dbo.dr_records ADD record_code NVARCHAR(50) NULL;
    PRINT 'Added dr_records.record_code';
END
GO

-- Ensure dr_records.is_compliant exists and is BIT NOT NULL DEFAULT 1
IF COL_LENGTH('dbo.dr_records', 'is_compliant') IS NULL
BEGIN
    ALTER TABLE dbo.dr_records ADD is_compliant BIT NOT NULL CONSTRAINT DF_dr_records_is_compliant DEFAULT 1;
    PRINT 'Added dr_records.is_compliant (BIT)';
END
ELSE
BEGIN
    DECLARE @isCompType SYSNAME;
    SELECT @isCompType = t.name
    FROM sys.columns c
    JOIN sys.types t ON c.user_type_id = t.user_type_id
    WHERE c.object_id = OBJECT_ID('dbo.dr_records') AND c.name = 'is_compliant';

    IF @isCompType IS NOT NULL AND @isCompType <> 'bit'
    BEGIN
        DECLARE @dfName SYSNAME;
        SELECT @dfName = dc.name
        FROM sys.default_constraints dc
        JOIN sys.columns c ON dc.parent_object_id = c.object_id AND dc.parent_column_id = c.column_id
        WHERE dc.parent_object_id = OBJECT_ID('dbo.dr_records') AND c.name = 'is_compliant';

        IF @dfName IS NOT NULL
        BEGIN
            DECLARE @dropSql NVARCHAR(MAX) = N'ALTER TABLE dbo.dr_records DROP CONSTRAINT ' + QUOTENAME(@dfName) + N';';
            EXEC sp_executesql @dropSql;
        END

        EXEC sp_executesql N'UPDATE dbo.dr_records SET is_compliant = CASE WHEN ISNULL(is_compliant, 1) = 0 THEN 0 ELSE 1 END;';
        ALTER TABLE dbo.dr_records ALTER COLUMN is_compliant BIT NOT NULL;
        ALTER TABLE dbo.dr_records ADD CONSTRAINT DF_dr_records_is_compliant DEFAULT 1 FOR is_compliant;
        PRINT 'Converted dr_records.is_compliant to BIT NOT NULL DEFAULT 1';
    END
END
GO

-- 2. Ensure rejection_count exists on legacy fixed report tables
IF OBJECT_ID('dbo.HygieneReports', 'U') IS NOT NULL AND COL_LENGTH('dbo.HygieneReports', 'rejection_count') IS NULL
BEGIN
    ALTER TABLE dbo.HygieneReports ADD rejection_count INT NOT NULL CONSTRAINT DF_HygieneReports_rejection_count DEFAULT 0;
    PRINT 'Added HygieneReports.rejection_count';
END
GO

IF OBJECT_ID('dbo.RawMaterialReports', 'U') IS NOT NULL AND COL_LENGTH('dbo.RawMaterialReports', 'rejection_count') IS NULL
BEGIN
    ALTER TABLE dbo.RawMaterialReports ADD rejection_count INT NOT NULL CONSTRAINT DF_RawMaterialReports_rejection_count DEFAULT 0;
    PRINT 'Added RawMaterialReports.rejection_count';
END
GO

IF OBJECT_ID('dbo.WaterQualityLogs', 'U') IS NOT NULL AND COL_LENGTH('dbo.WaterQualityLogs', 'rejection_count') IS NULL
BEGIN
    ALTER TABLE dbo.WaterQualityLogs ADD rejection_count INT NOT NULL CONSTRAINT DF_WaterQualityLogs_rejection_count DEFAULT 0;
    PRINT 'Added WaterQualityLogs.rejection_count';
END
GO

-- 3. Ensure report_approvals audit/actor columns exist
IF COL_LENGTH('dbo.report_approvals', 'actor_id') IS NULL
BEGIN
    ALTER TABLE dbo.report_approvals ADD actor_id INT NULL;
    PRINT 'Added report_approvals.actor_id';
END
GO

IF COL_LENGTH('dbo.report_approvals', 'actor_name') IS NULL
BEGIN
    ALTER TABLE dbo.report_approvals ADD actor_name NVARCHAR(200) NULL;
    PRINT 'Added report_approvals.actor_name';
END
GO

IF COL_LENGTH('dbo.report_approvals', 'role') IS NULL
BEGIN
    ALTER TABLE dbo.report_approvals ADD role NVARCHAR(100) NULL;
    PRINT 'Added report_approvals.role';
END
GO

-- 4. Seed & Sync report_workflows and report_workflow_steps
DECLARE @nowIso NVARCHAR(50) = CONVERT(NVARCHAR(50), SYSUTCDATETIME(), 127);

IF NOT EXISTS (SELECT 1 FROM dbo.report_workflows WHERE code = 'TWO_LEVEL')
BEGIN
    IF NOT EXISTS (SELECT 1 FROM dbo.report_workflows WHERE id = 1)
    BEGIN
        SET IDENTITY_INSERT dbo.report_workflows ON;
        INSERT INTO dbo.report_workflows (id, name, code, description, is_active, created_at, updated_at)
        VALUES (1, N'مسار الاعتماد الثنائي القياسي', 'TWO_LEVEL', N'اعتماد مدير الجودة ثم مدير المصنع', 1, @nowIso, @nowIso);
        SET IDENTITY_INSERT dbo.report_workflows OFF;
    END
    ELSE
    BEGIN
        INSERT INTO dbo.report_workflows (name, code, description, is_active, created_at, updated_at)
        VALUES (N'مسار الاعتماد الثنائي القياسي', 'TWO_LEVEL', N'اعتماد مدير الجودة ثم مدير المصنع', 1, @nowIso, @nowIso);
    END
END

IF NOT EXISTS (SELECT 1 FROM dbo.report_workflows WHERE code = 'SINGLE_LEVEL')
BEGIN
    IF NOT EXISTS (SELECT 1 FROM dbo.report_workflows WHERE id = 2)
    BEGIN
        SET IDENTITY_INSERT dbo.report_workflows ON;
        INSERT INTO dbo.report_workflows (id, name, code, description, is_active, created_at, updated_at)
        VALUES (2, N'مسار الاعتماد الأحادي', 'SINGLE_LEVEL', N'اعتماد مدير الجودة فقط', 1, @nowIso, @nowIso);
        SET IDENTITY_INSERT dbo.report_workflows OFF;
    END
    ELSE
    BEGIN
        INSERT INTO dbo.report_workflows (name, code, description, is_active, created_at, updated_at)
        VALUES (N'مسار الاعتماد الأحادي', 'SINGLE_LEVEL', N'اعتماد مدير الجودة فقط', 1, @nowIso, @nowIso);
    END
END

IF NOT EXISTS (SELECT 1 FROM dbo.report_workflows WHERE code = 'THREE_LEVEL_LAB')
BEGIN
    IF NOT EXISTS (SELECT 1 FROM dbo.report_workflows WHERE id = 3)
    BEGIN
        SET IDENTITY_INSERT dbo.report_workflows ON;
        INSERT INTO dbo.report_workflows (id, name, code, description, is_active, created_at, updated_at)
        VALUES (3, N'مسار الاعتماد الثلاثي (مختبر)', 'THREE_LEVEL_LAB', N'اعتماد مسؤول المختبر ثم مدير الجودة ثم مدير المصنع', 1, @nowIso, @nowIso);
        SET IDENTITY_INSERT dbo.report_workflows OFF;
    END
    ELSE
    BEGIN
        INSERT INTO dbo.report_workflows (name, code, description, is_active, created_at, updated_at)
        VALUES (N'مسار الاعتماد الثلاثي (مختبر)', 'THREE_LEVEL_LAB', N'اعتماد مسؤول المختبر ثم مدير الجودة ثم مدير المصنع', 1, @nowIso, @nowIso);
    END
END

IF NOT EXISTS (SELECT 1 FROM dbo.report_workflows WHERE code = 'THREE_LEVEL')
BEGIN
    IF NOT EXISTS (SELECT 1 FROM dbo.report_workflows WHERE id = 4)
    BEGIN
        SET IDENTITY_INSERT dbo.report_workflows ON;
        INSERT INTO dbo.report_workflows (id, name, code, description, is_active, created_at, updated_at)
        VALUES (4, N'مسار الاعتماد الثلاثي (مشرف + مدير جودة + مدير مصنع)', 'THREE_LEVEL', N'اعتماد مشرف الجودة ثم مدير الجودة ثم مدير المصنع', 1, @nowIso, @nowIso);
        SET IDENTITY_INSERT dbo.report_workflows OFF;
    END
    ELSE
    BEGIN
        INSERT INTO dbo.report_workflows (name, code, description, is_active, created_at, updated_at)
        VALUES (N'مسار الاعتماد الثلاثي (مشرف + مدير جودة + مدير مصنع)', 'THREE_LEVEL', N'اعتماد مشرف الجودة ثم مدير الجودة ثم مدير المصنع', 1, @nowIso, @nowIso);
    END
END

IF NOT EXISTS (SELECT 1 FROM dbo.report_workflows WHERE code = 'THREE_LEVEL_QM')
BEGIN
    IF NOT EXISTS (SELECT 1 FROM dbo.report_workflows WHERE id = 5)
    BEGIN
        SET IDENTITY_INSERT dbo.report_workflows ON;
        INSERT INTO dbo.report_workflows (id, name, code, description, is_active, created_at, updated_at)
        VALUES (5, N'مسار الاعتماد الثنائي (مشرف + مدير جودة)', 'THREE_LEVEL_QM', N'اعتماد مشرف الجودة ثم مدير الجودة بشكل نهائي', 1, @nowIso, @nowIso);
        SET IDENTITY_INSERT dbo.report_workflows OFF;
    END
    ELSE
    BEGIN
        INSERT INTO dbo.report_workflows (name, code, description, is_active, created_at, updated_at)
        VALUES (N'مسار الاعتماد الثنائي (مشرف + مدير جودة)', 'THREE_LEVEL_QM', N'اعتماد مشرف الجودة ثم مدير الجودة بشكل نهائي', 1, @nowIso, @nowIso);
    END
END

DECLARE @wfTwo INT = (SELECT TOP 1 id FROM dbo.report_workflows WHERE code = 'TWO_LEVEL');
DECLARE @wfSingle INT = (SELECT TOP 1 id FROM dbo.report_workflows WHERE code = 'SINGLE_LEVEL');
DECLARE @wfThreeLab INT = (SELECT TOP 1 id FROM dbo.report_workflows WHERE code = 'THREE_LEVEL_LAB');
DECLARE @wfThree INT = (SELECT TOP 1 id FROM dbo.report_workflows WHERE code = 'THREE_LEVEL');
DECLARE @wfThreeQm INT = (SELECT TOP 1 id FROM dbo.report_workflows WHERE code = 'THREE_LEVEL_QM');

-- Seed steps for TWO_LEVEL
IF @wfTwo IS NOT NULL
BEGIN
    IF NOT EXISTS (SELECT 1 FROM dbo.report_workflow_steps WHERE workflow_id = @wfTwo AND step_order = 1)
        INSERT INTO dbo.report_workflow_steps (workflow_id, step_order, step_name, required_role, action_type, is_optional, created_at)
        VALUES (@wfTwo, 1, N'اعتماد مدير الجودة', 'QualityManager', 'approve', 0, @nowIso);
    IF NOT EXISTS (SELECT 1 FROM dbo.report_workflow_steps WHERE workflow_id = @wfTwo AND step_order = 2)
        INSERT INTO dbo.report_workflow_steps (workflow_id, step_order, step_name, required_role, action_type, is_optional, created_at)
        VALUES (@wfTwo, 2, N'اعتماد مدير المصنع', 'FactoryManager', 'approve', 0, @nowIso);
END

-- Seed steps for SINGLE_LEVEL
IF @wfSingle IS NOT NULL
BEGIN
    IF NOT EXISTS (SELECT 1 FROM dbo.report_workflow_steps WHERE workflow_id = @wfSingle AND step_order = 1)
        INSERT INTO dbo.report_workflow_steps (workflow_id, step_order, step_name, required_role, action_type, is_optional, created_at)
        VALUES (@wfSingle, 1, N'اعتماد مدير الجودة', 'QualityManager', 'approve', 0, @nowIso);
END

-- Seed steps for THREE_LEVEL_LAB
IF @wfThreeLab IS NOT NULL
BEGIN
    IF NOT EXISTS (SELECT 1 FROM dbo.report_workflow_steps WHERE workflow_id = @wfThreeLab AND step_order = 1)
        INSERT INTO dbo.report_workflow_steps (workflow_id, step_order, step_name, required_role, action_type, is_optional, created_at)
        VALUES (@wfThreeLab, 1, N'اعتماد مسؤول المختبر', 'LabTechnician', 'approve', 0, @nowIso);
    IF NOT EXISTS (SELECT 1 FROM dbo.report_workflow_steps WHERE workflow_id = @wfThreeLab AND step_order = 2)
        INSERT INTO dbo.report_workflow_steps (workflow_id, step_order, step_name, required_role, action_type, is_optional, created_at)
        VALUES (@wfThreeLab, 2, N'اعتماد مدير الجودة', 'QualityManager', 'approve', 0, @nowIso);
    IF NOT EXISTS (SELECT 1 FROM dbo.report_workflow_steps WHERE workflow_id = @wfThreeLab AND step_order = 3)
        INSERT INTO dbo.report_workflow_steps (workflow_id, step_order, step_name, required_role, action_type, is_optional, created_at)
        VALUES (@wfThreeLab, 3, N'اعتماد مدير المصنع', 'FactoryManager', 'approve', 0, @nowIso);
END

-- Seed steps for THREE_LEVEL
IF @wfThree IS NOT NULL
BEGIN
    IF NOT EXISTS (SELECT 1 FROM dbo.report_workflow_steps WHERE workflow_id = @wfThree AND step_order = 1)
        INSERT INTO dbo.report_workflow_steps (workflow_id, step_order, step_name, required_role, action_type, is_optional, created_at)
        VALUES (@wfThree, 1, N'اعتماد مشرف الجودة', 'QualitySupervisor', 'approve', 0, @nowIso);
    IF NOT EXISTS (SELECT 1 FROM dbo.report_workflow_steps WHERE workflow_id = @wfThree AND step_order = 2)
        INSERT INTO dbo.report_workflow_steps (workflow_id, step_order, step_name, required_role, action_type, is_optional, created_at)
        VALUES (@wfThree, 2, N'اعتماد مدير الجودة', 'QualityManager', 'approve', 0, @nowIso);
    IF NOT EXISTS (SELECT 1 FROM dbo.report_workflow_steps WHERE workflow_id = @wfThree AND step_order = 3)
        INSERT INTO dbo.report_workflow_steps (workflow_id, step_order, step_name, required_role, action_type, is_optional, created_at)
        VALUES (@wfThree, 3, N'اعتماد مدير المصنع', 'FactoryManager', 'approve', 0, @nowIso);
END

-- Seed steps for THREE_LEVEL_QM
IF @wfThreeQm IS NOT NULL
BEGIN
    IF NOT EXISTS (SELECT 1 FROM dbo.report_workflow_steps WHERE workflow_id = @wfThreeQm AND step_order = 1)
        INSERT INTO dbo.report_workflow_steps (workflow_id, step_order, step_name, required_role, action_type, is_optional, created_at)
        VALUES (@wfThreeQm, 1, N'اعتماد مشرف الجودة', 'QualitySupervisor', 'approve', 0, @nowIso);
    IF NOT EXISTS (SELECT 1 FROM dbo.report_workflow_steps WHERE workflow_id = @wfThreeQm AND step_order = 2)
        INSERT INTO dbo.report_workflow_steps (workflow_id, step_order, step_name, required_role, action_type, is_optional, created_at)
        VALUES (@wfThreeQm, 2, N'اعتماد مدير الجودة', 'QualityManager', 'approve', 0, @nowIso);
END

-- Link dr_reports.workflow_id based on approval_type where currently NULL
UPDATE dbo.dr_reports
SET workflow_id = CASE LOWER(LTRIM(RTRIM(ISNULL(approval_type, 'two_level'))))
    WHEN 'single_level' THEN @wfSingle
    WHEN 'three_level' THEN @wfThree
    WHEN 'three_level_qm' THEN @wfThreeQm
    WHEN 'two_level' THEN @wfTwo
    WHEN 'none' THEN NULL
    ELSE @wfTwo
END
WHERE workflow_id IS NULL;
GO

-- 5. Deduplicate any duplicate client_uuid values before creating filtered unique index
;WITH cte AS (
    SELECT id, client_uuid,
           ROW_NUMBER() OVER (PARTITION BY client_uuid ORDER BY id DESC) AS rn
    FROM dbo.dr_records
    WHERE client_uuid IS NOT NULL AND client_uuid <> ''
)
UPDATE cte SET client_uuid = NULL WHERE rn > 1;
GO

-- 6. Create canonical indexes for performance & idempotency
IF EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.dr_records') AND name = 'IX_dr_records_client_uuid')
BEGIN
    DROP INDEX IX_dr_records_client_uuid ON dbo.dr_records;
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.dr_records') AND name = 'UX_dr_records_client_uuid')
BEGIN
    CREATE UNIQUE INDEX UX_dr_records_client_uuid
        ON dbo.dr_records(client_uuid)
        WHERE client_uuid IS NOT NULL AND client_uuid <> '';
    PRINT 'Created index: UX_dr_records_client_uuid';
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.dr_records') AND name = 'IX_dr_records_approval_branch')
BEGIN
    CREATE INDEX IX_dr_records_approval_branch
        ON dbo.dr_records(approval_status, branch_id)
        INCLUDE (report_id, created_at, created_by);
    PRINT 'Created index: IX_dr_records_approval_branch';
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.report_approvals') AND name = 'IX_report_approvals_record_id')
BEGIN
    CREATE INDEX IX_report_approvals_record_id
        ON dbo.report_approvals(record_id);
    PRINT 'Created index: IX_report_approvals_record_id';
END
GO

PRINT '>> [SUCCESS] Schema synchronization and approval upgrade completed.';
GO
