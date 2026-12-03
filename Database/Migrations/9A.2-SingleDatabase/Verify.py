"""Restricted SQL probes for the separately restored consolidation candidate."""
from Consolidate import CL_SCHEMAS, ERP_ROLES, ERP_SCHEMAS, HERE, SCRATCH, TARGET, accepted, check, compare, f, guard, literal, run
import re


def peer_rights(erp):
    schemas = CL_SCHEMAS if erp else ERP_SCHEMAS
    peer = accepted.expected[1 if erp else 0]
    objects = [line.split("|")[1] for line in peer if line.startswith("OBJECT|")
               and line.split("|")[2].strip() in ("U","P","V","FN","IF","TF")]
    clauses = []
    for obj in objects:
        clauses.append("(" + literal(obj) + ")")
    rights = ("SELECT", "INSERT", "UPDATE", "DELETE", "EXECUTE", "ALTER", "CONTROL", "VIEW DEFINITION")
    return f"""
DECLARE @PeerObject TABLE(Name sysname);
INSERT @PeerObject VALUES {','.join(clauses)};
IF EXISTS(SELECT 1 FROM @PeerObject p
    CROSS JOIN (VALUES {','.join('('+literal(right)+')' for right in rights)}) r(Name)
    WHERE ISNULL(HAS_PERMS_BY_NAME(p.Name,'OBJECT',r.Name),0)=1)
    THROW 56484,'Peer object permission granted.',1;
IF EXISTS(SELECT 1 FROM (VALUES {','.join('('+literal(s)+')' for s in schemas)}) p(Name)
    CROSS JOIN (VALUES ('ALTER'),('CONTROL'),('SELECT'),('EXECUTE'),('VIEW DEFINITION')) r(Name)
    WHERE ISNULL(HAS_PERMS_BY_NAME(p.Name,'SCHEMA',r.Name),0)=1)
    THROW 56484,'Peer schema permission granted.',1;
IF EXISTS(SELECT 1 FROM (VALUES ('CREATE TABLE'),('CREATE PROCEDURE'),('ALTER ANY USER'),
 ('ALTER ANY ROLE'),('BACKUP DATABASE'),('CONTROL')) r(Name)
    WHERE ISNULL(HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE',r.Name),0)=1)
    THROW 56484,'Runtime has administrative permission.',1;
"""


def denied(body):
    return f"""
BEGIN TRY
    EXEC sys.sp_executesql {literal(body)};
    THROW 56484,'Peer operation unexpectedly succeeded.',1;
END TRY BEGIN CATCH
    IF ERROR_NUMBER() NOT IN (229,208,2812) THROW;
END CATCH;
"""


def erp_startup(db=SCRATCH):
    # Run the exact candidate's SQL assertions under database impersonation.
    candidate = (HERE / "source/implementation/CL-ERP-API/Auth/AuthorityData.cs").read_text()
    sql = re.search(r'await Execute\("""\s*(IF NOT EXISTS \(SELECT 1 FROM sys.sql_modules[\s\S]*?)\s*"""\);',
                    candidate)[1]
    catalog_file = HERE / "source/implementation/CL-ERP-API/Auth/Schema/catalog.sql"
    actual = run(db, guard(db) + """
BEGIN TRANSACTION;
CREATE USER CL_Probe_Runtime WITHOUT LOGIN;
ALTER ROLE cl9a_erp_runtime ADD MEMBER CL_Probe_Runtime;
EXECUTE AS USER='CL_Probe_Runtime';
""" + sql + "\n" + catalog_file.read_text() + """
REVERT;
ROLLBACK;
""").splitlines()
    wanted = (catalog_file.parent / "runtime-catalog.txt").read_text().splitlines()
    compare(actual, wanted, "Runtime ERP catalog")
    check(actual == wanted, "Runtime ERP catalog order differs")
    print(f"PASS ERP startup data checks and {len(actual)} catalog entries under the restricted principal")


