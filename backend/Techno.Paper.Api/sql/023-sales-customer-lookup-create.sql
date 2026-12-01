-- Deploy explicitly to the approved development database after 022.
SET XACT_ABORT ON;
SET LOCK_TIMEOUT 5000;
BEGIN TRANSACTION;
IF DB_NAME()<>'EcoTech_main' THROW 50000,'Use the approved development database.',1;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource='webpoc-simple-masters-011',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=5000;
IF @lock<0 THROW 50000,'Could not acquire the master deployment lock.',1;

IF (SELECT COUNT(*) FROM webpoc.LookupDefinition WHERE Id IN ('parties','consignees','delivery-parties')
    AND Resource='sales-orders' AND SourceView='LookupPartySource' AND KeyColumn='Code'
    AND ScopeMode='list' AND ScopeColumn='SiteList')<>3
    THROW 50000,'Review the Sales party lookups before enabling creation.',1;
IF EXISTS(SELECT 1 FROM webpoc.LookupMaster WHERE LookupId IN ('parties','consignees','delivery-parties') AND MasterId<>'customer-accounts')
    THROW 50000,'Review the conflicting party lookup mapping.',1;

IF COL_LENGTH('dbo.SubGroup','WebPocVersion') IS NULL
    ALTER TABLE dbo.SubGroup ADD WebPocVersion rowversion;
IF NOT EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID('dbo.SubGroup') AND name='WebPocVersion' AND system_type_id=189)
    THROW 50000,'SubGroup has an incompatible concurrency column.',1;
IF ISNULL(OBJECT_DEFINITION(OBJECT_ID('webpoc.CK_MasterDefinition_Handler')),'') NOT LIKE '%''customer-account''%'
BEGIN
    ALTER TABLE webpoc.MasterDefinition DROP CONSTRAINT CK_MasterDefinition_Handler;
    ALTER TABLE webpoc.MasterDefinition ADD CONSTRAINT CK_MasterDefinition_Handler
        CHECK(Handler IN('single-field','environment','item','customer-account'));
END;
IF NOT EXISTS(SELECT 1 FROM webpoc.MasterRegistration WHERE Id='customer-accounts')
BEGIN
    INSERT webpoc.MasterRegistration(Id) VALUES('customer-accounts');
    INSERT webpoc.MasterDefinition(MasterId,Revision,Title,TableName,KeyColumn,NameColumn,MenuModule,MenuName,Handler,PublishedBy,Scope)
    VALUES('customer-accounts',1,'Customer Account','SubGroup','SubCode','Name','Accounts','MnuAccountMaster','customer-account',SUSER_SNAME(),'site');
    UPDATE webpoc.MasterRegistration SET ActiveRevision=1 WHERE Id='customer-accounts';
END;
INSERT webpoc.LookupMaster(LookupId,MasterId)
SELECT Id,'customer-accounts' FROM webpoc.LookupDefinition l
WHERE Id IN ('parties','consignees','delivery-parties')
  AND NOT EXISTS(SELECT 1 FROM webpoc.LookupMaster m WHERE m.LookupId=l.Id);

EXEC sys.sp_executesql N'CREATE OR ALTER VIEW webpoc.LookupCustomerAccountGroupSource AS
 SELECT GroupCode AS Code,GroupName AS Name FROM dbo.AcGroup
 WHERE Nature=''Customer'' AND NULLIF(RTRIM(GroupNature),'''') IS NOT NULL;';
IF NOT EXISTS(SELECT 1 FROM webpoc.LookupDefinition WHERE Id='customer-account-groups')
BEGIN
    INSERT webpoc.LookupDefinition(Id,Resource,Title,SourceView,KeyColumn,ScopeMode,PageSize)
    VALUES('customer-account-groups','customer-accounts','Select customer ledger group','LookupCustomerAccountGroupSource','Code','none',25);
    INSERT webpoc.LookupColumn(LookupId,ColumnName,Caption,Position,Width,Visible,Searchable,LabelOrder)
    VALUES('customer-account-groups','Code','ERP code',0,80,0,1,NULL),
          ('customer-account-groups','Name','Ledger group',1,220,1,1,1);
END;
COMMIT;
