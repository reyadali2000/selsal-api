-- ==============================================================================
-- 04_fixed_reports_approval_and_fks.sql
-- Script: Phase 1 DB Upgrade - Multi-Entity Approval History, FKs & Performance Indexes
-- Safe to run multiple times (Idempotent) on both Docker & Local SQL Server.
-- ==============================================================================

SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET NOCOUNT ON;
GO

USE [WadiAlAin_QualityDB];
GO

PRINT '>> Starting Phase 1 upgrade (04_fixed_reports_approval_and_fks.sql)...';
GO

-- 1. توسيع جدول report_approvals لدعم كافة أنواع التقارير (الديناميكية والثابتة)
IF OBJECT_ID(N'dbo.report_approvals', N'U') IS NOT NULL
BEGIN
    IF COL_LENGTH(N'dbo.report_approvals', N'entity_type') IS NULL
    BEGIN
        ALTER TABLE dbo.report_approvals
            ADD entity_type NVARCHAR(50) NOT NULL
            CONSTRAINT DF_report_approvals_entity_type DEFAULT N'DynamicReport';
        PRINT 'Added dbo.report_approvals.entity_type (DEFAULT ''DynamicReport'')';
    END

    -- فك ارتباط قيد المفتاح الأجنبي الأحادي المرتبط حصرياً بجدول dbo.dr_records
    DECLARE @fkName SYSNAME;
    DECLARE @dropSql NVARCHAR(MAX);

    WHILE 1 = 1
    BEGIN
        SET @fkName = NULL;
        SELECT TOP 1 @fkName = fk.name
        FROM sys.foreign_keys fk
        WHERE fk.parent_object_id = OBJECT_ID(N'dbo.report_approvals')
          AND fk.referenced_object_id = OBJECT_ID(N'dbo.dr_records');

        IF @fkName IS NULL BREAK;

        SET @dropSql = N'ALTER TABLE dbo.report_approvals DROP CONSTRAINT ' + QUOTENAME(@fkName) + N';';
        EXEC sp_executesql @dropSql;
        PRINT 'Dropped FK constraint on dbo.report_approvals -> dbo.dr_records: ' + @fkName;
    END

    -- فهرس مركب للبحث السريع حسب نوع التقرير ومعرف السجل
    IF NOT EXISTS (
        SELECT 1 FROM sys.indexes
        WHERE object_id = OBJECT_ID(N'dbo.report_approvals')
          AND name = N'IX_report_approvals_entity_record'
    )
    BEGIN
        CREATE INDEX IX_report_approvals_entity_record
            ON dbo.report_approvals(entity_type, record_id);
        PRINT 'Created index IX_report_approvals_entity_record';
    END
END
GO

-- 2. تنظيف بيانات الفرع الشاذة وضمان تطابق عمود is_compliant وإضافة القيد المرجعي لمسارات الاعتماد على dr_reports (D4)
IF OBJECT_ID(N'dbo.dr_records', N'U') IS NOT NULL
BEGIN
    UPDATE dbo.dr_records SET branch_id = 1 WHERE branch_id = 0;
    IF @@ROWCOUNT > 0
        PRINT 'Updated dr_records rows with branch_id = 0 to branch_id = 1';

    IF EXISTS (
        SELECT 1 FROM sys.columns
        WHERE object_id = OBJECT_ID(N'dbo.dr_records')
          AND name = N'is_compliant'
          AND is_nullable = 1
    )
    BEGIN
        DECLARE @dfComp SYSNAME;
        SELECT @dfComp = dc.name
        FROM sys.default_constraints dc
        JOIN sys.columns c ON dc.parent_object_id = c.object_id AND dc.parent_column_id = c.column_id
        WHERE dc.parent_object_id = OBJECT_ID(N'dbo.dr_records') AND c.name = N'is_compliant';

        IF @dfComp IS NOT NULL
        BEGIN
            DECLARE @dropCompSql NVARCHAR(MAX) = N'ALTER TABLE dbo.dr_records DROP CONSTRAINT ' + QUOTENAME(@dfComp) + N';';
            EXEC sp_executesql @dropCompSql;
        END

        UPDATE dbo.dr_records SET is_compliant = 1 WHERE is_compliant IS NULL;
        ALTER TABLE dbo.dr_records ALTER COLUMN is_compliant BIT NOT NULL;
        ALTER TABLE dbo.dr_records ADD CONSTRAINT DF_dr_records_is_compliant DEFAULT 1 FOR is_compliant;
        PRINT 'Normalized dbo.dr_records.is_compliant to BIT NOT NULL DEFAULT 1';
    END
