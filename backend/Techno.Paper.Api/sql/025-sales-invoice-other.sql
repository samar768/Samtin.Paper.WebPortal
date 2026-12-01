-- Sales Invoice (Other): configurable lookups with dependent filters. Deploy after 010 and 023.
-- Adds: strict site-list scope (Windows "SiteList Like '%|site|%'"), webpoc.LookupFilter,
-- reviewed source views mirroring FrmSaleInvoiceOther help queries, and the sales-invoice-other definitions.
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
IF OBJECT_ID('webpoc.LookupColumn') IS NULL OR OBJECT_ID('webpoc.LookupSalesYesNoSource') IS NULL
 THROW 50000,'Deploy 008 and 010 before the Sales Invoice lookups.',1;

-- Strict site membership: NULL or empty SiteList is not available, exactly as the Windows help queries.
DECLARE @ddl nvarchar(max), @name sysname;
SELECT @name=cc.name FROM sys.check_constraints cc
WHERE cc.parent_object_id=OBJECT_ID('webpoc.LookupDefinition')
  AND cc.parent_column_id=COLUMNPROPERTY(OBJECT_ID('webpoc.LookupDefinition'),'ScopeMode','ColumnId')
  AND cc.definition NOT LIKE '%strict%';
IF @name IS NOT NULL
BEGIN
 SET @ddl=N'ALTER TABLE webpoc.LookupDefinition DROP CONSTRAINT '+QUOTENAME(@name);
 EXEC sys.sp_executesql @ddl;
 ALTER TABLE webpoc.LookupDefinition ADD CONSTRAINT CK_Lookup_ScopeMode CHECK(ScopeMode IN ('list','strict','code','none'));
END;
IF EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID('webpoc.LookupDefinition')
 AND name='CK_Lookup_Scope' AND definition NOT LIKE '%strict%')
BEGIN
 ALTER TABLE webpoc.LookupDefinition DROP CONSTRAINT CK_Lookup_Scope;
 ALTER TABLE webpoc.LookupDefinition ADD CONSTRAINT CK_Lookup_Scope CHECK(
   (ScopeMode='none' AND ScopeColumn IS NULL) OR (ScopeMode IN ('list','strict','code') AND ScopeColumn IS NOT NULL));
END;

-- Dependent filters: the client supplies a value per named filter; the server applies equality on the reviewed column.
IF OBJECT_ID('webpoc.LookupFilter') IS NULL
 CREATE TABLE webpoc.LookupFilter(
  LookupId varchar(60) NOT NULL REFERENCES webpoc.LookupDefinition(Id),
  Name varchar(30) NOT NULL CHECK(Name NOT LIKE '%[^a-z0-9-]%' AND LEN(Name) BETWEEN 1 AND 30),
  ColumnName sysname NOT NULL,
  Required bit NOT NULL,
  CONSTRAINT PK_LookupFilter PRIMARY KEY(LookupId,Name));

