-- Sales Invoice: posting-account lookup for the header structure's Show and account-split dialogs. Deploy after 025.
-- Mirrors FrmStructure / FrmStructureMA FHPGD_Account: "Select SubCode,Name,ManualCode From SubGroup Where SiteList Like
-- '%|site|%' Order By Name". The server re-resolves every chosen account through this definition before calculating or saving.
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
IF OBJECT_ID('webpoc.LookupFilter') IS NULL OR NOT EXISTS(SELECT 1 FROM webpoc.LookupDefinition WHERE Id='sio-buyers')
 THROW 50000,'Deploy 025 before the Sales Invoice account lookup.',1;

EXEC sys.sp_executesql N'
CREATE OR ALTER VIEW webpoc.LookupInvoiceAccountSource AS
 SELECT SubCode AS Code,Name,ManualCode,SiteList FROM dbo.SubGroup;';

DELETE webpoc.LookupFilter WHERE LookupId='sio-accounts';
DELETE webpoc.LookupColumn WHERE LookupId='sio-accounts';
IF EXISTS(SELECT 1 FROM webpoc.LookupDefinition WHERE Id='sio-accounts')
 UPDATE webpoc.LookupDefinition SET Resource='sales-invoice-other',Title=N'Select posting account',SourceView='LookupInvoiceAccountSource',
   KeyColumn='Code',ScopeMode='strict',ScopeColumn='SiteList',LabelSeparator=N' | ',PageSize=25,Enabled=1
 WHERE Id='sio-accounts';
ELSE
 INSERT webpoc.LookupDefinition(Id,Resource,Title,SourceView,KeyColumn,ScopeMode,ScopeColumn,LabelSeparator,PageSize)
 VALUES('sio-accounts','sales-invoice-other',N'Select posting account','LookupInvoiceAccountSource','Code','strict','SiteList',N' | ',25);
INSERT webpoc.LookupColumn(LookupId,ColumnName,Caption,Position,Width,Visible,Searchable,LabelOrder) VALUES
 ('sio-accounts','Name',N'Name',1,200,1,1,1),
 ('sio-accounts','ManualCode',N'Code',2,100,1,1,NULL);
COMMIT;
SELECT @@TRANCOUNT AS OpenTransactions;
