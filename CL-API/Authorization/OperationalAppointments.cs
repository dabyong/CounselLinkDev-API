using System.Text.Json.Serialization;
using Dapper;
using Microsoft.Data.SqlClient;

namespace CounselLink.API.Authorization;

internal sealed record OperationalAppointment(int AppointmentId,string StudentId,int EnrollmentId,DateTime SchoolYear,
    string Department,string Program,int Grade,string? Owner,string? RecordedOwner,DateTime ServiceDate,
    TimeSpan SlotStart,TimeSpan SlotEnd,int Status,int Attendance,int Type,bool Consistent,string Version);
internal sealed record QueueItem(int AppointmentId,string? EmployeeId,DateTime Date,TimeSpan Start,TimeSpan End,
    bool Allocated,string Version,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? StudentId);
internal sealed record OperationalCount(string? EmployeeId,int Requested,int Confirmed);
internal sealed record OperationalAudit(long Id,DateTime OccurredUtc,string Operation,string Department,
    string ReasonCode,Guid RequestId);

internal sealed partial class ManagementStore
{
    private const string OperationalProjection="""
        a.AppointmentID,e.StudentId,e.EnrollmentId,e.SchoolYear,e.Department,e.Program,e.Grade,
        a.EmployeeID AS Owner,COALESCE(history.NewOwner,e.OriginalEmployeeId) AS RecordedOwner,
        a.AppointmentDate AS ServiceDate,a.StartTime AS SlotStart,a.EndTime AS SlotEnd,
        a.AppointmentStatusID AS Status,a.AttendanceStatusID AS Attendance,COALESCE(a.AppointmentTypeID,0) AS Type,
        CONVERT(bit,CASE WHEN a.IDNumber=e.StudentId AND a.GradeOrYearLevel=e.Grade AND a.ProgramOrCourse=e.Program AND
           (a.EmployeeID=COALESCE(history.NewOwner,e.OriginalEmployeeId) OR
            a.EmployeeID IS NULL AND history.Id IS NULL AND e.Source='student_intake')
           THEN 1 ELSE 0 END) AS Consistent,
        CONVERT(char(64),HASHBYTES('SHA2_256',CONCAT(a.AppointmentID,'|',e.EnrollmentId,'|',a.IDNumber,'|',
            COALESCE(a.EmployeeID,'-'),'|',a.AppointmentStatusID,'|',a.AttendanceStatusID,'|',
            CONVERT(char(10),a.AppointmentDate,23),'|',CONVERT(char(8),a.StartTime,108),'|',CONVERT(char(8),a.EndTime,108),'|',
            CONVERT(char(8),a.AppointmentTime,108),'|',COALESCE(history.Id,0))),2) AS Version
        """;
    private const string OperationalFrom="""
        FROM clauth.AppointmentScopeEvidence e JOIN dbo.Appointment a ON a.AppointmentID=e.AppointmentId
        OUTER APPLY(SELECT TOP (1) h.Id,h.NewOwner FROM clauth.AppointmentOwnerEvent h
                    WHERE h.AppointmentId=a.AppointmentID ORDER BY h.Id DESC) history
        """;

    internal Task<OperationalAppointment?> Operational(long id) => One<OperationalAppointment>(
        "SELECT "+OperationalProjection+" "+OperationalFrom+" "+"""
        WHERE e.AppointmentId=@id AND a.AppointmentDate IS NOT NULL AND a.StartTime<a.EndTime;
        """,new { id });