END
GO

IF OBJECT_ID(N'dbo.dr_reports', N'U') IS NOT NULL AND OBJECT_ID(N'dbo.report_workflows', N'U') IS NOT NULL
BEGIN
    UPDATE dbo.dr_reports
    SET workflow_id = NULL
    WHERE workflow_id IS NOT NULL
      AND NOT EXISTS (SELECT 1 FROM dbo.report_workflows w WHERE w.id = dbo.dr_reports.workflow_id);

    IF NOT EXISTS (
        SELECT 1
        FROM sys.foreign_keys fk
        JOIN sys.foreign_key_columns fkc ON fk.object_id = fkc.constraint_object_id
        JOIN sys.columns c ON fkc.parent_object_id = c.object_id AND fkc.parent_column_id = c.column_id
        WHERE fk.parent_object_id = OBJECT_ID(N'dbo.dr_reports')
          AND fk.referenced_object_id = OBJECT_ID(N'dbo.report_workflows')
          AND c.name = N'workflow_id'
    )
    BEGIN
        ALTER TABLE dbo.dr_reports
            ADD CONSTRAINT FK_dr_reports_workflow_id
            FOREIGN KEY (workflow_id) REFERENCES dbo.report_workflows(id) ON DELETE SET NULL;
        PRINT 'Added FK constraint FK_dr_reports_workflow_id on dbo.dr_reports(workflow_id)';
    END
END
GO

-- 3. فهارس الأداء للاعتماد والفرع على جداول التقارير الثابتة الثلاثة
IF OBJECT_ID(N'dbo.WaterQualityLogs', N'U') IS NOT NULL
   AND NOT EXISTS (
       SELECT 1 FROM sys.indexes
       WHERE object_id = OBJECT_ID(N'dbo.WaterQualityLogs')
         AND name = N'IX_WaterQualityLogs_Approval_Branch'
   )
BEGIN
    CREATE INDEX IX_WaterQualityLogs_Approval_Branch
        ON dbo.WaterQualityLogs(approval_status, branch_id);
    PRINT 'Created index IX_WaterQualityLogs_Approval_Branch';
END
GO

IF OBJECT_ID(N'dbo.RawMaterialReports', N'U') IS NOT NULL
   AND NOT EXISTS (
       SELECT 1 FROM sys.indexes
       WHERE object_id = OBJECT_ID(N'dbo.RawMaterialReports')
         AND name = N'IX_RawMaterialReports_Approval_Branch'
   )
BEGIN
    CREATE INDEX IX_RawMaterialReports_Approval_Branch
        ON dbo.RawMaterialReports(approval_status, branch_id);
    PRINT 'Created index IX_RawMaterialReports_Approval_Branch';
END
GO

IF OBJECT_ID(N'dbo.HygieneReports', N'U') IS NOT NULL
   AND NOT EXISTS (
       SELECT 1 FROM sys.indexes
       WHERE object_id = OBJECT_ID(N'dbo.HygieneReports')
         AND name = N'IX_HygieneReports_Approval_Branch'
   )
BEGIN
    CREATE INDEX IX_HygieneReports_Approval_Branch
        ON dbo.HygieneReports(approval_status, branch_id);
    PRINT 'Created index IX_HygieneReports_Approval_Branch';
END
GO

PRINT '>> [SUCCESS] Phase 1 migration completed cleanly.';
GO
