-- Sales Invoice (Reel and Sheet): lookups for the paper grids. Deploy after 025 (re-run after any 025 re-run).
-- Shares the sales-invoice-other resource, whose access policy admits any user with a visible Other, Reel or Sheet invoice menu.
-- Mirrors the FrmSaleInvoiceReel / FrmSaleInvoiceSheet help queries (FHPGD_Item, FHPGD_BF, FHPGD_GSM, FHPGD_SizeUnit,
-- FHP_ItemType, grain list, FHPGD_Reel and FHPGD_BundleNo) and widens the reference-invoice help to every sale type.
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET NUMERIC_ROUNDABORT OFF;
SET XACT_ABORT ON;
SET LOCK_TIMEOUT 10000;
BEGIN TRAN;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource='webpoc-value-help-008',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=10000;
IF @lock<0 THROW 50000,'Could not acquire lookup deployment lock.',1;
IF OBJECT_ID('webpoc.LookupFilter') IS NULL OR NOT EXISTS(SELECT 1 FROM webpoc.LookupDefinition WHERE Id='sio-ref-invoices')
 THROW 50000,'Deploy 025 before the Reel and Sheet invoice lookups.',1;

-- FHP_RefInvNo: Other filters SaleType O, Sheet S, Reel any type of the buyer and voucher; the client passes sale-type.
EXEC sys.sp_executesql N'
CREATE OR ALTER VIEW webpoc.LookupInvoiceReferenceSource AS
 SELECT s.DocId AS Code,ISNULL(s.RecId,'''')+''-''+ISNULL(s.Site_Code,'''') AS InvoiceNo,s.V_Type AS VoucherType,
        CONVERT(varchar(11),s.V_Date,106) AS InvoiceDate,s.PartyCode,ISNULL(s.SaleType,'''') AS SaleType
 FROM dbo.Sale s;';
-- FHPGD_Item (Reel): finished, service and freight items listed for the site.
EXEC sys.sp_executesql N'
CREATE OR ALTER VIEW webpoc.LookupInvoiceReelItemSource AS
 SELECT Code,Name,ManualCode,SKU,ItemType,SiteList FROM dbo.ItemMast
 WHERE ISNULL(ActiveYN,''Y'')=''Y'' AND ISNULL(ItemNature,'''')<>''N'' AND ItemType IN (''FM'',''SV'',''FT'');';
-- FHPGD_Item (Sheet): finished items only.
EXEC sys.sp_executesql N'
CREATE OR ALTER VIEW webpoc.LookupInvoiceSheetItemSource AS
 SELECT Code,Name,ManualCode,SKU,SiteList FROM dbo.ItemMast
 WHERE ISNULL(ActiveYN,''Y'')=''Y'' AND ISNULL(ItemNature,'''')<>''N'' AND ItemType=''FM'';';
EXEC sys.sp_executesql N'
CREATE OR ALTER VIEW webpoc.LookupInvoiceBFSource AS SELECT Code,Name FROM dbo.BFMast;';
EXEC sys.sp_executesql N'
CREATE OR ALTER VIEW webpoc.LookupInvoiceGSMSource AS SELECT Code,Name FROM dbo.GSMMast;';
EXEC sys.sp_executesql N'
CREATE OR ALTER VIEW webpoc.LookupInvoiceSizeUnitSource AS
 SELECT CAST(''MM'' AS varchar(6)) AS Code,CAST(''MM'' AS varchar(10)) AS Name UNION ALL SELECT ''Inch'',''Inch'' UNION ALL SELECT ''CM'',''CM'';';
EXEC sys.sp_executesql N'
CREATE OR ALTER VIEW webpoc.LookupInvoiceGrainSource AS
 SELECT CAST(''S'' AS varchar(1)) AS Code,CAST(''Short'' AS varchar(10)) AS Name UNION ALL SELECT ''L'',''Long'';';
EXEC sys.sp_executesql N'
CREATE OR ALTER VIEW webpoc.LookupInvoiceItemTypeSource AS
 SELECT CAST(''P'' AS varchar(1)) AS Code,CAST(''Reel'' AS varchar(10)) AS Name UNION ALL SELECT ''S'',''Sheet'';';
-- FHPGD_Reel: owned production or sale-return reels with a balance that no document has issued yet. Rows without a reel
-- number cannot be told apart (one sale return holds many), so they are invoiced as Fresh instead of picked. Windows reads
-- Prod_StockDetail when production entries exist there (or nowhere), otherwise Stock (FRetProductionTableRecord).
EXEC sys.sp_executesql N'
CREATE OR ALTER VIEW webpoc.LookupInvoiceReelStockSource AS
 WITH Mode AS (
  SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.Prod_Stock p JOIN dbo.Voucher_Type v ON v.V_Type=p.V_Type WHERE v.Category IN (''DLYP'',''DLYPS''))
    OR NOT EXISTS(SELECT 1 FROM dbo.Stock p JOIN dbo.Voucher_Type v ON v.V_Type=p.V_Type WHERE v.Category IN (''DLYP'',''DLYPS''))
    THEN 1 ELSE 0 END AS Production),
 Reels AS (
  SELECT st.DocId,st.ReelNo,st.ItemCode,st.BF,st.GSM,st.SizeReel,st.SizeUnit,st.RecQty,st.IssueQty,st.OwnYN,st.V_Type,st.Site_Code
  FROM dbo.Prod_StockDetail st WHERE (SELECT Production FROM Mode)=1
    AND NOT EXISTS(SELECT 1 FROM dbo.Prod_StockDetail s1 WHERE s1.ReelFromDocId=st.DocId AND s1.ReelNo=st.ReelNo)
  UNION ALL
  SELECT st.DocId,st.ReelNo,st.ItemCode,st.BF,st.GSM,st.SizeReel,st.SizeUnit,st.RecQty,st.IssueQty,st.OwnYN,st.V_Type,st.Site_Code
  FROM dbo.Stock st WHERE (SELECT Production FROM Mode)=0
    AND NOT EXISTS(SELECT 1 FROM dbo.Stock s1 WHERE s1.ReelFromDocId=st.DocId AND s1.ReelNo=st.ReelNo))
 SELECT CAST(RTRIM(r.DocId)+''/''+RTRIM(r.ReelNo) AS varchar(40)) AS Code,r.ReelNo,
        r.ItemCode,ISNULL(i.Name,'''') AS ItemName,ISNULL(r.BF,'''') AS BFCode,ISNULL(b.Name,'''') AS BFName,
        ISNULL(r.GSM,'''') AS GSMCode,ISNULL(g.Name,'''') AS GSMName,
        CONVERT(varchar(20),CONVERT(decimal(18,3),ISNULL(r.SizeReel,0))) AS Size,ISNULL(r.SizeUnit,'''') AS SizeUnit,
        CONVERT(decimal(18,3),ISNULL(r.RecQty,0)-ISNULL(r.IssueQty,0)) AS Weight,r.Site_Code
 FROM Reels r LEFT JOIN dbo.ItemMast i ON i.Code=r.ItemCode LEFT JOIN dbo.BFMast b ON b.Code=r.BF
 LEFT JOIN dbo.GSMMast g ON g.Code=r.GSM
 WHERE ISNULL(r.OwnYN,''N'')<>''N'' AND ISNULL(r.ReelNo,'''')<>'''' AND ISNULL(r.RecQty,0)-ISNULL(r.IssueQty,0)>0
   AND r.V_Type IN (SELECT V_Type FROM dbo.Voucher_Type WHERE Category IN (''DLYP'',''SLRTN''));';
-- FHPGD_BundleNo: owned sheet-production or sale-return bundles in Stock with a number and a balance not yet issued.
EXEC sys.sp_executesql N'
CREATE OR ALTER VIEW webpoc.LookupInvoiceBundleStockSource AS
 SELECT CAST(RTRIM(st.DocId)+''/''+RTRIM(st.ReelNo) AS varchar(40)) AS Code,st.ReelNo AS BundleNo,st.ItemCode,
        ISNULL(i.Name,'''') AS ItemName,ISNULL(st.GSM,'''') AS GSMCode,ISNULL(g.Name,'''') AS GSMName,
        CONVERT(varchar(20),CONVERT(decimal(18,3),ISNULL(st.SizeReel,0))) AS Width,
        CONVERT(varchar(20),CONVERT(decimal(18,3),ISNULL(st.SizeHeight,0))) AS Height,ISNULL(st.SizeUnit,'''') AS SizeUnit,
        CONVERT(varchar(20),CONVERT(bigint,ISNULL(st.Sheets,0))) AS Sheets,CONVERT(varchar(20),CONVERT(bigint,ISNULL(st.RimPerBndl,0))) AS Reams,
        CONVERT(bigint,ISNULL(st.Reel,0)) AS Bundles,CONVERT(decimal(18,3),ISNULL(st.RecQty,0)-ISNULL(st.IssueQty,0)) AS Weight,st.Site_Code
 FROM dbo.Stock st LEFT JOIN dbo.ItemMast i ON i.Code=st.ItemCode LEFT JOIN dbo.GSMMast g ON g.Code=st.GSM
 WHERE ISNULL(st.OwnYN,''N'')<>''N'' AND ISNULL(st.ReelNo,'''')<>'''' AND ISNULL(st.RecQty,0)-ISNULL(st.IssueQty,0)>0
   AND st.V_Type IN (SELECT V_Type FROM dbo.Voucher_Type WHERE Category IN (''DLYPS'',''SLRTN''))
   AND NOT EXISTS(SELECT 1 FROM dbo.Stock s1 WHERE s1.ReelFromDocId=st.DocId AND s1.ReelNo=st.ReelNo);';

DECLARE @definitions TABLE(Id varchar(60),Title nvarchar(100),SourceView sysname,ScopeMode varchar(10),ScopeColumn sysname NULL);
INSERT @definitions VALUES
 ('sir-items',N'Select item','LookupInvoiceReelItemSource','strict','SiteList'),
 ('sis-items',N'Select item','LookupInvoiceSheetItemSource','strict','SiteList'),
 ('sip-bf',N'Select BF','LookupInvoiceBFSource','none',NULL),
 ('sip-gsm',N'Select GSM','LookupInvoiceGSMSource','none',NULL),
 ('sip-size-units',N'Select unit','LookupInvoiceSizeUnitSource','none',NULL),
 ('sip-grains',N'Select grain','LookupInvoiceGrainSource','none',NULL),
 ('sip-item-types',N'Select item type','LookupInvoiceItemTypeSource','none',NULL),
 ('sir-reels',N'Select reel from stock','LookupInvoiceReelStockSource','code','Site_Code'),
 ('sis-bundles',N'Select bundle from stock','LookupInvoiceBundleStockSource','code','Site_Code');
DELETE f FROM webpoc.LookupFilter f JOIN @definitions d ON d.Id=f.LookupId;
DELETE c FROM webpoc.LookupColumn c JOIN @definitions d ON d.Id=c.LookupId;
DELETE l FROM webpoc.LookupDefinition l JOIN @definitions d ON d.Id=l.Id
 WHERE NOT EXISTS(SELECT 1 FROM webpoc.LookupField f WHERE f.LookupId=l.Id);
UPDATE l SET Resource='sales-invoice-other',Title=d.Title,SourceView=d.SourceView,KeyColumn='Code',
  ScopeMode=d.ScopeMode,ScopeColumn=d.ScopeColumn,LabelSeparator=N' | ',PageSize=25,Enabled=1
FROM webpoc.LookupDefinition l JOIN @definitions d ON d.Id=l.Id;
INSERT webpoc.LookupDefinition(Id,Resource,Title,SourceView,KeyColumn,ScopeMode,ScopeColumn,LabelSeparator,PageSize)
SELECT d.Id,'sales-invoice-other',d.Title,d.SourceView,'Code',d.ScopeMode,d.ScopeColumn,N' | ',25
FROM @definitions d WHERE NOT EXISTS(SELECT 1 FROM webpoc.LookupDefinition WHERE Id=d.Id);

DECLARE @columns TABLE(LookupId varchar(60),ColumnName sysname,Caption nvarchar(100),Position int,Width int,Visible bit,LabelOrder int NULL);
INSERT @columns VALUES
 ('sir-items','Name',N'Name',1,200,1,1),('sir-items','ManualCode',N'Code',2,100,1,NULL),('sir-items','SKU',N'SKU',3,80,1,NULL),
 ('sir-items','ItemType',N'Type',4,60,1,NULL),
 ('sis-items','Name',N'Name',1,200,1,1),('sis-items','ManualCode',N'Code',2,100,1,NULL),('sis-items','SKU',N'SKU',3,80,1,NULL),
 ('sip-bf','Name',N'Name',1,100,1,1),
 ('sip-gsm','Name',N'Name',1,100,1,1),
 ('sip-size-units','Name',N'Unit',1,100,1,1),
 ('sip-grains','Name',N'Grain',1,100,1,1),
 ('sip-item-types','Name',N'Item Type',1,100,1,1),
 ('sir-reels','ReelNo',N'Reel No.',1,150,1,1),('sir-reels','ItemName',N'Item',2,180,1,NULL),('sir-reels','BFName',N'BF',3,50,1,NULL),
 ('sir-reels','GSMName',N'GSM',4,50,1,NULL),('sir-reels','Size',N'Size',5,80,1,NULL),('sir-reels','SizeUnit',N'Unit',6,50,1,NULL),
 ('sir-reels','Weight',N'Weight',7,90,1,NULL),
 ('sis-bundles','BundleNo',N'Bndl No.',1,150,1,1),('sis-bundles','ItemName',N'Item',2,180,1,NULL),('sis-bundles','GSMName',N'GSM',3,50,1,NULL),
 ('sis-bundles','Width',N'Width',4,80,1,NULL),('sis-bundles','Height',N'Height',5,80,1,NULL),('sis-bundles','SizeUnit',N'Unit',6,50,1,NULL),
 ('sis-bundles','Sheets',N'No. Of Sheets',7,90,1,NULL),('sis-bundles','Reams',N'Reams/Bndl',8,80,1,NULL),
 ('sis-bundles','Bundles',N'Bundles',9,70,1,NULL),('sis-bundles','Weight',N'Weight',10,90,1,NULL);
INSERT webpoc.LookupColumn(LookupId,ColumnName,Caption,Position,Width,Visible,Searchable,LabelOrder)
SELECT LookupId,ColumnName,Caption,Position,Width,Visible,1,LabelOrder FROM @columns;

-- Optional dependent filters: the stock help narrows by whatever the row already specifies, as Windows does.
DECLARE @filters TABLE(LookupId varchar(60),Name varchar(30),ColumnName sysname,Required bit);
INSERT @filters VALUES
 ('sir-reels','item','ItemCode',0),('sir-reels','bf','BFCode',0),('sir-reels','gsm','GSMCode',0),
 ('sir-reels','size','Size',0),('sir-reels','unit','SizeUnit',0),
 ('sis-bundles','item','ItemCode',0),('sis-bundles','gsm','GSMCode',0),('sis-bundles','width','Width',0),
 ('sis-bundles','height','Height',0),('sis-bundles','unit','SizeUnit',0),('sis-bundles','sheets','Sheets',0),
 ('sis-bundles','reams','Reams',0);
INSERT webpoc.LookupFilter(LookupId,Name,ColumnName,Required) SELECT LookupId,Name,ColumnName,Required FROM @filters;
DELETE webpoc.LookupFilter WHERE LookupId='sio-ref-invoices' AND Name='sale-type';
INSERT webpoc.LookupFilter(LookupId,Name,ColumnName,Required) VALUES('sio-ref-invoices','sale-type','SaleType',0);
COMMIT;
SELECT @@TRANCOUNT AS OpenTransactions;
