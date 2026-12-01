-- Deploy to the approved development business database after 020 and 021.
SET XACT_ABORT ON;
SET LOCK_TIMEOUT 5000;
BEGIN TRANSACTION;
IF DB_NAME()<>'EcoTech_main' THROW 50000,'Use the approved development database.',1;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource='webpoc-simple-masters-011',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=5000;
IF @lock<0 THROW 50000,'Could not acquire the master deployment lock.',1;

IF NOT EXISTS(SELECT 1 FROM webpoc.LookupDefinition
    WHERE Id='items' AND Resource='sales-orders' AND SourceView='LookupSalesItemSource' AND KeyColumn='Code'
      AND ScopeMode='list' AND ScopeColumn='SiteList')
    THROW 50000,'Review the Sales finished-item lookup before enabling creation.',1;
IF EXISTS(SELECT 1 FROM webpoc.LookupMaster WHERE LookupId='items' AND MasterId<>'item-master')
    THROW 50000,'Review the conflicting Sales item lookup mapping.',1;
IF NOT EXISTS(SELECT 1 FROM webpoc.LookupMaster WHERE LookupId='items')
    INSERT webpoc.LookupMaster(LookupId,MasterId) VALUES('items','item-master');

EXEC sys.sp_executesql N'CREATE OR ALTER VIEW webpoc.LookupFinishedItemGroupSource AS
 SELECT g.Code,g.Name,c.Name AS Category FROM dbo.ItemGroup g JOIN dbo.ItemCat c ON c.Code=g.CatCode
 JOIN dbo.ItemType t ON t.Code=c.Type WHERE c.Type=''FM'';';
IF NOT EXISTS(SELECT 1 FROM webpoc.LookupDefinition WHERE Id='item-master-finished-groups')
BEGIN
    INSERT webpoc.LookupDefinition(Id,Resource,Title,SourceView,KeyColumn,ScopeMode,PageSize)
    VALUES('item-master-finished-groups','item-master','Select finished product group','LookupFinishedItemGroupSource','Code','none',25);
    INSERT webpoc.LookupColumn(LookupId,ColumnName,Caption,Position,Width,Visible,Searchable,LabelOrder)
    SELECT 'item-master-finished-groups',ColumnName,Caption,Position,Width,Visible,Searchable,LabelOrder
    FROM webpoc.LookupColumn WHERE LookupId='item-master-groups';
END;
COMMIT;
