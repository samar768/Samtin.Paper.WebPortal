-- Sales Invoice: "Add new" from the invoice value helps, as Sales Order has (022, 023). Deploy after 025 and 026.
-- Binds the invoice helps to the existing shared create forms where the help reads the same table and key:
--   buyer / consignee / delivery at -> Customer Account (create-only, active site);
--   Other / Reel / Sheet items      -> Item Master (each help limits the item category types it lists);
--   BF, GSM, Godown                 -> their single-field masters.
-- Not bound: transporter, city, against form, address, policy, gate entry, reference invoice and stock pickers have no
-- portal create form; Excise, Yes/No, Item Type, Size Unit and Grain are fixed choices.
SET XACT_ABORT ON;
SET LOCK_TIMEOUT 5000;
BEGIN TRANSACTION;
IF DB_NAME()<>'EcoTech_main' THROW 50000,'Use the approved development database.',1;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource='webpoc-simple-masters-011',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=5000;
IF @lock<0 THROW 50000,'Could not acquire the master deployment lock.',1;

DECLARE @bindings TABLE(LookupId varchar(60) PRIMARY KEY,MasterId varchar(60),SourceView sysname,KeyColumn sysname);
INSERT @bindings VALUES
 ('sio-buyers','customer-accounts','LookupInvoiceBuyerSource','Code'),
 ('sio-consignees','customer-accounts','LookupInvoiceCustomerSource','Code'),
 ('sio-delivery','customer-accounts','LookupInvoiceCustomerSource','Code'),
 ('sio-items','item-master','LookupInvoiceOtherItemSource','Code'),
 ('sir-items','item-master','LookupInvoiceReelItemSource','Code'),
 ('sis-items','item-master','LookupInvoiceSheetItemSource','Code'),
 ('sip-bf','bf','LookupInvoiceBFSource','Code'),
 ('sip-gsm','gsm','LookupInvoiceGSMSource','Code'),
 ('sio-godowns','godowns','LookupInvoiceGodownSource','Code');
IF (SELECT COUNT(*) FROM @bindings b JOIN webpoc.LookupDefinition l ON l.Id=b.LookupId
      AND l.SourceView=b.SourceView AND l.KeyColumn=b.KeyColumn AND l.Resource='sales-invoice-other')<>(SELECT COUNT(*) FROM @bindings)
    THROW 50000,'Review the Sales Invoice lookups (025, 026) before enabling creation.',1;
IF (SELECT COUNT(*) FROM webpoc.MasterRegistration r JOIN (SELECT DISTINCT MasterId FROM @bindings) b ON b.MasterId=r.Id)<>5
    THROW 50000,'Deploy the Customer Account, Item, BF, GSM and Godown masters first.',1;
IF EXISTS(SELECT 1 FROM webpoc.LookupMaster m JOIN @bindings b ON b.LookupId=m.LookupId WHERE m.MasterId<>b.MasterId)
    THROW 50000,'Review the conflicting Sales Invoice lookup mapping.',1;
INSERT webpoc.LookupMaster(LookupId,MasterId)
SELECT b.LookupId,b.MasterId FROM @bindings b WHERE NOT EXISTS(SELECT 1 FROM webpoc.LookupMaster m WHERE m.LookupId=b.LookupId);

-- FrmAccountMaster Location: the invoice buyer help filters on it by the against form (W local, O central, C foreign, N all).
EXEC sys.sp_executesql N'CREATE OR ALTER VIEW webpoc.LookupCustomerAccountLocationSource AS
 SELECT CAST(''W'' AS varchar(1)) AS Code,CAST(''Local'' AS varchar(20)) AS Name
 UNION ALL SELECT ''O'',''Central'' UNION ALL SELECT ''C'',''Out of country'' UNION ALL SELECT ''N'',''All'';';
IF NOT EXISTS(SELECT 1 FROM webpoc.LookupDefinition WHERE Id='customer-account-locations')
BEGIN
    INSERT webpoc.LookupDefinition(Id,Resource,Title,SourceView,KeyColumn,ScopeMode,PageSize)
    VALUES('customer-account-locations','customer-accounts','Select location','LookupCustomerAccountLocationSource','Code','none',25);
    INSERT webpoc.LookupColumn(LookupId,ColumnName,Caption,Position,Width,Visible,Searchable,LabelOrder)
    VALUES('customer-account-locations','Name','Location',1,160,1,1,1);
END;

-- Item groups whose items the Reel invoice item help lists (finished product, service, freight).
EXEC sys.sp_executesql N'CREATE OR ALTER VIEW webpoc.LookupSaleItemGroupSource AS
 SELECT g.Code,g.Name,c.Name AS Category FROM dbo.ItemGroup g JOIN dbo.ItemCat c ON c.Code=g.CatCode
 JOIN dbo.ItemType t ON t.Code=c.Type WHERE c.Type IN (''FM'',''SV'',''FT'');';
IF NOT EXISTS(SELECT 1 FROM webpoc.LookupDefinition WHERE Id='item-master-sale-groups')
BEGIN
    INSERT webpoc.LookupDefinition(Id,Resource,Title,SourceView,KeyColumn,ScopeMode,PageSize)
    VALUES('item-master-sale-groups','item-master','Select product, service or freight group','LookupSaleItemGroupSource','Code','none',25);
    INSERT webpoc.LookupColumn(LookupId,ColumnName,Caption,Position,Width,Visible,Searchable,LabelOrder)
    SELECT 'item-master-sale-groups',ColumnName,Caption,Position,Width,Visible,Searchable,LabelOrder
    FROM webpoc.LookupColumn WHERE LookupId='item-master-groups';
END;
COMMIT;
