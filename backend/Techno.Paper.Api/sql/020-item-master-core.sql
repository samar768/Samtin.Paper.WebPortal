-- Deploy explicitly to an approved development business database after 015.
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET LOCK_TIMEOUT 5000;
BEGIN TRANSACTION;
IF DB_NAME()<>'EcoTech_main' OR COL_LENGTH('webpoc.MasterField','MaxLength') IS NULL OR
   OBJECT_ID('webpoc.EnvironmentFieldLayout','U') IS NULL
    THROW 50000,'Deploy 015 in the approved development database first.',1;

DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource='webpoc-simple-masters-011',@LockMode='Exclusive',
    @LockOwner='Transaction',@LockTimeout=5000;
IF @lock<0 THROW 50000,'Could not acquire the Item Master deployment lock.',1;

IF COL_LENGTH('dbo.ItemMast','Code')<>10 OR COL_LENGTH('dbo.ItemMast','ManualCode')<>21 OR
   COL_LENGTH('dbo.ItemMast','ItemID')<>21 OR COL_LENGTH('dbo.ItemMast','SiteList') IS NULL
    THROW 50000,'The legacy Item Master schema requires review.',1;
IF COL_LENGTH('dbo.ItemMast','WebPocVersion') IS NULL
BEGIN
    IF EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID('dbo.ItemMast') AND system_type_id=189)
        THROW 50000,'Item Master already has a different rowversion column.',1;
    ALTER TABLE dbo.ItemMast ADD WebPocVersion rowversion;
END;
IF NOT EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID('dbo.ItemMast')
    AND name='WebPocVersion' AND system_type_id=189)
    THROW 50000,'Item Master concurrency column is incompatible.',1;

IF OBJECT_DEFINITION(OBJECT_ID('webpoc.CK_MasterDefinition_Handler')) NOT LIKE '%''item''%'
BEGIN
    ALTER TABLE webpoc.MasterDefinition DROP CONSTRAINT CK_MasterDefinition_Handler;
    ALTER TABLE webpoc.MasterDefinition ADD CONSTRAINT CK_MasterDefinition_Handler
        CHECK(Handler IN('single-field','environment','item'));
END;

IF NOT EXISTS(SELECT 1 FROM webpoc.MasterRegistration WHERE Id='item-master')
BEGIN
    INSERT webpoc.MasterRegistration(Id) VALUES('item-master');
    INSERT webpoc.MasterDefinition(MasterId,Revision,Title,TableName,KeyColumn,NameColumn,MenuModule,MenuName,Handler,PublishedBy,Scope)
    VALUES('item-master',1,'Item Master','ItemMast','Code','Name','Master','MnuItemMaster','item',SUSER_SNAME(),'site');
    UPDATE webpoc.MasterRegistration SET ActiveRevision=1 WHERE Id='item-master';
END;

EXEC sys.sp_executesql N'CREATE OR ALTER VIEW webpoc.LookupItemGroupSource AS
 SELECT g.Code,g.Name,c.Name AS Category FROM dbo.ItemGroup g JOIN dbo.ItemCat c ON c.Code=g.CatCode
 JOIN dbo.ItemType t ON t.Code=c.Type;';
EXEC sys.sp_executesql N'CREATE OR ALTER VIEW webpoc.LookupItemTariffSource AS
 SELECT Code,Name,ManualCode FROM dbo.TariffMast;';
EXEC sys.sp_executesql N'CREATE OR ALTER VIEW webpoc.LookupItemVatSource AS
 SELECT Code,Name,ManualCode FROM dbo.VatCodeMast;';
EXEC sys.sp_executesql N'CREATE OR ALTER VIEW webpoc.LookupItemUnitSource AS
 SELECT Unit AS Code, Unit AS Name FROM dbo.UnitMast;';
EXEC sys.sp_executesql N'CREATE OR ALTER VIEW webpoc.LookupItemVarietySource AS
 SELECT Code,Name FROM dbo.VarityMast;';
EXEC sys.sp_executesql N'CREATE OR ALTER VIEW webpoc.LookupItemGsmSource AS
 SELECT Code,Name FROM dbo.GSMMast;';

DECLARE @definitions TABLE(Id varchar(60) PRIMARY KEY, Title nvarchar(100), SourceView sysname, Extra sysname NULL, Caption nvarchar(100));
INSERT @definitions VALUES
('item-master-groups','Select item group','LookupItemGroupSource','Category','Category'),
('item-master-tariffs','Select tariff','LookupItemTariffSource','ManualCode','Tariff code'),
('item-master-vat','Select VAT code','LookupItemVatSource','ManualCode','VAT code'),
('item-master-units','Select unit','LookupItemUnitSource',NULL,NULL),
('item-master-varieties','Select variety','LookupItemVarietySource',NULL,NULL),
('item-master-gsm','Select GSM','LookupItemGsmSource',NULL,NULL),
('item-master-grain','Select grain','LookupSalesGrainSource',NULL,NULL),
('item-master-yes-no','Select Yes or No','LookupSalesYesNoSource',NULL,NULL);
DECLARE @added TABLE(Id varchar(60) PRIMARY KEY);
INSERT webpoc.LookupDefinition(Id,Resource,Title,SourceView,KeyColumn,ScopeMode,PageSize)
OUTPUT inserted.Id INTO @added
SELECT d.Id,'item-master',d.Title,d.SourceView,'Code','none',25
FROM @definitions d WHERE NOT EXISTS(SELECT 1 FROM webpoc.LookupDefinition l WHERE l.Id=d.Id);
INSERT webpoc.LookupColumn(LookupId,ColumnName,Caption,Position,Width,Visible,Searchable,LabelOrder)
SELECT Id,'Code','Internal code',0,80,0,1,NULL FROM @added
UNION ALL SELECT Id,'Name','Name',1,220,1,1,1 FROM @added
UNION ALL SELECT d.Id,d.Extra,d.Caption,2,130,1,1,NULL FROM @definitions d JOIN @added a ON a.Id=d.Id
WHERE d.Extra IS NOT NULL;
COMMIT;
