namespace CounselLink.API.Authorization;

internal sealed record HandoffItem(string Type,int Id);
internal sealed record CaseSnapshot(int CaseId,string StudentId,int EnrollmentId,string Department,string Program,int Grade,
    string Author,string Owner,Guid? OwnerAccount,int SessionId,int AssessmentId,bool Active,string Version);
internal sealed record HandoffSnapshot(Guid HandoffId,int CaseId,Guid AuthorAccount,Guid SourceAccount,Guid RecipientAccount,
    string RecipientEmployee,byte[] CaseDigest,DateTime ExpiresUtc,DateTime? AcceptedUtc,DateTime? ActivatedUtc,DateTime? RevokedUtc);
internal sealed record CaseWorkload(string EmployeeId,int ActiveCases,int PendingFollowUps);
internal sealed record ReadyHandoff(Guid HandoffId,string RecipientEmployee);

internal sealed partial class ManagementStore
{
    internal Task<bool> CareScope(CaseSnapshot snapshot,string employee,DateTime day) => One<bool>("""
        SELECT CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM clauth.EffectiveCounselorScope(@day) s
          WHERE s.EmployeeId=@employee AND s.SchoolYear=@Start AND s.Department=@Department
            AND (s.Program IS NULL OR s.Program=@Program) AND (s.Grade IS NULL OR s.Grade=@Grade)) THEN 1 ELSE 0 END);
        """,new { snapshot.Department,snapshot.Program,snapshot.Grade,employee,day,Start });

    internal Task<CaseSnapshot?> Case(int caseId) => One<CaseSnapshot>("""
        SELECT a.AppointmentId AS CaseId,e.StudentId,e.EnrollmentId,e.Department,e.Program,e.Grade,
            s.EmployeeId AS Author,COALESCE(r.CurrentOwner,s.EmployeeId) AS Owner,r.CurrentAccount AS OwnerAccount,
            s.SessionId,b.AssessmentId,
            CONVERT(bit,CASE WHEN b.IsForMonitoring=1 OR b.IsFollowUpNeeded=1 THEN 1 ELSE 0 END) AS Active,
            CONVERT(char(64),HASHBYTES('SHA2_256',CONCAT(a.AppointmentId,'|',s.SessionId,'|',b.AssessmentId,'|',
              COALESCE(CONVERT(varchar(16),r.Version,2),'-'),'|',b.IsForMonitoring,'|',b.IsFollowUpNeeded,'|',
              COALESCE(deps.Snapshot,''))),2) AS Version
        FROM clauth.AppointmentScopeEvidence e WITH(HOLDLOCK)
        JOIN dbo.Appointment a WITH(HOLDLOCK) ON a.AppointmentId=e.AppointmentId
             AND a.IDNumber=e.StudentId AND a.GradeOrYearLevel=e.Grade AND a.ProgramOrCourse=e.Program
        JOIN dbo.CounselingSession s WITH(HOLDLOCK) ON s.AppointmentId=a.AppointmentId AND s.IDNumber=a.IDNumber AND s.EmployeeId=a.EmployeeId
        JOIN dbo.StudentAssessment b WITH(HOLDLOCK) ON b.SessionId=s.SessionId
        JOIN dbo.ClinicalCompletionRequest receipt WITH(HOLDLOCK) ON receipt.AppointmentID=a.AppointmentID
          AND receipt.SessionID=s.SessionID AND receipt.AssessmentID=b.AssessmentID AND receipt.EmployeeID=s.EmployeeID
        LEFT JOIN clauth.CaseResponsibility r WITH(HOLDLOCK) ON r.CaseId=a.AppointmentId
        OUTER APPLY(SELECT STRING_AGG(CONVERT(varchar(max),CONCAT(f.FollowUpID,':',f.FollowUpStatus,':',
            CONVERT(varchar(19),f.ScheduledStartAt,126),':',CONVERT(varchar(19),f.ScheduledEndAt,126),':',
            f.FollowUpAppointmentID,':',fm.CurrentOwner)), '|') WITHIN GROUP(ORDER BY f.FollowUpID) Snapshot
            FROM dbo.SessionFollowUp f WITH(HOLDLOCK)
            LEFT JOIN clauth.ManagedFollowUpResponsibility fm WITH(HOLDLOCK) ON fm.FollowUpId=f.FollowUpId
            WHERE f.OriginalAppointmentId=a.AppointmentId OR f.AssessmentId=b.AssessmentId) deps
        WHERE a.AppointmentId=@caseId AND e.SchoolYear=@Start AND a.InitialAppointmentId IS NULL
            AND a.ParentAppointmentId IS NULL AND a.AttendanceStatusId=2;
        """,new {caseId,Start});

