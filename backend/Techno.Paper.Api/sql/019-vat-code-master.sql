-- Deploy explicitly to an approved development business database. Run after 013.
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET NUMERIC_ROUNDABORT OFF;
SET XACT_ABORT ON;
SET LOCK_TIMEOUT 5000;
BEGIN TRANSACTION;
IF DB_NAME()<>'EcoTech_main' OR COL_LENGTH('webpoc.MasterField','MaxLength') IS NULL
    THROW 50000,'Deploy 013 in the approved development database first.',1;

DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource='webpoc-simple-masters-011',@LockMode='Exclusive',
    @LockOwner='Transaction',@LockTimeout=5000;
IF @lock<0 THROW 50000,'Could not acquire master deployment lock.',1;

DECLARE @vat int=OBJECT_ID('dbo.VatCodeMast','U');
IF @vat IS NULL OR COL_LENGTH('dbo.ItemMast','VatCode') IS NULL OR NOT EXISTS(
    SELECT 1 FROM sys.indexes i JOIN sys.index_columns ic ON ic.object_id=i.object_id AND ic.index_id=i.index_id
    JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id
    WHERE i.object_id=@vat AND i.is_primary_key=1 AND i.is_disabled=0 AND ic.key_ordinal=1
      AND c.name='Code' AND TYPE_NAME(c.user_type_id)='varchar' AND c.max_length=6
      AND NOT EXISTS(SELECT 1 FROM sys.index_columns k WHERE k.object_id=i.object_id
          AND k.index_id=i.index_id AND k.key_ordinal>1))
    THROW 50000,'VAT Code Master requires the legacy Code primary key and Item VAT reference.',1;
IF NOT EXISTS(SELECT 1 FROM sys.columns WHERE object_id=@vat AND name='Name'
        AND ((TYPE_NAME(user_type_id)='varchar' AND max_length BETWEEN 35 AND 4000)
          OR (TYPE_NAME(user_type_id)='nvarchar' AND max_length BETWEEN 70 AND 4000)))
   OR NOT EXISTS(SELECT 1 FROM sys.columns WHERE object_id=@vat AND name='ManualCode'
        AND ((TYPE_NAME(user_type_id) IN ('varchar','char') AND max_length BETWEEN 10 AND 4000)
          OR (TYPE_NAME(user_type_id) IN ('nvarchar','nchar') AND max_length BETWEEN 20 AND 4000)))
   OR (SELECT COUNT(*) FROM sys.columns WHERE object_id=@vat
        AND name IN ('U_Name','U_EntDt','U_AE','Transfered'))<>4
   OR EXISTS(SELECT 1 FROM sys.columns WHERE object_id=@vat
        AND name NOT IN ('Code','Name','ManualCode','U_Name','U_EntDt','U_AE')
        AND is_nullable=0 AND default_object_id=0 AND is_identity=0 AND is_computed=0
        AND system_type_id<>189 AND generated_always_type=0)
   OR EXISTS(SELECT 1 FROM sys.foreign_keys WHERE referenced_object_id=@vat
        AND (delete_referential_action<>0 OR is_disabled=1))
    THROW 50000,'VAT master field or reference shape requires review.',1;

IF COL_LENGTH('dbo.VatCodeMast','WebPocVersion') IS NULL
BEGIN
    IF EXISTS(SELECT 1 FROM sys.columns WHERE object_id=@vat AND system_type_id=189)
        THROW 50000,'VAT master already has a different rowversion column.',1;
    ALTER TABLE dbo.VatCodeMast ADD WebPocVersion rowversion;
END;
IF NOT EXISTS(SELECT 1 FROM sys.columns WHERE object_id=@vat AND name='WebPocVersion' AND system_type_id=189)
    THROW 50000,'VAT master concurrency column is incompatible.',1;
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=@vat AND name='UX_webpoc_VatCodeMast_Name')
BEGIN
    IF EXISTS(SELECT Name FROM dbo.VatCodeMast WHERE Name IS NOT NULL GROUP BY Name HAVING COUNT(*)>1)
        THROW 50000,'Duplicate VAT master names require owner review; no data was repaired.',1;
    CREATE UNIQUE INDEX UX_webpoc_VatCodeMast_Name ON dbo.VatCodeMast(Name) WHERE Name IS NOT NULL;
END;

IF NOT EXISTS(SELECT 1 FROM webpoc.MasterRegistration WHERE Id='vat-codes')
BEGIN
    INSERT INTO webpoc.MasterRegistration(Id) VALUES('vat-codes');
    INSERT INTO webpoc.MasterDefinition(MasterId,Revision,Title,TableName,KeyColumn,NameColumn,
        MenuModule,MenuName,Handler,PublishedBy,Scope)
    VALUES('vat-codes',1,'Vat Code Master','VatCodeMast','Code','Name','Master','MnuVatCodeMaster',
        'single-field',SUSER_SNAME(),'global');
    INSERT INTO webpoc.MasterField(MasterId,Revision,ColumnName,Label,Position,Required,MaxLength)
    VALUES('vat-codes',1,'Name','Name',1,1,35),('vat-codes',1,'ManualCode','VAT Code',2,1,10);
    UPDATE webpoc.MasterRegistration SET ActiveRevision=1 WHERE Id='vat-codes';
END;
COMMIT;