-- FHP_Party: Customer/Agent, active, location eligible for the Against Form (W local, O central, C foreign, N all).
EXEC sys.sp_executesql N'
CREATE OR ALTER VIEW webpoc.LookupInvoiceBuyerSource AS
 SELECT s.SubCode AS Code,s.Name,s.ManualCode,ISNULL(c.CityName,'''') AS City,ISNULL(d.Name,'''') AS Distributor,
        dc.CityName AS DistributorCity,s.SiteList,f.FormScope
 FROM dbo.SubGroup s
 LEFT JOIN dbo.City c ON c.CityCode=s.CityCode
 LEFT JOIN dbo.SubGroup d ON d.SubCode=s.Distributor
 LEFT JOIN dbo.City dc ON dc.CityCode=d.CityCode
 JOIN (SELECT CAST(''LOCAL'' AS varchar(14)) AS FormScope,CAST(''W'' AS varchar(1)) AS Location
       UNION ALL SELECT ''CENTRAL'',''O'' UNION ALL SELECT ''OUT OF COUNTRY'',''C'') f
   ON ISNULL(s.Location,'''') IN (f.Location,''N'')
 WHERE s.Nature IN (''Customer'',''Agent'') AND ISNULL(s.ActiveYN,''Y'')<>''N'';';
-- FHP_PartyAddress
EXEC sys.sp_executesql N'
CREATE OR ALTER VIEW webpoc.LookupInvoiceAddressSource AS
 SELECT a.Code,a.SubCode,a.ContactPerson,ISNULL(c.CityName,'''') AS CityName,a.ADD1 AS Address1,a.ADD2 AS Address2
 FROM dbo.AddressBook a LEFT JOIN dbo.City c ON c.CityCode=a.CityCode;';
-- FHP_Transporter and FHP_Consignee / FHP_DeliveryAt (no active filter in Windows)
EXEC sys.sp_executesql N'
CREATE OR ALTER VIEW webpoc.LookupInvoiceTransporterSource AS
 SELECT s.SubCode AS Code,s.Name,ISNULL(c.CityName,'''') AS CityName,s.ManualCode,s.SiteList
 FROM dbo.SubGroup s LEFT JOIN dbo.City c ON c.CityCode=s.CityCode WHERE s.Nature=''Transporter'';';
EXEC sys.sp_executesql N'
CREATE OR ALTER VIEW webpoc.LookupInvoiceCustomerSource AS
 SELECT s.SubCode AS Code,s.Name,ISNULL(c.CityName,'''') AS CityName,s.ManualCode,s.SiteList
 FROM dbo.SubGroup s LEFT JOIN dbo.City c ON c.CityCode=s.CityCode WHERE s.Nature IN (''Customer'',''Agent'');';
IF OBJECT_ID('webpoc.LookupInvoicePartySource','V') IS NOT NULL DROP VIEW webpoc.LookupInvoicePartySource;
-- FHP_City
EXEC sys.sp_executesql N'
CREATE OR ALTER VIEW webpoc.LookupInvoiceCitySource AS
 SELECT CityCode AS Code,CityName,State FROM dbo.City;';
-- FHP_Godown
EXEC sys.sp_executesql N'
CREATE OR ALTER VIEW webpoc.LookupInvoiceGodownSource AS
 SELECT GodCode AS Code,GodName,Site_Code FROM dbo.GodownMast;';
-- FHP_AgtForm: forms applied to the voucher, site eligible; Edit narrows by the buyer location.
EXEC sys.sp_executesql N'
CREATE OR ALTER VIEW webpoc.LookupInvoiceFormSource AS
 SELECT v.V_Type AS VoucherType,f.Form_Code AS Code,f.Form_Desc AS Name,f.Tax_Per AS TaxPer,f.L_C AS Location,
        ISNULL(a.Name,'''') AS PostingAccount,f.SiteList
 FROM dbo.TaxForms f
 JOIN dbo.Voucher_Type v ON CHARINDEX(''''''''+f.Form_Code+'''''''',ISNULL(v.FormApplied,''''''''''''))>0
 LEFT JOIN dbo.SubGroup a ON a.SubCode=f.PostAccount
 WHERE v.Category IN (''INV'',''INVW'');';
-- FHP_GateIn: open loading entries. Windows lists one row per weighment item; the reference is the gate entry.
EXEC sys.sp_executesql N'
CREATE OR ALTER VIEW webpoc.LookupInvoiceGateSource AS
 SELECT g.DocId AS Code,ISNULL(g.RecId,'''')+''-''+ISNULL(g.Site_Code,'''') AS GateNo,ISNULL(p.Name,'''') AS PartyName,
        ISNULL(t.Name,'''') AS TransporterName,g.VehicleNo,ISNULL(w.ItemName,'''') AS ItemName
 FROM dbo.GateInOut g
 LEFT JOIN dbo.SubGroup p ON p.SubCode=g.PartyCode
 LEFT JOIN dbo.SubGroup t ON t.SubCode=g.Transporter
 OUTER APPLY (SELECT TOP (1) i.Name AS ItemName FROM dbo.Weightment x JOIN dbo.ItemMast i ON i.Code=x.ItemCode
              WHERE x.GIDocId=g.DocId ORDER BY i.Name) w
 WHERE ISNULL(g.LoadUnLoad,'''')=''L'' AND ISNULL(g.GateOutBy,'''')='''';';
-- FHP_Policy: Sale.PolicyNo stores the policy name.
EXEC sys.sp_executesql N'
CREATE OR ALTER VIEW webpoc.LookupInvoicePolicySource AS
 SELECT Name AS Code,Name,InsurancePer FROM dbo.PolicyMast WHERE NULLIF(Name,'''') IS NOT NULL;';
-- FHP_RefInvNo: Other invoices of the same buyer and voucher.
EXEC sys.sp_executesql N'
CREATE OR ALTER VIEW webpoc.LookupInvoiceReferenceSource AS
 SELECT s.DocId AS Code,ISNULL(s.RecId,'''')+''-''+ISNULL(s.Site_Code,'''') AS InvoiceNo,s.V_Type AS VoucherType,
        CONVERT(varchar(11),s.V_Date,106) AS InvoiceDate,s.PartyCode
 FROM dbo.Sale s WHERE s.SaleType=''O'';';
-- FHPGD_Item
EXEC sys.sp_executesql N'
CREATE OR ALTER VIEW webpoc.LookupInvoiceOtherItemSource AS
 SELECT Code,Name,ManualCode,SKU,SiteList FROM dbo.ItemMast
 WHERE ISNULL(ActiveYN,''Y'')=''Y'' AND ISNULL(ItemNature,'''')<>''N'';';
-- FHP_Excise
EXEC sys.sp_executesql N'
CREATE OR ALTER VIEW webpoc.LookupInvoiceExciseSource AS
 SELECT CAST(''I'' AS varchar(1)) AS Code,CAST(''Input'' AS varchar(15)) AS Name
 UNION ALL SELECT ''N'',''Not Applicable'';';

DECLARE @definitions TABLE(Id varchar(60),Title nvarchar(100),SourceView sysname,ScopeMode varchar(10),ScopeColumn sysname NULL);
INSERT @definitions VALUES
 ('sio-buyers',N'Select buyer','LookupInvoiceBuyerSource','strict','SiteList'),
 ('sio-addresses',N'Select buyer address','LookupInvoiceAddressSource','none',NULL),
 ('sio-transporters',N'Select transporter','LookupInvoiceTransporterSource','strict','SiteList'),
 ('sio-consignees',N'Select consignee','LookupInvoiceCustomerSource','strict','SiteList'),
 ('sio-delivery',N'Select delivery at','LookupInvoiceCustomerSource','strict','SiteList'),
 ('sio-cities',N'Select place','LookupInvoiceCitySource','none',NULL),
 ('sio-godowns',N'Select godown','LookupInvoiceGodownSource','code','Site_Code'),
 ('sio-forms',N'Select against form','LookupInvoiceFormSource','strict','SiteList'),
 ('sio-gates',N'Select gate entry','LookupInvoiceGateSource','none',NULL),
 ('sio-policies',N'Select insurance policy','LookupInvoicePolicySource','none',NULL),
 ('sio-ref-invoices',N'Select reference invoice','LookupInvoiceReferenceSource','none',NULL),
 ('sio-items',N'Select item','LookupInvoiceOtherItemSource','strict','SiteList'),
 ('sio-excise',N'Select excise','LookupInvoiceExciseSource','none',NULL),
 ('sio-yes-no',N'Select Yes or No','LookupSalesYesNoSource','none',NULL);
-- Reapplying restores the reviewed Windows layouts for these Sales Invoice (Other) lookups only.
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
 ('sio-buyers','Name',N'Name',1,200,1,1),('sio-buyers','ManualCode',N'Code',2,100,1,NULL),('sio-buyers','City',N'City',3,100,1,2),
 ('sio-buyers','Distributor',N'Distributor',4,200,1,NULL),('sio-buyers','DistributorCity',N'DCity',5,100,1,NULL),
 ('sio-addresses','Code',N'CD',1,40,1,1),('sio-addresses','ContactPerson',N'Contact Person',2,150,1,2),
 ('sio-addresses','CityName',N'CityName',3,150,1,NULL),('sio-addresses','Address1',N'Address 1',4,200,1,NULL),
 ('sio-addresses','Address2',N'Address 2',5,200,1,NULL),
 ('sio-transporters','Name',N'Name',1,200,1,1),('sio-transporters','CityName',N'CityName',2,150,1,NULL),
 ('sio-transporters','ManualCode',N'Code',3,100,1,NULL),
 ('sio-consignees','Name',N'Name',1,200,1,1),('sio-consignees','CityName',N'CityName',2,150,1,2),
 ('sio-consignees','ManualCode',N'Code',3,100,1,NULL),
 ('sio-delivery','Name',N'Name',1,200,1,1),('sio-delivery','CityName',N'CityName',2,150,1,2),
 ('sio-delivery','ManualCode',N'Code',3,100,1,NULL),
 ('sio-cities','CityName',N'Name',1,200,1,1),('sio-cities','State',N'State',2,200,1,NULL),
 ('sio-godowns','GodName',N'Name',1,200,1,1),
 ('sio-forms','Name',N'Name',1,200,1,1),('sio-forms','TaxPer',N'Per',2,100,1,NULL),('sio-forms','Location',N'Location',3,150,1,NULL),
 ('sio-forms','PostingAccount',N'PostingAc',4,200,1,NULL),
 ('sio-gates','GateNo',N'Gate No.',1,120,1,1),('sio-gates','PartyName',N'Party',2,200,1,NULL),
 ('sio-gates','TransporterName',N'Transporter',3,200,1,NULL),('sio-gates','VehicleNo',N'Vehicle No.',4,110,1,NULL),
 ('sio-gates','ItemName',N'Item Name',5,200,1,NULL),
 ('sio-policies','Name',N'Name',1,250,1,1),('sio-policies','InsurancePer',N'InsurancePer',2,100,1,NULL),
 ('sio-ref-invoices','InvoiceNo',N'Invoice No.',1,110,1,1),('sio-ref-invoices','VoucherType',N'Type',2,90,1,NULL),
 ('sio-ref-invoices','InvoiceDate',N'Date',3,100,1,NULL),
 ('sio-items','Name',N'Name',1,200,1,1),('sio-items','ManualCode',N'Code',2,100,1,NULL),('sio-items','SKU',N'SKU',3,80,1,NULL),
 ('sio-excise','Name',N'Name',1,100,1,1),
 ('sio-yes-no','Name',N'Name',1,100,1,1);
INSERT webpoc.LookupColumn(LookupId,ColumnName,Caption,Position,Width,Visible,Searchable,LabelOrder)
SELECT LookupId,ColumnName,Caption,Position,Width,Visible,1,LabelOrder FROM @columns;

DECLARE @filters TABLE(LookupId varchar(60),Name varchar(30),ColumnName sysname,Required bit);
INSERT @filters VALUES
 ('sio-buyers','form-scope','FormScope',1),
 ('sio-addresses','party','SubCode',1),
 ('sio-forms','voucher','VoucherType',1),
 ('sio-forms','location','Location',0),
 ('sio-ref-invoices','party','PartyCode',1),
 ('sio-ref-invoices','voucher','VoucherType',1);
INSERT webpoc.LookupFilter(LookupId,Name,ColumnName,Required) SELECT LookupId,Name,ColumnName,Required FROM @filters;
COMMIT;
SELECT @@TRANCOUNT AS OpenTransactions;