    internal async Task LockAppointmentOwner(OperationalAppointment appointment,string destination)
    {
        var keys=new[] {appointment.Owner,destination}.OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        foreach (var employee in keys)
            await Execute("EXEC dbo.spCL_LockCounselorDays @EmployeeID=@employee,@FirstDate=@ServiceDate;",
                new { employee,appointment.ServiceDate });
        await Execute("""
            DECLARE @outcome int,@resource nvarchar(255)=CONCAT('CLRescheduleV2:',@AppointmentId);
            EXEC @outcome=sys.sp_getapplock @Resource=@resource,@LockMode='Exclusive',@LockOwner='Transaction',
                @DbPrincipal='public',@LockTimeout=8000;
            IF @outcome<0 THROW 56431,'Appointment ownership lock unavailable.',1;
            SELECT AppointmentID FROM dbo.Appointment WITH(UPDLOCK,HOLDLOCK) WHERE AppointmentID=@AppointmentId;
            """,new { appointment.AppointmentId });
    }

    internal async Task ValidateOperationalAppointment(OperationalAppointment a,string target)
    {
        var conflicts=await One<int>("""
            SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.fnCL_ActiveV2Reservations(DATEADD(hour,8,SYSUTCDATETIME()))
                WHERE AppointmentId=@AppointmentId) OR EXISTS(
                SELECT 1 FROM dbo.AppointmentSchedule WITH(HOLDLOCK) WHERE AppointmentId=@AppointmentId AND IsAcceptedByStudent=0)
                OR EXISTS(SELECT 1 FROM dbo.AppointmentRescheduleHistory WITH(HOLDLOCK) WHERE AppointmentId=@AppointmentId
                    AND Origin IN ('Student','Counselor') AND (ProposalStudentId IS NULL OR ProposalStudentId<>@StudentId OR ProposalCounselorId IS NULL))
                OR EXISTS(SELECT 1 FROM dbo.Appointment WITH(HOLDLOCK) WHERE
                    AppointmentId=@AppointmentId AND (InitialAppointmentId IS NOT NULL OR ParentAppointmentId IS NOT NULL)
                    OR InitialAppointmentId=@AppointmentId OR ParentAppointmentId=@AppointmentId)
                OR EXISTS(SELECT 1 FROM dbo.CounselingSession WITH(HOLDLOCK) WHERE AppointmentId=@AppointmentId)
                OR EXISTS(SELECT 1 FROM dbo.ClinicalCompletionRequest WITH(HOLDLOCK) WHERE AppointmentId=@AppointmentId)
                OR EXISTS(SELECT 1 FROM dbo.SessionFollowUp WITH(HOLDLOCK)
                          WHERE OriginalAppointmentId=@AppointmentId OR FollowUpAppointmentId=@AppointmentId)
                THEN 1 ELSE 0 END;
            """,new {a.AppointmentId,a.StudentId});
        if (conflicts!=0) throw new ManagementFailure(409,"appointment_ineligible");
        try
        {
            await Execute("""
                EXEC dbo.spCL_ValidateBooking @AppointmentID=@AppointmentId,@EmployeeID=@target,
                  @AppointmentDate=@ServiceDate,@StartTime=@SlotStart,@EndTime=@SlotEnd;
                """,new {a.AppointmentId,target,a.ServiceDate,a.SlotStart,a.SlotEnd});
        }
        catch (SqlException error) when (error.Number is >=51909 and <=51919 or 52021)
        {
            throw new ManagementFailure(409,"schedule_conflict");
        }
    }

    internal Task<bool> Covers(OperationalAppointment a,string employee,DateTime day,bool booking) => One<bool>("""
        SELECT CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM clauth.EffectiveCounselorScope(@day) f
            WHERE f.EmployeeId=@employee AND f.SchoolYear=@SchoolYear AND f.Department=@Department
             AND (f.Program IS NULL OR f.Program=@Program) AND (f.Grade IS NULL OR f.Grade=@Grade)
             AND (@booking=0 OR f.CanBook=1)) THEN 1 ELSE 0 END);
        """,new {employee,day,a.SchoolYear,a.Department,a.Program,a.Grade,booking});

    internal async Task SetOwner(OperationalAppointment a,string target,Guid account,Guid requestId)
    {
        await Execute("EXEC clauth.SetRequestedAppointmentOwner @AppointmentId,@Owner,@target,@account,@requestId;",
            new { a.AppointmentId,a.Owner,target,account,requestId });
    }