    internal Task<HandoffSnapshot?> Handoff(Guid handoffId) => One<HandoffSnapshot>("""
        SELECT HandoffId,CaseId,AuthorAccount,SourceAccount,RecipientAccount,RecipientEmployee,CaseDigest,ExpiresUtc,
            AcceptedUtc,ActivatedUtc,RevokedUtc
        FROM clauth.ClinicalHandoff WITH(UPDLOCK,HOLDLOCK) WHERE HandoffId=@handoffId;
        """,new {handoffId});

    internal Task LockClinicalCase(int caseId) => Execute("""
        DECLARE @status int,@key nvarchar(255)=CONCAT('CLFollowUpCase:',@caseId);
        EXEC @status=sys.sp_getapplock @Resource=@key,@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=8000;
        IF @status<0 THROW 56438,'Case lock unavailable.',1;
        """,new {caseId});

    internal Task<int> TransferBlockers(CaseSnapshot snapshot) => One<int>("""
        SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.Appointment a WITH(HOLDLOCK)
          WHERE (a.InitialAppointmentId=@CaseId OR a.ParentAppointmentId=@CaseId) AND a.AppointmentStatusId IN(1,2,3))
         OR EXISTS(SELECT 1 FROM dbo.AppointmentSchedule WITH(HOLDLOCK) WHERE AppointmentId=@CaseId AND IsAcceptedByStudent=0)
         OR EXISTS(SELECT 1 FROM dbo.AppointmentRescheduleHistory WITH(HOLDLOCK) WHERE AppointmentId=@CaseId AND ProposalStatus='Pending')
         OR (SELECT COUNT(*) FROM dbo.SessionFollowUp WITH(HOLDLOCK)
                WHERE OriginalAppointmentId=@CaseId AND FollowUpStatus='Pending')>1
         OR EXISTS(SELECT 1 FROM dbo.SessionFollowUp f WITH(HOLDLOCK)
          LEFT JOIN clauth.ManagedFollowUpResponsibility m WITH(HOLDLOCK) ON m.FollowUpId=f.FollowUpId
          WHERE (f.OriginalAppointmentId=@CaseId OR f.AssessmentId=@AssessmentId) AND
            (f.OriginalAppointmentId IS NULL OR f.OriginalAppointmentId<>@CaseId OR f.AssessmentId<>@AssessmentId
              OR m.CaseId IS NOT NULL AND m.CaseId<>@CaseId
              OR f.FollowUpStatus='Pending' AND m.CurrentOwner IS NOT NULL AND m.CurrentOwner<>@Owner
              OR f.FollowUpStatus='Pending' AND f.FollowUpNumber IS NULL
              OR (f.FollowUpStatus='Pending' AND (f.FollowUpAppointmentId IS NOT NULL OR f.ScheduledStartAt IS NOT NULL
                OR f.ScheduledEndAt IS NOT NULL OR EXISTS(SELECT 1 FROM dbo.FollowUpRescheduleRequest q WITH(HOLDLOCK)
                    WHERE q.FollowUpId=f.FollowUpId AND q.RequestStatus='Pending')))))
          THEN 1 ELSE 0 END;
        """,new {snapshot.CaseId,snapshot.AssessmentId,snapshot.Owner});

    internal Task Establish(CaseSnapshot snapshot,Guid account) => Execute("EXEC clauth.EstablishClinicalResponsibility @CaseId=@CaseId,@Owner=@Owner,@account=@account;",new {snapshot.CaseId,snapshot.Owner,account});

    internal Task Approve(CaseSnapshot snapshot,DirectorCommand command,Guid issuer,Guid source,Guid recipient) => Execute("EXEC clauth.CreateClinicalHandoff @HandoffId=@HandoffId,@CaseId=@CaseId,@issuer=@issuer,@source=@source,@recipient=@recipient,@Destination=@Destination,@digest=@digest,@Reason=@Reason,@expires=@expires;",new {command.HandoffId,snapshot.CaseId,issuer,source,recipient,command.Destination,
            digest=Convert.FromHexString(snapshot.Version),command.Reason,expires=command.HandoffExpiresUtc!.Value.UtcDateTime});

