SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource='CounselLinkERP.Phase5B.Authority',
 @LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=8000;
IF @lock<0 THROW 56408,'Authority lock unavailable.',1;

IF EXISTS(SELECT 1 FROM ops.SchemaMigration WHERE VersionKey='004-privileged-auth')
BEGIN
    IF NOT EXISTS(SELECT 1 FROM ops.SchemaMigration WHERE VersionKey='004-privileged-auth'
        AND ScriptSha256=__MIGRATION_SHA256__)
        THROW 56408,'Unexpected privileged authentication receipt.',1;
    COMMIT;
    RETURN;
END;

CREATE TABLE auth.PasskeyEnrollment (
    SessionId uniqueidentifier NOT NULL CONSTRAINT PK_AuthPasskeyEnrollment PRIMARY KEY,
    ExpiresUtc datetime2(3) NOT NULL,
    ClosedUtc datetime2(3) NULL,
    CONSTRAINT FK_AuthPasskeyEnrollment_Session FOREIGN KEY(SessionId) REFERENCES auth.Session(SessionId)
);

CREATE TABLE auth.Passkey (
    CredentialHash binary(32) NOT NULL CONSTRAINT PK_AuthPasskey PRIMARY KEY,
    AccountId uniqueidentifier NOT NULL,
    CredentialId varbinary(1024) NOT NULL,
    CredentialData nvarchar(max) NOT NULL,
    EnrolledUtc datetime2(3) NOT NULL,
    WithdrawnUtc datetime2(3) NULL,
    CONSTRAINT FK_AuthPasskey_Account FOREIGN KEY(AccountId) REFERENCES auth.Account(AccountId),
    CONSTRAINT CK_AuthPasskey_Id CHECK(DATALENGTH(CredentialId)>0 AND CredentialHash=HASHBYTES('SHA2_256',CredentialId)),
    CONSTRAINT CK_AuthPasskey_Data CHECK(ISJSON(CredentialData)=1),
    CONSTRAINT CK_AuthPasskey_Withdrawal CHECK(WithdrawnUtc IS NULL OR WithdrawnUtc>=EnrolledUtc)
);
CREATE INDEX IX_AuthPasskey_Account ON auth.Passkey(AccountId,WithdrawnUtc);

CREATE TABLE auth.PasskeyCeremony (
    CeremonyId uniqueidentifier NOT NULL CONSTRAINT PK_AuthPasskeyCeremony PRIMARY KEY,
    AccountId uniqueidentifier NOT NULL,
    SessionId uniqueidentifier NOT NULL,
    Generation int NOT NULL,
    Operation varchar(48) COLLATE Latin1_General_100_BIN2 NOT NULL,
    Target varchar(96) COLLATE Latin1_General_100_BIN2 NOT NULL,
    CommandDigest binary(32) NOT NULL,
    ExpiresUtc datetime2(3) NOT NULL,
    ProtectedState nvarchar(max) NULL,
    AttemptedUtc datetime2(3) NULL,
    CredentialHash binary(32) NULL,
    ProofExpiresUtc datetime2(3) NULL,
    ConsumedUtc datetime2(3) NULL,
    CONSTRAINT FK_AuthPasskeyCeremony_Account FOREIGN KEY(AccountId) REFERENCES auth.Account(AccountId),
    CONSTRAINT FK_AuthPasskeyCeremony_Session FOREIGN KEY(SessionId) REFERENCES auth.Session(SessionId),
    CONSTRAINT FK_AuthPasskeyCeremony_Credential FOREIGN KEY(CredentialHash) REFERENCES auth.Passkey(CredentialHash),
    CONSTRAINT CK_AuthPasskeyCeremony_State CHECK(
        (AttemptedUtc IS NULL AND ProtectedState IS NOT NULL OR AttemptedUtc IS NOT NULL AND ProtectedState IS NULL)
        AND (ProofExpiresUtc IS NULL AND CredentialHash IS NULL AND ConsumedUtc IS NULL
            OR ProofExpiresUtc IS NOT NULL AND CredentialHash IS NOT NULL AND AttemptedUtc IS NOT NULL
                AND ProofExpiresUtc<=DATEADD(minute,2,AttemptedUtc)))
);
CREATE INDEX IX_AuthPasskeyCeremony_Session ON auth.PasskeyCeremony(SessionId,Operation,Target);

INSERT ops.SchemaMigration(VersionKey,ScriptSha256,AppliedAtUtc)
VALUES('004-privileged-auth',__MIGRATION_SHA256__,SYSUTCDATETIME());
COMMIT;