    private const string CurrentQueue="""
        SELECT operational.AppointmentId,operational.Owner AS EmployeeId,operational.ServiceDate AS Date,
            operational.SlotStart AS Start,operational.SlotEnd AS [End],
            CONVERT(bit,CASE WHEN operational.Owner IS NULL THEN 0 ELSE 1 END) AS Allocated,operational.Version,
            CASE WHEN @includeStudentId=1 THEN operational.StudentId END AS StudentId
        FROM (SELECT
        """;

    private const string ConfirmedQueueConditions="""
        AND operational.Owner IS NOT NULL
        AND NOT EXISTS (SELECT 1 FROM dbo.AppointmentSchedule legacy
            WHERE legacy.AppointmentId=operational.AppointmentId AND legacy.IsAcceptedByStudent=0)
        AND NOT EXISTS (SELECT 1 FROM dbo.fnCL_ActiveV2Reservations(DATEADD(hour,8,SYSUTCDATETIME())) proposal
            WHERE proposal.AppointmentId=operational.AppointmentId)
        """;

    internal Task<IEnumerable<QueueItem>> Queue(string department,int after,int limit,
        bool confirmed=false,bool includeStudentId=false,string? studentId=null) =>
        Many<QueueItem>(CurrentQueue+" "+OperationalProjection+" "+OperationalFrom+" "+"""
        WHERE e.Department=@department AND e.SchoolYear=@Start AND e.AppointmentId>@after AND a.AppointmentDate IS NOT NULL
           AND a.StartTime<a.EndTime AND (@studentId IS NULL OR e.StudentId COLLATE Latin1_General_100_BIN2=@studentId)) operational
        WHERE operational.Consistent=1 AND operational.Type=1 AND operational.Status=@status AND operational.Attendance=1
        """+" "+(confirmed ? ConfirmedQueueConditions : "")+" "+"""
        ORDER BY operational.AppointmentId OFFSET 0 ROWS FETCH NEXT @limit ROWS ONLY;
        """,new { department,after,limit,Start,status=confirmed ? 2 : 1,includeStudentId,
            studentId=new DbString { Value=studentId,IsAnsi=true,Length=7 } });

    internal Task<IEnumerable<OperationalCount>> Totals(string department) =>
        Many<OperationalCount>("""
            SELECT q.Owner AS EmployeeId,SUM(CASE WHEN q.Status=1 THEN 1 ELSE 0 END) AS Requested,
                   SUM(CASE WHEN q.Status=2 THEN 1 ELSE 0 END) AS Confirmed
            FROM (SELECT
            """+" "+OperationalProjection+" "+OperationalFrom+" "+"""
             WHERE e.Department=@department AND e.SchoolYear=@Start) q
            WHERE q.Consistent=1 AND q.Type=1 AND q.Status IN (1,2) AND q.Attendance=1
            GROUP BY q.Owner ORDER BY q.Owner;
            """,new { department,Start });

    internal Task<IEnumerable<OperationalAudit>> AuditRows(string department,long after,int limit,bool fullOffice) =>
        Many<OperationalAudit>("""
            SELECT TOP(@limit) Id,OccurredUtc,Operation,Department,ReasonCode,RequestId
            FROM clauth.DirectorAuditEvent WHERE Department=@department AND SchoolYear=@Start AND Id>@after
              AND (@fullOffice=1 OR Operation IN ('allocate_intake','transfer_requested','transfer_case'))
            ORDER BY Id;
            """,new { department,after,limit,fullOffice,Start });
}

internal sealed partial class DirectorManagement
{
    private const string Allocate="director_intake_allocate";
    private const string TransferRequested="director_appointment_transfer";
    private static bool Operational(DirectorCommand command) => command.Operation is "allocate_intake" or "transfer_requested";

