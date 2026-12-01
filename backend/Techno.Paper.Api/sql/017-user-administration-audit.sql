-- Run manually on the approved disposable control database only.
SET XACT_ABORT ON;
SET LOCK_TIMEOUT 5000;
IF DB_NAME() <> 'EcoTech_Comp' OR SCHEMA_ID('webpoc') IS NULL
    THROW 50000, 'Run the user administration audit migration on the approved EcoTech_Comp control database after support setup.', 1;
BEGIN TRANSACTION;
DECLARE @result int;
EXEC @result=sys.sp_getapplock @Resource='webpoc:017-user-administration-audit',
    @LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=5000;
IF @result < 0
BEGIN
    ROLLBACK TRANSACTION;
    RAISERROR('Could not lock the user administration audit migration.',16,1);
    RETURN;
END;
IF OBJECT_ID('webpoc.UserAdministrationAudit','U') IS NULL
    CREATE TABLE webpoc.UserAdministrationAudit (
        Id bigint IDENTITY(1,1) NOT NULL PRIMARY KEY,
        OccurredAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
        Actor varchar(10) NOT NULL,
        Company varchar(2) NOT NULL,
        Site varchar(2) NOT NULL,
        TargetUser varchar(10) NOT NULL,
        Operation varchar(20) NOT NULL,
        BeforeValue nvarchar(max) NULL,
        AfterValue nvarchar(max) NULL
    );
COMMIT TRANSACTION;
