-- ERP authority mutations use the existing serialized authority transaction.
CREATE OR ALTER PROCEDURE auth.CreateSessionGrant
    @SessionId uniqueidentifier, @Audience varchar(32), @ClientId varchar(32), @AuthorizationId nvarchar(450)
AS
BEGIN
    SET NOCOUNT ON;
    IF @@TRANCOUNT=0 OR XACT_STATE()<>1 OR
       APPLOCK_MODE('public','CounselLinkERP.Phase5B.Authority','Transaction')<>'Exclusive'
        THROW 56482,'The authority transaction is required.',1;
    INSERT auth.SessionGrant(SessionId,Audience,ClientId,AuthorizationId)
                    VALUES(@SessionId,@Audience,@ClientId,@AuthorizationId)
END;
GO

CREATE OR ALTER PROCEDURE auth.TouchAuthoritySession
    @SessionId uniqueidentifier
AS
BEGIN
    SET NOCOUNT ON;
    IF @@TRANCOUNT=0 OR XACT_STATE()<>1 OR
       APPLOCK_MODE('public','CounselLinkERP.Phase5B.Authority','Transaction')<>'Exclusive'
        THROW 56482,'The authority transaction is required.',1;
    UPDATE auth.Session SET LastActiveUtc=SYSUTCDATETIME() WHERE SessionId=@SessionId
END;
GO

CREATE OR ALTER PROCEDURE auth.MarkAuthorityGrantIssued
    @AuthorizationId nvarchar(450)
AS
BEGIN
    SET NOCOUNT ON;
    IF @@TRANCOUNT=0 OR XACT_STATE()<>1 OR
       APPLOCK_MODE('public','CounselLinkERP.Phase5B.Authority','Transaction')<>'Exclusive'
        THROW 56482,'The authority transaction is required.',1;
    UPDATE auth.SessionGrant SET Issued=1 WHERE AuthorizationId=@AuthorizationId
END;
GO

CREATE OR ALTER PROCEDURE auth.CreateAuthoritySession
    @sid uniqueidentifier, @AccountId uniqueidentifier, @Generation int, @now datetime2(3), @deadline datetime2(3)
AS
BEGIN
    SET NOCOUNT ON;
    IF @@TRANCOUNT=0 OR XACT_STATE()<>1 OR
       APPLOCK_MODE('public','CounselLinkERP.Phase5B.Authority','Transaction')<>'Exclusive'
        THROW 56482,'The authority transaction is required.',1;
    INSERT auth.Session(SessionId,AccountId,Generation,AuthenticatedUtc,LastActiveUtc,DeadlineUtc)
                VALUES(@sid,@AccountId,@Generation,@now,@now,@deadline)
END;
GO

CREATE OR ALTER PROCEDURE auth.RehashCredential
    @hash nvarchar(512), @AccountId uniqueidentifier
AS
BEGIN
    SET NOCOUNT ON;
    IF @@TRANCOUNT=0 OR XACT_STATE()<>1 OR
       APPLOCK_MODE('public','CounselLinkERP.Phase5B.Authority','Transaction')<>'Exclusive'
        THROW 56482,'The authority transaction is required.',1;
    UPDATE auth.Credential SET PasswordHash=@hash WHERE AccountId=@AccountId
END;
GO

CREATE OR ALTER PROCEDURE auth.CompleteCredentialAction
    @AccountId uniqueidentifier, @hash nvarchar(512)
AS
BEGIN
    SET NOCOUNT ON;
    IF @@TRANCOUNT=0 OR XACT_STATE()<>1 OR
       APPLOCK_MODE('public','CounselLinkERP.Phase5B.Authority','Transaction')<>'Exclusive'
        THROW 56482,'The authority transaction is required.',1;
    UPDATE auth.CredentialAction SET EndedUtc=SYSUTCDATETIME() WHERE AccountId=@AccountId AND EndedUtc IS NULL;
                UPDATE auth.Credential SET PasswordHash=@hash,ChangedUtc=SYSUTCDATETIME() WHERE AccountId=@AccountId;
                IF @@ROWCOUNT=0 INSERT auth.Credential VALUES(@AccountId,@hash,SYSUTCDATETIME());
                UPDATE auth.Account SET State='ACTIVE',Generation=Generation+1 WHERE AccountId=@AccountId;
END;
GO

CREATE OR ALTER PROCEDURE auth.RevokeAuthoritySession
    @id uniqueidentifier
AS
BEGIN
    SET NOCOUNT ON;
    IF @@TRANCOUNT=0 OR XACT_STATE()<>1 OR
       APPLOCK_MODE('public','CounselLinkERP.Phase5B.Authority','Transaction')<>'Exclusive'
        THROW 56482,'The authority transaction is required.',1;
    UPDATE auth.Session SET RevokedUtc=SYSUTCDATETIME() WHERE SessionId=@id AND RevokedUtc IS NULL;
            UPDATE az SET Status='revoked',ConcurrencyToken=CONVERT(nvarchar(36),NEWID())
            FROM auth.OpenIddictAuthorizations az JOIN auth.SessionGrant g ON g.AuthorizationId=az.Id
            WHERE g.SessionId=@id AND az.Status<>'revoked';