    internal Task ApproveItem(Guid handoffId,int session,HandoffItem item) => Execute("EXEC clauth.AddClinicalHandoffItem @handoffId=@handoffId,@session=@session,@Type=@Type,@Id=@Id;",new {handoffId,session,item.Type,item.Id});

    internal Task Accept(HandoffSnapshot h,bool renewal) => Execute("EXEC clauth.AcceptClinicalHandoff @HandoffId=@HandoffId,@CaseId=@CaseId,@renewal=@renewal;",new {h.HandoffId,h.CaseId,renewal});

    internal Task Revoke(HandoffSnapshot h) => Execute("EXEC clauth.RevokeClinicalHandoff @HandoffId=@HandoffId,@CaseId=@CaseId;",new {h.HandoffId,h.CaseId});

    internal Task TransferCase(CaseSnapshot snapshot,HandoffSnapshot handoff,Guid director,Guid requestId) => Execute("EXEC clauth.TransferClinicalResponsibility @CaseId=@CaseId,@AssessmentId=@AssessmentId,@OwnerAccount=@OwnerAccount,@HandoffId=@HandoffId,@RecipientEmployee=@RecipientEmployee,@RecipientAccount=@RecipientAccount,@director=@director,@requestId=@requestId;",new {snapshot.CaseId,snapshot.AssessmentId,snapshot.OwnerAccount,handoff.HandoffId,
            handoff.RecipientEmployee,handoff.RecipientAccount,director,requestId});

    internal Task<bool> IsPreviousClinician(int caseId,Guid account) => One<bool>("""
        SELECT CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM clauth.CaseTransferEvent WHERE CaseId=@caseId AND PriorAccount=@account)
            THEN 1 ELSE 0 END);
        """,new {caseId,account});

    internal Task<bool> CanUsePriorItem(int caseId,Guid account,string type,int id) => One<bool>("""
        SELECT CONVERT(bit,CASE WHEN EXISTS(
            SELECT 1 FROM clauth.ClinicalHandoff h WITH(HOLDLOCK)
            JOIN clauth.ClinicalHandoffItem i WITH(HOLDLOCK) ON i.HandoffId=h.HandoffId
            JOIN clauth.CaseResponsibility r WITH(HOLDLOCK) ON r.CaseId=h.CaseId AND r.CurrentAccount=h.RecipientAccount
            WHERE h.CaseId=@caseId AND h.RecipientAccount=@account AND i.ItemType=@type AND i.ItemId=@id
              AND h.ActivatedUtc IS NOT NULL AND h.RevokedUtc IS NULL AND h.ExpiresUtc>SYSUTCDATETIME())
          THEN 1 ELSE 0 END);
        """,new {caseId,account,type,id});

    internal Task<bool> Invited(int caseId,Guid account) => One<bool>("""
        SELECT CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM clauth.ClinicalHandoff WITH(HOLDLOCK)
          WHERE CaseId=@caseId AND RecipientAccount=@account AND RevokedUtc IS NULL AND ExpiresUtc>SYSUTCDATETIME()) THEN 1 ELSE 0 END);
        """,new {caseId,account});

    internal Task<IEnumerable<ClinicalHandoffChoice>> ClinicalHandoffs(int caseId,Guid account) => Many<ClinicalHandoffChoice>("""
        SELECT TOP(25) HandoffId,RecipientEmployee,ExpiresUtc,
            CONVERT(bit,CASE WHEN AuthorAccount=@account THEN 1 ELSE 0 END) AS CanRevoke,
            CONVERT(bit,CASE WHEN RecipientAccount=@account AND AcceptedUtc IS NULL THEN 1 ELSE 0 END) AS CanAccept
        FROM clauth.ClinicalHandoff WITH(HOLDLOCK)
        WHERE CaseId=@caseId AND (AuthorAccount=@account OR RecipientAccount=@account)
          AND RevokedUtc IS NULL AND ExpiresUtc>SYSUTCDATETIME()
        ORDER BY ApprovedUtc DESC,HandoffId;
        """,new {caseId,account});