    private async Task<OperationalAppointment> ScopedAppointment(ManagementStore store,VerifiedRequest request,DirectorCommand c,CancellationToken ct)
    {
        var capability=Operations[c.Operation];
        await store.Grants(request.Actor.Account,capability,c.Year,[c.Department]);
        if (await authority.DirectorFacts(request.Token,null,c.Department,c.Year,null,null,capability,ct) is null)
            throw new ManagementFailure(404,"resource_not_found");
        var a=await store.Operational(c.Id!.Value);
        if (a is not { Consistent:true } || a.Department!=c.Department || a.SchoolYear!=store.Start)
            throw new ManagementFailure(404,"resource_not_found");
        var enrollment=await authority.Facts(request.Token,"student_enrollment",a.StudentId,ct);
        if (enrollment?.Facts is null) throw new ManagementFailure(503,"authorization_unavailable");
        if (enrollment.Facts.Count(f=>f.EnrollmentId==a.EnrollmentId && f.IdNumber==a.StudentId &&
            f.StartYear==c.Year && f.DepartmentCode==a.Department && f.ProgramCode==a.Program && f.Grade==a.Grade &&
            f.Status=="ENROLLED")!=1)
            throw new ManagementFailure(404,"resource_not_found");
        return a;
    }

    private async Task<DirectorCommand> BindAllocation(ManagementStore store,VerifiedRequest request,DirectorCommand c,CancellationToken ct)
    {
        var existing=await store.Receipt(request.Actor.Account,c.RequestId);
        if (existing is not null)
        {
            var saved=await store.One<string>("""
                SELECT TOP (1) CommandJson FROM clauth.DirectorPreview
                 WHERE AccountId=@Account AND RequestId=@RequestId AND Digest=@Digest ORDER BY ExpiresUtc DESC;
                """,new { request.Actor.Account,c.RequestId,existing.Digest });
            var bound=saved is null ? null : System.Text.Json.JsonSerializer.Deserialize<DirectorCommand>(saved,Json);
            if (bound is null || (bound with { Destination=null })!=c)
                throw new ManagementFailure(409,"request_id_conflict");
            return bound;
        }
        var a=await ScopedAppointment(store,request,c,ct);
        return c with { Destination=await AllocationWinner(store,request,a,c.Year,ct) };
    }

    private async Task<string> AllocationWinner(ManagementStore store,VerifiedRequest request,OperationalAppointment a,int year,CancellationToken ct)
    {
        var fact=await authority.DirectorFacts(request.Token,null,a.Department,year,a.Program,a.Grade,Allocate,ct);
        if (fact is null) throw new ManagementFailure(404,"resource_not_found");
        var rows=(await store.CoverageAt(a.Department,a.Program,a.Grade,ManagementStore.Day(fact.AsOf))).ToArray();
        var winner=rows.FirstOrDefault();
        if (winner?.Provider is null)
            throw new ManagementFailure(409,"coverage_unavailable");
        if (rows.Length>1 && (winner.Program is null)==(rows[1].Program is null) &&
            (winner.Grade is null)==(rows[1].Grade is null))
            throw new ManagementFailure(409,"coverage_conflict");
        return winner.Provider;
    }