END;
GO

CREATE OR ALTER PROCEDURE auth.AppendAuthorityAudit
    @code varchar(32), @account uniqueidentifier, @session uniqueidentifier, @correlation uniqueidentifier
AS
BEGIN
    SET NOCOUNT ON;
    IF @@TRANCOUNT=0 OR XACT_STATE()<>1 OR
       APPLOCK_MODE('public','CounselLinkERP.Phase5B.Authority','Transaction')<>'Exclusive'
        THROW 56482,'The authority transaction is required.',1;
    INSERT auth.SecurityAudit(OccurredUtc,EventCode,AccountId,SessionId,CorrelationId)
            VALUES(SYSUTCDATETIME(),@code,@account,@session,@correlation)
END;
GO

CREATE OR ALTER PROCEDURE auth.RevokeAuthorityAccountSessions
    @account uniqueidentifier
AS
BEGIN
    SET NOCOUNT ON;
    IF @@TRANCOUNT=0 OR XACT_STATE()<>1 OR
       APPLOCK_MODE('public','CounselLinkERP.Phase5B.Authority','Transaction')<>'Exclusive'
        THROW 56482,'The authority transaction is required.',1;
    UPDATE auth.Session SET RevokedUtc=SYSUTCDATETIME()
            WHERE AccountId=@account AND RevokedUtc IS NULL;
            UPDATE az SET Status='revoked',ConcurrencyToken=CONVERT(nvarchar(36),NEWID())
            FROM auth.OpenIddictAuthorizations az JOIN auth.SessionGrant g ON g.AuthorizationId=az.Id
            JOIN auth.Session s ON s.SessionId=g.SessionId WHERE s.AccountId=@account AND az.Status<>'revoked';
END;
GO

CREATE OR ALTER PROCEDURE auth.BeginPasskeyCeremony
    @SessionId uniqueidentifier, @ceremonyId uniqueidentifier, @operation varchar(48), @target varchar(96), @digest binary(32), @state nvarchar(max)
AS
BEGIN
    SET NOCOUNT ON;
    IF @@TRANCOUNT=0 OR XACT_STATE()<>1 OR
       APPLOCK_MODE('public','CounselLinkERP.Phase5B.Authority','Transaction')<>'Exclusive'
        THROW 56482,'The authority transaction is required.',1;
    DECLARE @now datetime2(3)=SYSUTCDATETIME();
                UPDATE auth.PasskeyCeremony SET AttemptedUtc=@now,ProtectedState=NULL
                    WHERE SessionId=@SessionId AND Operation=@operation AND Target=@target AND AttemptedUtc IS NULL;
                UPDATE auth.PasskeyCeremony SET ConsumedUtc=@now
                    WHERE SessionId=@SessionId AND Operation=@operation AND Target=@target AND ProofExpiresUtc IS NOT NULL AND ConsumedUtc IS NULL;
                INSERT auth.PasskeyCeremony(CeremonyId,AccountId,SessionId,Generation,Operation,Target,CommandDigest,ExpiresUtc,ProtectedState)
                    SELECT @ceremonyId,AccountId,SessionId,Generation,@operation,@target,@digest,
                        CASE WHEN DeadlineUtc<DATEADD(minute,2,@now) THEN DeadlineUtc ELSE DATEADD(minute,2,@now) END,@state
                    FROM auth.Session WHERE SessionId=@SessionId;
END;
GO

CREATE OR ALTER PROCEDURE auth.ClaimPasskeyCeremony
    @CeremonyId uniqueidentifier, @AccountId uniqueidentifier, @SessionId uniqueidentifier, @enroll bit, @operation varchar(48), @target varchar(96), @digest binary(32)
AS
BEGIN
    SET NOCOUNT ON;
    IF @@TRANCOUNT=0 OR XACT_STATE()<>1 OR
       APPLOCK_MODE('public','CounselLinkERP.Phase5B.Authority','Transaction')<>'Exclusive'
        THROW 56482,'The authority transaction is required.',1;
    UPDATE c SET AttemptedUtc=SYSUTCDATETIME(), ProtectedState=NULL
                OUTPUT deleted.ProtectedState,deleted.Operation,deleted.Target,deleted.CommandDigest
                FROM auth.PasskeyCeremony c JOIN auth.Session s ON s.SessionId=c.SessionId AND s.Generation=c.Generation
                WHERE c.CeremonyId=@CeremonyId AND c.AccountId=@AccountId AND c.SessionId=@SessionId
                  AND (@enroll=1 AND c.Operation=@operation AND c.Target=@target AND c.CommandDigest=@digest OR
                       @enroll=0 AND c.Operation<>@operation)
                  AND c.ExpiresUtc>SYSUTCDATETIME() AND c.AttemptedUtc IS NULL
