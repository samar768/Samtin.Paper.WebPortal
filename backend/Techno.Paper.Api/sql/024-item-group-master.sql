-- Deploy explicitly to the approved development business database after 023.
SET NOCOUNT ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET QUOTED_IDENTIFIER ON;
SET NUMERIC_ROUNDABORT OFF;
SET XACT_ABORT ON;
SET LOCK_TIMEOUT 5000;
BEGIN TRANSACTION;
IF DB_NAME()<>'EcoTech_main' OR OBJECT_DEFINITION(OBJECT_ID('webpoc.CK_MasterDefinition_Handler')) IS NULL
    THROW 50000,'Use the approved development database with 023 deployed.',1;

DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource='webpoc-simple-masters-011',@LockMode='Exclusive',
    @LockOwner='Transaction',@LockTimeout=5000;
IF @lock<0 THROW 50000,'Could not acquire the master deployment lock.',1;

DECLARE @group int=OBJECT_ID('dbo.ItemGroup','U');
IF @group IS NULL OR COL_LENGTH('dbo.ItemMast','ItemGroup') IS NULL OR COL_LENGTH('dbo.PhysicalStock','ItemGroup') IS NULL
    OR (SELECT COUNT(*) FROM sys.columns WHERE object_id=@group AND TYPE_NAME(user_type_id)='varchar'
        AND ((name='Code' AND max_length=6 AND is_nullable=0)
          OR (name='Name' AND max_length>=35)
          OR (name='TarrifSHNo' AND max_length>=10)
          OR (name='CatCode' AND max_length=6)
          OR name IN ('U_Name','U_AE','Transfered')))<>7
    OR COL_LENGTH('dbo.ItemGroup','U_EntDt') IS NULL
    OR EXISTS(SELECT 1 FROM sys.foreign_keys WHERE referenced_object_id=@group
        AND (delete_referential_action<>0 OR is_disabled=1))
    THROW 50000,'Item Group storage or dependencies require review.',1;

IF COL_LENGTH('dbo.ItemGroup','WebPocVersion') IS NULL
    ALTER TABLE dbo.ItemGroup ADD WebPocVersion rowversion;
IF NOT EXISTS(SELECT 1 FROM sys.columns WHERE object_id=@group AND name='WebPocVersion' AND system_type_id=189)
    THROW 50000,'Item Group has an incompatible concurrency column.',1;

IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=@group AND name='UX_webpoc_ItemGroup_Code')
    CREATE UNIQUE INDEX UX_webpoc_ItemGroup_Code ON dbo.ItemGroup(Code);
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=@group AND name='UX_webpoc_ItemGroup_Name')
    CREATE UNIQUE INDEX UX_webpoc_ItemGroup_Name ON dbo.ItemGroup(Name) WHERE Name IS NOT NULL;
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=@group AND name='UX_webpoc_ItemGroup_ManualCode')
    CREATE UNIQUE INDEX UX_webpoc_ItemGroup_ManualCode ON dbo.ItemGroup(TarrifSHNo);

IF OBJECT_DEFINITION(OBJECT_ID('webpoc.CK_MasterDefinition_Handler')) NOT LIKE '%''item-group''%'
BEGIN
    ALTER TABLE webpoc.MasterDefinition DROP CONSTRAINT CK_MasterDefinition_Handler;
    ALTER TABLE webpoc.MasterDefinition ADD CONSTRAINT CK_MasterDefinition_Handler
        CHECK(Handler IN('single-field','environment','item','customer-account','item-group'));
END;
IF NOT EXISTS(SELECT 1 FROM webpoc.MasterRegistration WHERE Id='item-groups')
BEGIN
    INSERT webpoc.MasterRegistration(Id) VALUES('item-groups');
    INSERT webpoc.MasterDefinition(MasterId,Revision,Title,TableName,KeyColumn,NameColumn,MenuModule,MenuName,Handler,PublishedBy,Scope)
    VALUES('item-groups',1,'Item Group Master','ItemGroup','Code','Name','Master','MnuItemGroupMaster','item-group',SUSER_SNAME(),'global');
    UPDATE webpoc.MasterRegistration SET ActiveRevision=1 WHERE Id='item-groups';
END;

EXEC sys.sp_executesql N'CREATE OR ALTER VIEW webpoc.LookupItemGroupCategorySource AS
 SELECT c.Code,c.Name,t.Name AS ItemType FROM dbo.ItemCat c JOIN dbo.ItemType t ON t.Code=c.[Type]
 WHERE NULLIF(RTRIM(c.Name),'''') IS NOT NULL;';
IF NOT EXISTS(SELECT 1 FROM webpoc.LookupDefinition WHERE Id='item-group-categories')
BEGIN
    INSERT webpoc.LookupDefinition(Id,Resource,Title,SourceView,KeyColumn,ScopeMode,PageSize)
    VALUES('item-group-categories','item-groups','Select item category','LookupItemGroupCategorySource','Code','none',25);
    INSERT webpoc.LookupColumn(LookupId,ColumnName,Caption,Position,Width,Visible,Searchable,LabelOrder)
    VALUES('item-group-categories','Code','ERP code',0,80,0,1,NULL),
          ('item-group-categories','Name','Category',1,220,1,1,1),
          ('item-group-categories','ItemType','Item type',2,130,1,1,NULL);
END;
COMMIT;
