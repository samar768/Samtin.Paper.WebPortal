-- Deploy explicitly to an approved development transaction database.
SET XACT_ABORT ON;
SET LOCK_TIMEOUT 5000;
BEGIN TRANSACTION;
IF DB_NAME()<>'EcoTech_main' THROW 50000, 'Unapproved POC development database target.', 1;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'webpoc-definition:sales-order',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=5000;
IF @lock<0 THROW 50000, 'Could not acquire deployment lock.', 1;
IF OBJECT_ID(N'webpoc.Field',N'U') IS NULL THROW 50000, 'Deploy the existing POC support schema first.', 1;
IF OBJECT_ID(N'webpoc.TransactionDefinition',N'U') IS NULL
    CREATE TABLE webpoc.TransactionDefinition
    (
        ModelId varchar(60) NOT NULL,
        Revision int NOT NULL,
        Fields nvarchar(max) NOT NULL,
        Rules nvarchar(max) NOT NULL,
        PublishedBy nvarchar(128) NOT NULL,
        PublishedAt datetime2(0) NOT NULL CONSTRAINT DF_TransactionDefinition_PublishedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT PK_TransactionDefinition PRIMARY KEY (ModelId,Revision),
        CONSTRAINT CK_TransactionDefinition_Revision CHECK (Revision > 0)
    );
COMMIT;