def erp_probe():
    probe = (f.accepted / "Erp-probe.sql").read_text()
    for old, new in ERP_ROLES.items():
        probe = probe.replace("ROLE " + old, "ROLE " + new)
    extra = peer_rights(True)
    for body in ("SELECT TOP(0) * FROM dbo.Appointment;",
                 "UPDATE clauth.PermissionGrant SET RevokedUtc=RevokedUtc WHERE 1=0;",
                 "EXEC clauth.OpenStudentIntake NULL,NULL,NULL,NULL,NULL,NULL,NULL,NULL,NULL,NULL,NULL;"):
        extra += denied(body)
    probe = probe.replace("EXECUTE AS USER='CL91B_Runtime';", "EXECUTE AS USER='CL91B_Runtime';\n" + extra, 1)
    proof = """
DECLARE @probeCeremony uniqueidentifier=NEWID(),@probeCredential varbinary(16)=CONVERT(varbinary(16),NEWID()),
 @probeDigest binary(32)=HASHBYTES('SHA2_256',N'fictional proof request'), @probeHash binary(32);
SET @probeHash=HASHBYTES('SHA2_256',@probeCredential);
DECLARE @enrolled table(Enrolled bit);
INSERT @enrolled EXEC auth.EnrollAuthorityPasskey @account,@session,@probeCredential,@probeHash,N'{}';
IF NOT EXISTS(SELECT 1 FROM @enrolled WHERE Enrolled=1) THROW 56484,'Probe enroll failed.',1;
EXEC auth.BeginPasskeyCeremony @session,@probeCeremony,'synthetic_probe','scope',@probeDigest,N'fictional state';
DECLARE @claimed table(State nvarchar(max),Operation varchar(48),Target varchar(96),Digest binary(32));
INSERT @claimed EXEC auth.ClaimPasskeyCeremony @probeCeremony,@account,@session,0,'enroll','scope',@probeDigest;
IF (SELECT COUNT(*) FROM @claimed WHERE Digest=@probeDigest)<>1 THROW 56484,'Probe claim failed.',1;
EXEC auth.IssuePasskeyProof @session,@probeCeremony,@probeHash,'synthetic_probe','scope',@probeDigest;
DECLARE @consumed table(CeremonyId uniqueidentifier);
INSERT @consumed EXEC auth.ConsumePasskeyProof @account,@session,'synthetic_probe','scope',@probeDigest;
INSERT @consumed EXEC auth.ConsumePasskeyProof @account,@session,'synthetic_probe','scope',@probeDigest;
IF (SELECT COUNT(*) FROM @consumed WHERE CeremonyId=@probeCeremony)<>1 THROW 56484,'Proof replay was accepted.',1;
"""
    probe = probe.replace("EXEC auth.RevokeAuthoritySession @session;", proof + "\nEXEC auth.RevokeAuthoritySession @session;")
    run(SCRATCH, guard(SCRATCH) + "\nBEGIN TRANSACTION;\n" + probe + "\nROLLBACK;")
    print("PASS ERP role isolation, authority sessions, OpenIddict table DML, SQL proof consumption and audit")