END;
GO

CREATE OR ALTER PROCEDURE auth.EnrollAuthorityPasskey
    @AccountId uniqueidentifier, @SessionId uniqueidentifier, @id varbinary(1024), @hash binary(32), @credential nvarchar(max)
AS
BEGIN
    SET NOCOUNT ON;
    IF @@TRANCOUNT=0 OR XACT_STATE()<>1 OR
       APPLOCK_MODE('public','CounselLinkERP.Phase5B.Authority','Transaction')<>'Exclusive'
        THROW 56482,'The authority transaction is required.',1;
    IF EXISTS(SELECT 1 FROM auth.Passkey WHERE CredentialHash=@hash) SELECT CONVERT(bit,0);
                ELSE
                BEGIN
                    INSERT auth.Passkey(CredentialHash,AccountId,CredentialId,CredentialData,EnrolledUtc)
                        VALUES(@hash,@AccountId,@id,@credential,SYSUTCDATETIME());
                    UPDATE auth.PasskeyEnrollment SET ClosedUtc=SYSUTCDATETIME() WHERE SessionId=@SessionId;
                    SELECT CONVERT(bit,1);
                END;
END;
GO

CREATE OR ALTER PROCEDURE auth.UpdateVerifiedPasskey
    @AccountId uniqueidentifier, @hash binary(32), @credential nvarchar(max)
AS
BEGIN
    SET NOCOUNT ON;
    IF @@TRANCOUNT=0 OR XACT_STATE()<>1 OR
       APPLOCK_MODE('public','CounselLinkERP.Phase5B.Authority','Transaction')<>'Exclusive'
        THROW 56482,'The authority transaction is required.',1;
    UPDATE auth.Passkey SET CredentialData=@credential WHERE CredentialHash=@hash AND AccountId=@AccountId AND WithdrawnUtc IS NULL;
                SELECT CONVERT(bit,CASE WHEN @@ROWCOUNT=1 THEN 1 ELSE 0 END);
END;
GO

CREATE OR ALTER PROCEDURE auth.IssuePasskeyProof
    @SessionId uniqueidentifier, @CeremonyId uniqueidentifier, @hash binary(32), @operation varchar(48), @target varchar(96), @digest binary(32)
AS
BEGIN
    SET NOCOUNT ON;
    IF @@TRANCOUNT=0 OR XACT_STATE()<>1 OR
       APPLOCK_MODE('public','CounselLinkERP.Phase5B.Authority','Transaction')<>'Exclusive'
        THROW 56482,'The authority transaction is required.',1;
    DECLARE @now datetime2(3)=SYSUTCDATETIME();
                UPDATE auth.PasskeyCeremony SET ConsumedUtc=@now WHERE SessionId=@SessionId AND Operation=@operation
                    AND Target=@target AND CommandDigest=@digest AND ProofExpiresUtc IS NOT NULL AND ConsumedUtc IS NULL;
                UPDATE c SET CredentialHash=@hash,
                    ProofExpiresUtc=CASE WHEN s.DeadlineUtc<DATEADD(minute,2,c.AttemptedUtc)
                        THEN s.DeadlineUtc ELSE DATEADD(minute,2,c.AttemptedUtc) END
                    FROM auth.PasskeyCeremony c JOIN auth.Session s ON s.SessionId=c.SessionId WHERE c.CeremonyId=@CeremonyId;
END;
GO

CREATE OR ALTER PROCEDURE auth.ConsumePasskeyProof
    @Subject uniqueidentifier, @SessionId uniqueidentifier, @operation varchar(48), @target varchar(96), @digest binary(32)
AS
BEGIN
    SET NOCOUNT ON;
    IF @@TRANCOUNT=0 OR XACT_STATE()<>1 OR
       APPLOCK_MODE('public','CounselLinkERP.Phase5B.Authority','Transaction')<>'Exclusive'
        THROW 56482,'The authority transaction is required.',1;
    UPDATE TOP(1) c SET ConsumedUtc=SYSUTCDATETIME() OUTPUT inserted.CeremonyId
                FROM auth.PasskeyCeremony c JOIN auth.Session s ON s.SessionId=c.SessionId AND s.Generation=c.Generation
                JOIN auth.Passkey p ON p.CredentialHash=c.CredentialHash AND p.AccountId=c.AccountId
                WHERE c.AccountId=@Subject AND c.SessionId=@SessionId AND c.Operation=@operation AND c.Target=@target
                  AND c.CommandDigest=@digest AND c.ProofExpiresUtc>SYSUTCDATETIME() AND c.ConsumedUtc IS NULL AND p.WithdrawnUtc IS NULL
END;
GO