    internal Task<IEnumerable<ReadyHandoff>> AcceptedHandoffs(CaseSnapshot snapshot) => Many<ReadyHandoff>("""
        SELECT TOP(25) HandoffId,RecipientEmployee FROM clauth.ClinicalHandoff WITH(HOLDLOCK)
        WHERE CaseId=@CaseId AND SourceAccount=@OwnerAccount AND CaseDigest=@digest
          AND AcceptedUtc IS NOT NULL AND ActivatedUtc IS NULL AND RevokedUtc IS NULL AND ExpiresUtc>SYSUTCDATETIME()
        ORDER BY ApprovedUtc DESC,HandoffId;
        """,new {snapshot.CaseId,snapshot.OwnerAccount,digest=Convert.FromHexString(snapshot.Version)});

    internal Task<bool> ContinuityRestricted(int caseId,Guid account) => One<bool>("""
        SELECT CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM clauth.CaseTransferEvent WITH(HOLDLOCK) WHERE CaseId=@caseId)
          AND NOT EXISTS(SELECT 1 FROM clauth.ClinicalHandoff h WITH(HOLDLOCK)
             JOIN clauth.ClinicalHandoffItem i WITH(HOLDLOCK) ON i.HandoffId=h.HandoffId AND i.ItemType='assessment'
             WHERE h.CaseId=@caseId AND h.RecipientAccount=@account AND h.ActivatedUtc IS NOT NULL
               AND h.RevokedUtc IS NULL AND h.ExpiresUtc>SYSUTCDATETIME()) THEN 1 ELSE 0 END);
        """,new {caseId,account});

    internal Task<object?> ReadExactHandoffItem(int caseId,Guid account,string type,int id) => One<object>(
        (type=="session" ? "SELECT s.*" : "SELECT a.*")+" " + """
        FROM clauth.ClinicalHandoff h WITH(HOLDLOCK)
        JOIN clauth.ClinicalHandoffItem i WITH(HOLDLOCK) ON i.HandoffId=h.HandoffId
        JOIN dbo.CounselingSession s WITH(HOLDLOCK) ON s.SessionId=i.SessionId
        JOIN dbo.StudentAssessment a WITH(HOLDLOCK) ON a.SessionId=s.SessionId
        JOIN clauth.CaseResponsibility r WITH(HOLDLOCK) ON r.CaseId=h.CaseId AND r.CurrentAccount=h.RecipientAccount
        WHERE h.CaseId=@caseId AND h.RecipientAccount=@account AND i.ItemType=@type AND i.ItemId=@id
          AND h.ActivatedUtc IS NOT NULL AND h.RevokedUtc IS NULL AND h.ExpiresUtc>SYSUTCDATETIME()
          AND ((@type='session' AND s.SessionId=@id) OR (@type='assessment' AND a.AssessmentId=@id))
        ORDER BY h.ApprovedUtc DESC OFFSET 0 ROWS FETCH NEXT 1 ROW ONLY;
        """,new {caseId,account,type,id});

    internal Task<IEnumerable<CaseWorkload>> ActiveCareWorkload(string department) => Many<CaseWorkload>("""
        SELECT r.CurrentOwner AS EmployeeId,COUNT(DISTINCT r.CaseId) AS ActiveCases,
            COUNT(CASE WHEN f.FollowUpStatus='Pending' THEN f.FollowUpID END) AS PendingFollowUps
        FROM clauth.CaseResponsibility r WITH(HOLDLOCK)
        JOIN clauth.AppointmentScopeEvidence e ON e.AppointmentId=r.CaseId
        JOIN dbo.CounselingSession s ON s.AppointmentId=r.CaseId AND s.IDNumber=e.StudentId
        JOIN dbo.StudentAssessment a ON a.SessionId=s.SessionId
        LEFT JOIN dbo.SessionFollowUp f ON f.OriginalAppointmentId=r.CaseId AND f.AssessmentId=a.AssessmentId
        WHERE e.Department=@department AND e.SchoolYear=@Start AND (a.IsForMonitoring=1 OR a.IsFollowUpNeeded=1)
          AND EXISTS(SELECT 1 FROM clauth.CaseTransferEvent t WHERE t.CaseId=r.CaseId)
        GROUP BY r.CurrentOwner ORDER BY r.CurrentOwner;
        """,new {department,Start});
}

internal sealed record ClinicalHandoffChoice(Guid HandoffId,string RecipientEmployee,DateTime ExpiresUtc,bool CanRevoke,bool CanAccept);
