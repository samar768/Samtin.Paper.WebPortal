-- Deploy explicitly to an approved development business database after 020.
SET XACT_ABORT ON;
SET LOCK_TIMEOUT 5000;
BEGIN TRANSACTION;
IF DB_NAME()<>'EcoTech_main' OR COL_LENGTH('dbo.ItemMast','WebPocVersion') IS NULL
    THROW 50000,'Deploy 020 in the approved development database first.',1;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource='webpoc-simple-masters-011',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=5000;
IF @lock<0 THROW 50000,'Could not acquire the Item Master deployment lock.',1;

EXEC sys.sp_executesql N'CREATE OR ALTER VIEW webpoc.LookupItemSupplierSource AS
 SELECT SubCode AS Code,Name,ManualCode,''~'' + SiteList + ''~'' AS SiteList FROM dbo.SubGroup
 WHERE Nature=''Supplier'' AND ISNULL(ActiveYN,''Y'')=''Y'' AND NULLIF(SiteList,'''') IS NOT NULL;';
EXEC sys.sp_executesql N'CREATE OR ALTER VIEW webpoc.LookupItemSpecificationSource AS
 SELECT Code,Name FROM dbo.SpecificationsMast;';
DECLARE @definitions TABLE(Id varchar(60),Title nvarchar(100),SourceView sysname,ScopeMode varchar(10),ScopeColumn sysname NULL);
INSERT @definitions VALUES
('item-master-vendors','Select approved vendor','LookupItemSupplierSource','list','SiteList'),
('item-master-specifications','Select specification','LookupItemSpecificationSource','none',NULL);
DECLARE @added TABLE(Id varchar(60) PRIMARY KEY);
INSERT webpoc.LookupDefinition(Id,Resource,Title,SourceView,KeyColumn,ScopeMode,ScopeColumn,PageSize)
OUTPUT inserted.Id INTO @added
SELECT d.Id,'item-master',d.Title,d.SourceView,'Code',d.ScopeMode,d.ScopeColumn,25
FROM @definitions d WHERE NOT EXISTS(SELECT 1 FROM webpoc.LookupDefinition l WHERE l.Id=d.Id);
INSERT webpoc.LookupColumn(LookupId,ColumnName,Caption,Position,Width,Visible,Searchable,LabelOrder)
SELECT Id,'Code','Internal code',0,80,0,1,NULL FROM @added
UNION ALL SELECT Id,'Name','Name',1,220,1,1,1 FROM @added
UNION ALL SELECT Id,'ManualCode','Vendor code',2,130,1,1,NULL FROM @added WHERE Id='item-master-vendors';
COMMIT;