    private async Task<long?> ChangeOwner(ManagementStore store,VerifiedRequest request,DirectorCommand c,bool apply,CancellationToken ct)
    {
        var a=await ScopedAppointment(store,request,c,ct);
        if (a.Version!=c.ExpectedVersion) throw new ManagementFailure(409,"version_conflict");
        await store.LockAppointmentOwner(a,c.Destination!);
        var locked=await store.Operational(a.AppointmentId);
        if (locked is not { Consistent:true } || locked.Version!=a.Version)
            throw new ManagementFailure(409,"version_conflict");
        var capability=Operations[c.Operation];
        var target=await authority.DirectorFacts(request.Token,c.Destination!,a.Department,c.Year,a.Program,a.Grade,capability,ct);
        if (locked.Type!=1 || locked.Status!=1 || locked.Attendance!=1 ||
            locked.ServiceDate+locked.SlotStart<=DateTime.UtcNow.AddHours(8) ||
            locked.ServiceDate<store.Start || locked.ServiceDate>=store.End ||
            DateOnly.FromDateTime(locked.ServiceDate)!=c.From)
            throw new ManagementFailure(409,"appointment_ineligible");
        if (target is not { Eligible:true } || target.EffectiveTo.HasValue && locked.ServiceDate>=target.EffectiveTo.Value ||
            !await store.Covers(locked,c.Destination!,ManagementStore.Day(target.AsOf),true) ||
            !await store.Covers(locked,c.Destination!,locked.ServiceDate,true))
            throw new ManagementFailure(409,"destination_ineligible");
        if (c.Operation=="allocate_intake")
        {
            if (locked.Owner is not null || locked.RecordedOwner is not null)
                throw new ManagementFailure(409,"intake_already_allocated");
            if (await AllocationWinner(store,request,locked,c.Year,ct)!=c.Destination)
                throw new ManagementFailure(409,"coverage_changed");
        }
        else
        {
            if (locked.Owner is null || locked.Owner!=c.EmployeeId || locked.Owner==c.Destination)
                throw new ManagementFailure(409,"source_changed");
            var source=await authority.DirectorFacts(request.Token,locked.Owner,locked.Department,c.Year,locked.Program,locked.Grade,capability,ct);
            if (source is not { Eligible:true } || source.AsOf!=target.AsOf ||
                !await store.Covers(locked,locked.Owner,ManagementStore.Day(source.AsOf),false))
                throw new ManagementFailure(404,"resource_not_found");
        }
        await store.ValidateOperationalAppointment(locked,c.Destination!);
        if (apply) await store.SetOwner(locked,c.Destination!,request.Actor.Account,c.RequestId);
        return locked.AppointmentId;
    }

    private async Task<IResult> ReadOperations(HttpContext http,string endpoint,int year,string department,long? cursor,int? page)
    {
        if (!ManagementStore.Departments.Contains(department) || cursor is <0 || page is <1 or >100)
            return Results.BadRequest();
        return await Within(http,false,async (store,request,ct) =>
        {
            var cap=endpoint switch
            {
                "work-items"=>RequestedWorkRead,
                "workload"=>"director_workload_read",
                "aggregate"=>"director_aggregate",
                _=>"director_audit_read"
            };
            await store.Grants(request.Actor.Account,cap,year,[department]);
            var fact=await authority.DirectorFacts(request.Token,null,department,year,null,null,cap,ct);
            if (fact is null) return Results.NotFound();
            var limit=page ?? 25;
            if (endpoint=="work-items")
            {
                if (cursor>int.MaxValue) return Results.BadRequest();
                var items=(await store.Queue(department,(int)(cursor ?? 0),limit)).ToArray();
                return Results.Ok(new { items,next=items.Length==limit ? items[^1].AppointmentId : (int?)null });
            }
            if (endpoint=="audit-events")
            {
                var fullOffice=true;
                try { await store.Grants(request.Actor.Account,cap,year,ManagementStore.Departments); }
                catch (ManagementFailure failure) when (failure.Status==403) { fullOffice=false; }
                var items=(await store.AuditRows(department,cursor ?? 0,limit,fullOffice)).ToArray();
                return Results.Ok(new { items,next=items.Length==limit ? items[^1].Id : (long?)null });
            }
            var totals=(await store.Totals(department)).ToArray();
            if (endpoint=="workload")
                return CareEnabled(http) ? Results.Ok(new { year,department,asOf=fact.AsOf,totals,
                    caseTotals=await store.ActiveCareWorkload(department) }) : Results.Ok(new { year,department,asOf=fact.AsOf,totals });
            return Results.Ok(new { year,department,asOf=fact.AsOf,requested=totals.Sum(t=>t.Requested),
                confirmed=totals.Sum(t=>t.Confirmed),unallocated=totals.Where(t=>t.EmployeeId is null).Sum(t=>t.Requested) });
        });
    }
}