def counseling_probe():
    probe = (f.accepted / "Counseling-probe.sql").read_text()
    probe = probe.replace("@employee varchar(7)='EMP0306'", """@employee varchar(7)=(
        SELECT TOP(1) EmployeeID FROM clauth.EffectiveCounselorScope('20310714')
        WHERE SchoolYear='20300801' ORDER BY EmployeeID)""", 1)
    startup = (HERE / "source/CL-API/Authorization/DisposableHost.cs").read_text()
    sql = re.search(r'ExecuteScalarAsync<int>\("""\s*(SELECT COUNT\(\*\)[\s\S]*?)\s*"""\)', startup)[1]
    # This probe exercises the database-side contract on the expressly approved offline instance.
    # API binaries continue to enforce the original serviced engine and instance settings.
    sql = sql.replace("DB_NAME()='CounselLinkDev'", f"DB_NAME()='{SCRATCH}'")
    sql = sql.replace("='CLSTAGING'","='SQLEXPRESS'").replace("='15.0.4510.2'","='15.0.2000.5'")
    extra = peer_rights(False)
    for body in ("SELECT TOP(0) * FROM auth.Account;",
                 "UPDATE academic.Program SET ProgramCode=ProgramCode WHERE 1=0;",
                 "EXEC auth.CreateAuthoritySession NULL,NULL,NULL,NULL,NULL;"):
        extra += denied(body)
    select = sql.rstrip().rstrip(";")
    extra += f"IF ({select})<>1 THROW 56484,'Counseling startup SQL refused the restored fixture.',1;\n"
    probe = probe.replace("EXECUTE AS USER='CL91B_Runtime';", "EXECUTE AS USER='CL91B_Runtime';\n" + extra, 1)
    transfer = """
SET @handoff=NEWID();
EXEC clauth.CreateClinicalHandoff @handoff,@caseId,@source,@source,@recipient,@destination,@digest,'continuity',@handoffExpiry;
EXEC clauth.AddClinicalHandoffItem @handoff,@clinicalSession,'session',@clinicalSession;
EXEC clauth.AddClinicalHandoffItem @handoff,@clinicalSession,'assessment',@assessment;
EXEC clauth.AcceptClinicalHandoff @handoff,@caseId,0;
DECLARE @transferRequest uniqueidentifier=NEWID();
EXEC clauth.TransferClinicalResponsibility @caseId,@assessment,@source,@handoff,@destination,@recipient,@account,@transferRequest;
IF NOT EXISTS(SELECT 1 FROM clauth.CaseResponsibility WHERE CaseId=@caseId AND CurrentAccount=@recipient)
 OR NOT EXISTS(SELECT 1 FROM clauth.CaseTransferEvent WHERE CaseId=@caseId AND HandoffId=@handoff
               AND RequestId=@transferRequest)
 THROW 56484,'Case transfer event or responsibility mismatch.',1;
"""
    probe = probe.replace("THROW 56483,'Handoff state or item linkage changed.',1;",
                          "THROW 56483,'Handoff state or item linkage changed.',1;\n" + transfer)
    seed = """
DECLARE @seedOwner varchar(7)=(SELECT TOP(1) EmployeeID FROM clauth.EffectiveCounselorScope('20310331')
 WHERE SchoolYear='20300801' ORDER BY EmployeeID),@seedCase int,@seedSession int;
IF @seedOwner IS NULL THROW 56484,'An assigned fictional counselor is required.',1;
INSERT dbo.Appointment(IDNumber,EmployeeID,GradeOrYearLevel,ProgramOrCourse,AppointmentDate,AppointmentTime,
 StartTime,EndTime,AppointmentTypeID,AppointmentStatusID,AttendanceStatusID)
VALUES('SYN0011',@seedOwner,2,'SED','20310331','07:30','07:30','08:30',1,3,2);
SET @seedCase=CONVERT(int,SCOPE_IDENTITY());
INSERT clauth.AppointmentScopeEvidence(AppointmentId,StudentId,StudentAccount,EnrollmentId,SchoolYear,
 Department,Program,Grade,OriginalEmployeeId,OriginalDate,OriginalStart,OriginalEnd,IntakeRequestId,Source,RecordedUtc)
VALUES(@seedCase,'SYN0011',NEWID(),1,'20300801','SECAP','SED',2,@seedOwner,'20310331','07:30','08:30',
 NULL,'student_booking',SYSUTCDATETIME());
INSERT dbo.CounselingSession(AppointmentID,IDNumber,EmployeeID,GradeOrYearLevel,ProgramOrCourse,AppointmentStatusID,
 SessionDate,SessionTypeID,GeneralNotes,SessionStartTime,SessionEndTime)
VALUES(@seedCase,'SYN0011',@seedOwner,2,'SED',3,'20310331',1,'Fictional probe.','20310331 07:30','20310331 08:30');
SET @seedSession=CONVERT(int,SCOPE_IDENTITY());
INSERT dbo.StudentAssessment(SessionID,ProgressNotes,IsForMonitoring,IsFollowUpNeeded)
VALUES(@seedSession,'Fictional probe.',1,0);
"""
    run(SCRATCH, guard(SCRATCH) + "\nBEGIN TRANSACTION;\n" + seed + probe + "\nROLLBACK;")
    print("PASS counseling startup SQL, role isolation, scheduling safeguards, Director receipts and SQL case transfer")


if __name__ == "__main__":
    for test in (erp_probe, counseling_probe, erp_startup):
        test()
