using System.Transactions;
using CounselLink.API.Controllers;
using CounselLink.API.Data;
using CounselLink.API.DTOs;
using Dapper;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;

namespace CounselLink.API.Authorization;

internal sealed class CounselingAccessFilter(AuthorityClient authority, CounselingScope scope,
    RequestAudit audit, IDbConnectionFactory connections) : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var http = context.HttpContext;
        var request = PolicyGate.Get(http);
        var actor = request.Actor;
        var operation = (ControllerActionDescriptor)context.ActionDescriptor;
        var policy = operation.MethodInfo.GetCustomAttributes(typeof(CounselingAccessAttribute), false)
            .Cast<CounselingAccessAttribute>().Single().Policy;
        var caseWriter = !actor.Student && !HttpMethods.IsGet(http.Request.Method) &&
            (operation.ControllerName is "Appointments" or "RescheduleV2" or "Clinical" or "FollowUps") &&
            (policy is CounselingPolicy.Counselor or CounselingPolicy.Clinical or CounselingPolicy.StudentOrCounselor);
        var continuity = http.RequestServices.GetRequiredService<IConfiguration>()["Phase73B:CaseTransfersEnabled"]=="true";
        var carePath = continuity && (operation.ControllerName=="FollowUps" || HttpMethods.IsGet(http.Request.Method) &&
            policy is CounselingPolicy.Clinical or CounselingPolicy.Availability);
        using var transaction = caseWriter || carePath || policy == CounselingPolicy.StudentBooking ? new TransactionScope(TransactionScopeOption.Required,
            new TransactionOptions { IsolationLevel = IsolationLevel.ReadCommitted, Timeout = TimeSpan.FromSeconds(30) },
            TransactionScopeAsyncFlowOption.Enabled) : null;
        if (transaction is not null)
        {
            using var admission = connections.CreateConnection();
            await admission.ExecuteAsync(new CommandDefinition(ManagementStore.ScopeLockSql,
                new { Mode="Shared" },cancellationToken:http.RequestAborted));
        }
        var status = await Admission(context, request, policy, operation);
        var decision = status == 200 ? policy == CounselingPolicy.Clinical ? "clinical_allowed" : "allowed" :
            status == 503 ? "unavailable" : "denied";
        using (var outsideWrite = new TransactionScope(TransactionScopeOption.Suppress, TransactionScopeAsyncFlowOption.Enabled))
        {
            await audit.Write(http, operation.ControllerName + "." + operation.ActionName, decision, actor);
            outsideWrite.Complete();
        }
        if (status != 200)
        {
            var code = status switch
            {
                400 => "invalid_input", 401 => "invalid_token", 404 => "resource_not_found",
                409 => http.Items[CareConflict] as string ?? "appointment_cancelled",
                503 => "authorization_unavailable", _ => "operation_forbidden"
            };
            context.Result = new ObjectResult(new { code }) { StatusCode = status };
            return;
        }
        var result = await next();
        if (result.Exception is null && result.Result is ObjectResult { StatusCode: >= 200 and < 300 })
            transaction?.Complete();
    }

    private async Task<int> Admission(ActionExecutingContext context, VerifiedRequest request,
        CounselingPolicy policy, ControllerActionDescriptor operation)
    {
        var actor = request.Actor;
        var ct = context.HttpContext.RequestAborted;
        var values = context.ActionArguments;
        if (policy is CounselingPolicy.Maintenance or CounselingPolicy.Director or CounselingPolicy.InternalNotification)
            return 403;
        if (policy == CounselingPolicy.Operations)
            return !actor.Student && await scope.HasGrant(actor.Account, "clinical_readiness", 0, "OPS", ct) ? 200 : 403;

        if (policy == CounselingPolicy.Reference)
        {
            var type = values.BoundValue("type") as string;
            return type is not null && new[] { "AppointmentType", "AppointmentStatus", "AttendanceStatus", "ConcernType" }
                .Contains(type, StringComparer.OrdinalIgnoreCase) ? 200 : 403;
        }

        if (actor.Student)
        {
            return policy switch
            {
                CounselingPolicy.AppointmentRead => BindAppointmentRead(values, actor),
                CounselingPolicy.Student => BindStudent(values, actor),
                CounselingPolicy.StudentCancelOrMaintenance => 200,
                CounselingPolicy.StudentOrCounselor => BindProposal(values, actor),
                CounselingPolicy.StudentBooking => await StudentBooking(context, request),
                CounselingPolicy.StudentOrHistorical => Bind(values, "idNumber", actor.Id) ? 200 : 404,
                CounselingPolicy.Availability => await Availability(context, request),
                CounselingPolicy.Directory => await StudentDirectory(context, request),
                _ => 403
            };
        }

        if (policy is CounselingPolicy.Student or CounselingPolicy.StudentCancelOrMaintenance)
            return 403;
        var service = await authority.Facts(request.Token, "employee_service", actor.Id, ct);
        if (service is null) return 503;
        if (!CounselingScope.Active(service)) return 403;
        context.HttpContext.Items[ScopeDay]=service.AsOf;
        var year = CounselingScope.AcademicYear(service.AsOf);
        if (policy is CounselingPolicy.Directory or CounselingPolicy.AssignmentRead)
        {
            var departments = await scope.GrantedDepartments(actor.Account,
                policy == CounselingPolicy.Directory ? "director_roster" : "director_assignments", year, ct);
            if (departments.Length != 0)
            {
                if (policy == CounselingPolicy.Directory)
                    context.HttpContext.Items[DirectoryIds] = await scope.DirectorRoster(departments, service.AsOf, ct);
                else
                    context.HttpContext.Items[AssignmentView] = new DirectorAssignmentView(departments,year,service.AsOf);
                return 200;
            }
        }
        if (policy == CounselingPolicy.Report)
        {
            var capability = operation.ActionName switch
            {
                "Referrals" => "director_referrals",
                "Masterlist" => "director_masterlist",
                _ => "director_aggregate"
            };
            var departments = await scope.GrantedDepartments(actor.Account, capability, year, ct);
            // The pilot's operational aggregate capability is exercised only by
            // the narrow Director projection, never by legacy breakdown routes.
            if (actor.Id=="EMP0307" && capability=="director_aggregate" && departments.Length>0) return 403;
            if (departments.Length != 0) return await DirectorReport(context, request, year, departments);
        }
        if (!await scope.Roster(actor.Id, service.AsOf, ct)) return 403;
        if (policy is CounselingPolicy.CounselorSelf or CounselingPolicy.AssignmentRead)
        {
            if (!Bind(values, "employeeId", actor.Id)) return 404;
            if (operation.ControllerName == "CounselorRecords" && values.BoundValue("schoolYear") is null)
                values["schoolYear"] = new DateTime(CounselingScope.AcademicYear(service.AsOf), 8, 1);
            return 200;
        }

        var assigned = await scope.Assignments(actor.Id, service.AsOf, ct);
        if (assigned.All(a => a.Year != new DateTime(year, 8, 1))) return 403;
        if (operation.ControllerName == "ScheduleBlocking")
        {
            if (values.BoundValue("dto") is not UpdateBlockedSlotsDto update || update.EmployeeId != actor.Id ||
                CounselingScope.AcademicYear(DateOnly.FromDateTime(update.Date)) != year) return 404;
            update.EmployeeId = actor.Id;
            return 200;
        }
        if (policy == CounselingPolicy.Directory)
        {
            context.HttpContext.Items[DirectoryIds] = new[] { actor.Id };
            return 200;
        }
        if (policy == CounselingPolicy.StudentBooking && operation.ControllerName == "Appointments")
            return await CounselorBooking(values, request, year, ct);
        if (policy == CounselingPolicy.Availability)
            return Bind(values, "employeeId", actor.Id) && DatesInYear(values, year) ? 200 : 404;
        if (policy == CounselingPolicy.AppointmentRead && BindCounselorAppointments(values, actor) != 200)
            return 404;
        if (policy == CounselingPolicy.Report && values.BoundValue("filter") is AppointmentReportingFilterDto report)
        {
            if (report.EmployeeID is not null && report.EmployeeID != actor.Id) return 404;
            report.EmployeeID = actor.Id;
        }
        if (policy == CounselingPolicy.Report && values.BoundValue("filter") is MonthlyReportFilterDto month)
        {
            if (month.EmployeeID is not null && month.EmployeeID != actor.Id || month.SchoolYearStart != year) return 404;
            month.EmployeeID = actor.Id;
        }
        if (policy is CounselingPolicy.AppointmentRead or CounselingPolicy.Report)
        {
            context.HttpContext.Items[ReportOwner] = actor.Id;
            return await CaseReadSet(context, request, year, actor.Id, fact => assigned.Any(a => CounselingScope.Matches(a, fact)));
        }
        if (policy is CounselingPolicy.Historical or CounselingPolicy.StudentOrHistorical)
            return await CounselorHistory(context, request, legacy:policy == CounselingPolicy.Historical);
        if (operation.ControllerName == "CounselorRecords")
        {
            var date = new DateTime(year,8,1);
            if (!Bind(values, "employeeId", actor.Id) || values.BoundValue("schoolYear") is DateTime requested && requested.Date != date)
                return 404;
            values["schoolYear"] = date;
            var departments = policy == CounselingPolicy.Clinical
                ? await scope.GrantedDepartments(actor.Account,"clinical_read",year,ct) : null;
            if (departments is { Length: 0 }) return 403;
            return await CaseReadSet(context, request, year, actor.Id, fact => assigned.Any(a => CounselingScope.Matches(a,fact)) &&
                (departments is null || departments.Contains(fact.DepartmentCode,StringComparer.Ordinal)));
        }
        if (operation.ControllerName == "ClinicalFollowUpAppointments")
        {
            if (values.BoundValue("request") is ClinicalFollowUpAppointmentsController.ScheduleFollowUpRequest linked)
            {
                var source = await scope.ResolveChild(ChildSelector.FollowUp, linked.FollowUpID, actor.Id, ct);
                if (source is null || linked.ParentAppointmentID != source || !linked.AppointmentDate.HasValue ||
                    CounselingScope.AcademicYear(DateOnly.FromDateTime(linked.AppointmentDate.Value)) != year) return 404;
                return await CaseOperation(context, request, policy, operation, year, assigned, source);
            }
            if (values.BoundValue("appointmentId") is not int target || target <= 0) return 400;
            var departments = await scope.GrantedDepartments(actor.Account,"clinical_read",year,ct);
            if (departments.Length == 0) return 403;
            var status = await CaseReadSet(context, request, year, actor.Id, fact => assigned.Any(a => CounselingScope.Matches(a,fact)) &&
                departments.Contains(fact.DepartmentCode,StringComparer.Ordinal));
            return status != 200 || ((int[])context.HttpContext.Items[ReportCaseIds]!).Contains(target) ? status : 404;
        }
        if ((policy is CounselingPolicy.Counselor or CounselingPolicy.Clinical or CounselingPolicy.StudentOrCounselor) &&
            operation.ControllerName is "Appointments" or "ClinicalCompletion" or "RescheduleV2")
            return await CaseOperation(context, request, policy, operation, year, assigned);
        if (operation.ControllerName is "Clinical" or "FollowUps" &&
            (policy is CounselingPolicy.Clinical or CounselingPolicy.Counselor))
        {
            if (operation.ControllerName == "FollowUps" && HttpMethods.IsGet(context.HttpContext.Request.Method))
            {
                if (!Bind(values,"employeeId",actor.Id)) return 404;
                var departments = policy == CounselingPolicy.Clinical
                    ? await scope.GrantedDepartments(actor.Account,"clinical_read",year,ct) : null;
                if (departments is { Length: 0 }) return 403;
                return await CaseReadSet(context, request, year, actor.Id, fact => assigned.Any(a => CounselingScope.Matches(a,fact)) &&
                    (departments is null || departments.Contains(fact.DepartmentCode,StringComparer.Ordinal)));
            }
            var (status,id) = await ResolveClinicalCase(values, actor, operation, ct,
                context.HttpContext.RequestServices.GetRequiredService<IConfiguration>()["Phase73B:CaseTransfersEnabled"]=="true");
            if (status == 503 && operation.ControllerName == "Clinical" && HttpMethods.IsGet(context.HttpContext.Request.Method))
            {
                var departments = await scope.GrantedDepartments(actor.Account,"clinical_read",year,ct);
                if (departments.Length == 0) return 403;
                return await CaseReadSet(context, request, year, actor.Id, fact => assigned.Any(a => CounselingScope.Matches(a,fact)) &&
                    departments.Contains(fact.DepartmentCode,StringComparer.Ordinal));
            }
            if (status != 200) return status;
            return await CaseOperation(context, request, policy, operation, year, assigned, id);
        }
        return 503;
    }

    private async Task<int> CounselorHistory(ActionExecutingContext context, VerifiedRequest request, bool legacy)
    {
        var values = context.ActionArguments;
        if (!Bind(values,"employeeId",request.Actor.Id)) return 404;
        var ct = context.HttpContext.RequestAborted;
        var rows = legacy ? await scope.LegacyHistory(request.Actor.Id, ct) :
            await scope.ProposalHistory(request.Actor.Id, values.BoundValue("appointmentId") as int?, ct);
        if (rows.Length > 256) return 503;
        var allowed = new List<int>();
        foreach (var group in rows.GroupBy(row => (row.Student, Year: CounselingScope.AcademicYear(DateOnly.FromDateTime(row.OriginalStart)))))
        {
            var selector = FormattableString.Invariant($"SYN-{group.Key.Year:D4}-{group.Key.Year+1:D4}");
            var period = await authority.Facts(request.Token, "student_enrollment", group.Key.Student, ct, selector);
            if (period?.Facts is null) return 503;
            var candidates = period.Facts.Where(f => f.IdNumber == group.Key.Student && f.StartYear == group.Key.Year &&
                f.Status is "ENROLLED" or "COMPLETED").ToArray();
            if (candidates.Length == 0 || candidates.Select(f => (f.DepartmentCode,f.ProgramCode,f.Grade)).Distinct().Count() != 1) continue;
            if (await scope.HasGrant(request.Actor.Account,"history_read",group.Key.Year,candidates[0].DepartmentCode,ct))
                foreach (var row in group)
                    if ((!legacy || candidates.Any(f=>f.EnrollmentId==row.Enrollment && f.DepartmentCode==row.Department &&
                            f.ProgramCode==row.Program && f.Grade==row.Grade)) &&
                        (await scope.HistoricalAssignments(request.Actor.Id,row.OriginalStart,ct)).Any(a => CounselingScope.Matches(a,candidates[0])))
                        allowed.Add(row.HistoryId);
        }
        context.HttpContext.Items[HistoryIds] = allowed.ToArray();
        return 200;
    }

    private Task<int> DirectorReport(ActionExecutingContext context, VerifiedRequest request, int year, string[] departments)
    {
        string? employee = null;
        if (context.ActionArguments.BoundValue("filter") is MonthlyReportFilterDto monthly)
        {
            if (monthly.SchoolYearStart != year) return Task.FromResult(404);
            employee = monthly.EmployeeID;
        }
        if (context.ActionArguments.BoundValue("filter") is AppointmentReportingFilterDto totals)
            employee = totals.EmployeeID;
        if (employee is not null && !AuthorityClient.ValidId(employee)) return Task.FromResult(400);
        return CaseReadSet(context, request, year, employee, fact => departments.Contains(fact.DepartmentCode, StringComparer.Ordinal));
    }

    private sealed record TransferredAppointment(int AppointmentId,int EnrollmentId,string Department,string Program,int Grade);

    private async Task<int> CaseReadSet(ActionExecutingContext context, VerifiedRequest request, int year, string? employee,
        Func<EnrollmentFact,bool> inScope)
    {
        var ct = context.HttpContext.RequestAborted;
        var operation=(ControllerActionDescriptor)context.ActionDescriptor;
        var continuity=context.HttpContext.RequestServices.GetRequiredService<IConfiguration>()["Phase73B:CaseTransfersEnabled"]=="true";
        var managed=continuity && operation.ControllerName=="FollowUps";
        var clinical=continuity && operation.MethodInfo.GetCustomAttributes(typeof(CounselingAccessAttribute),false)
            .Cast<CounselingAccessAttribute>().Single().Policy==CounselingPolicy.Clinical;
        var ids = await scope.CurrentCases(employee,year,ct,managed);
        if (ids.Length > 256) return 503;
        var visible = new List<int>();
        // A receipt is an appointment-only read exception. Never add a student, report or clinical scope.
        var transfers = new Dictionary<int,TransferredAppointment>();
        if (employee==request.Actor.Id && operation.ControllerName=="Appointments" &&
            operation.ActionName==nameof(AppointmentsController.Select) &&
            CounselLink.Hosting.RestrictedRuntime.DirectorRevision(context.HttpContext.RequestServices.GetRequiredService<IConfiguration>()))
        {
            using var db=connections.CreateConnection();
            transfers=(await db.QueryAsync<TransferredAppointment>(new CommandDefinition(
                "SELECT AppointmentId,EnrollmentId,Department,Program,Grade FROM clauth.CurrentTransferredAppointment WHERE NewOwner=@employee AND SchoolYear=@start",
                new {employee,start=new DateTime(year,8,1)},cancellationToken:ct))).ToDictionary(x=>x.AppointmentId);
        }
        foreach (var student in ids.GroupBy(c => c.Student))
        {
            var facts = await authority.Facts(request.Token, "student_enrollment", student.Key, ct);
            if (facts?.Facts is null) return 503;
            var enrolled=facts.Facts.Where(f=>f.IdNumber==student.Key && f.StartYear==year && f.Status=="ENROLLED" && inScope(f)).ToArray();
            foreach (var candidate in student)
            {
                if (enrolled.Length==0)
                {
                    if (transfers.TryGetValue(candidate.AppointmentId,out var receipt) &&
                        facts.Facts.Any(f=>f.IdNumber==student.Key && f.StartYear==year && f.Status=="ENROLLED" &&
                            f.EnrollmentId==receipt.EnrollmentId && f.DepartmentCode==receipt.Department &&
                            f.ProgramCode==receipt.Program && f.Grade==receipt.Grade)) visible.Add(candidate.AppointmentId);
                    continue;
                }
                if (clinical && !managed && await HasTransferred(candidate.AppointmentId,ct) &&
                    (enrolled.Length!=1 || !await scope.HasGrant(request.Actor.Account,"history_read",year,enrolled[0].DepartmentCode,ct)))
                    continue;
                visible.Add(candidate.AppointmentId);
            }
        }
        context.HttpContext.Items[ReportCaseIds] = visible.ToArray();
        return 200;
    }

    private async Task<int> StudentDirectory(ActionExecutingContext context, VerifiedRequest request)
    {
        var ct = context.HttpContext.RequestAborted;
        var facts = await authority.Facts(request.Token, "student_enrollment", request.Actor.Id, ct);
        if (facts?.Facts is null) return 503;
        var year = CounselingScope.AcademicYear(facts.AsOf);
        var candidates = await scope.BookingCandidates(facts.Facts.Where(f => f.IdNumber == request.Actor.Id &&
            f.StartYear == year && f.Status == "ENROLLED").ToArray(), facts.AsOf, ct);
        if (candidates.Length > 32) return 503;
        var allowed = new List<string>();
        foreach (var candidate in candidates)
        {
            if (CounselingScope.Active(await authority.Facts(request.Token, "booking_target", candidate, ct)))
                allowed.Add(candidate);
        }
        context.HttpContext.Items[DirectoryIds] = allowed.ToArray();
        return 200;
    }

    private async Task<int> CounselorBooking(IDictionary<string, object?> values, VerifiedRequest request,
        int year, CancellationToken ct)
    {
        if (values.BoundValue("dto") is not CreateAppointmentDto dto || !AuthorityClient.ValidId(dto.IDNumber) ||
            dto.AppointmentTypeID is not (2 or 3 or 4) || !dto.AppointmentDate.HasValue) return 400;
        if (dto.EmployeeID is not null && dto.EmployeeID != request.Actor.Id) return 404;
        if (CounselingScope.AcademicYear(DateOnly.FromDateTime(dto.AppointmentDate.Value)) != year) return 404;
        var assignments=await scope.Assignments(request.Actor.Id,DateOnly.FromDateTime(dto.AppointmentDate.Value),ct,booking:true);
        var facts = await authority.Facts(request.Token, "student_enrollment", dto.IDNumber, ct);
        if (facts?.Facts is null) return 503;
        var eligible = facts.Facts.Where(f => f.IdNumber == dto.IDNumber && f.StartYear == year && f.Status == "ENROLLED" &&
            assignments.Any(a => CounselingScope.Matches(a,f))).ToArray();
        if (eligible.Length != 1) return 404;
        dto.EmployeeID = request.Actor.Id;
        dto.GradeOrYearLevel = eligible[0].Grade;
        dto.ProgramOrCourse = eligible[0].ProgramCode;
        return 200;
    }

    private async Task<int> CaseOperation(ActionExecutingContext context, VerifiedRequest request, CounselingPolicy policy,
        ControllerActionDescriptor operation, int year, Assignment[] assignments, int? caseId = null)
    {
        var values = context.ActionArguments;
        var ct = context.HttpContext.RequestAborted;
        var actor = request.Actor;
        var id = caseId ?? values.BoundValue("id") as int? ?? 0;
        if (id <= 0) return 400;
        DateTime? targetDay = values.BoundValue("dto") switch
        {
            ConfirmAppointmentDto confirmDate => confirmDate.ConfirmedDate?.Date,
            RescheduleDto reschedule => (reschedule.AppointmentDate ?? reschedule.NewStartDate)?.Date,
            _ => null
        };
        if (values.BoundValue("request") is RescheduleV2ProposalDto proposal &&
            AppointmentInput.TryWallTime(proposal.NewStart, out var target)) targetDay = target.Date;
        var query = Transaction.Current is null ? "" : "EXEC dbo.spCL_LockScheduleKeys @Id,@TargetDay;\n";
        CaseRow? row;
        var continuity = context.HttpContext.RequestServices.GetRequiredService<IConfiguration>()["Phase73B:CaseTransfersEnabled"]=="true";
        var managed=continuity && operation.ControllerName=="FollowUps";
        using (var connection = connections.CreateConnection())
        {
            var owner=managed ? "COALESCE((SELECT r.CurrentOwner FROM clauth.CaseResponsibility r WITH(HOLDLOCK) WHERE r.CaseId=a.AppointmentID),a.EmployeeID)" : "a.EmployeeID";
            row = await connection.QuerySingleOrDefaultAsync<CaseRow>(new CommandDefinition(query + """
                SELECT IDNumber AS Student,AppointmentStatusID AS Status,AppointmentDate AS ScheduleDate
                FROM dbo.Appointment a WITH(HOLDLOCK) WHERE AppointmentID=@Id AND
                """+" "+owner+"=@Employee;", new { Id = id, Employee = CounselingScope.Id(actor.Id), TargetDay = targetDay }, cancellationToken: ct));
        }
        if (row is null) return 404;
        if (row.ScheduleDate is null || CounselingScope.AcademicYear(DateOnly.FromDateTime(row.ScheduleDate.Value)) != year)
            return 404;
        var facts = await authority.Facts(request.Token, "student_enrollment", row.Student, ct);
        if (facts?.Facts is null) return 503;
        var eligible = facts.Facts.Where(f => f.IdNumber == row.Student && f.StartYear == year && f.Status == "ENROLLED" &&
            assignments.Any(a => CounselingScope.Matches(a, f))).ToArray();
        if (eligible.Length == 0) return 404;
        if (row.Status == 6) return 409;
        var transferred=continuity && await HasTransferred(id,ct);
        if (transferred && operation.ControllerName!="ClinicalCompletion" && !managed &&
            (!HttpMethods.IsGet(context.HttpContext.Request.Method) || policy==CounselingPolicy.Clinical &&
                (eligible.Length!=1 || !await scope.HasGrant(actor.Account,"history_read",year,eligible[0].DepartmentCode,ct))))
            return 404;
        var permission = policy == CounselingPolicy.Clinical ? operation.ControllerName switch
        {
            "ClinicalCompletion" => "clinical_completion",
            "FollowUps" => "clinical_followup",
            _ when HttpMethods.IsGet(context.HttpContext.Request.Method) => "clinical_read",
            _ => "legacy_clinical_write"
        } : operation.ActionName switch
        {
            nameof(AppointmentsController.Complete) => "legacy_attendance",
            "Reschedule" => "legacy_reschedule",
            _ => null
        };
        if (managed && transferred)
        {
            permission="clinical_followup";
            if (eligible.Length!=1) return 404;
            DateTime? serviceDate=values.BoundValue("body") switch
            {
                CreateFollowUpRequest draft => draft.ScheduledStartAt,
                CounselorFollowUpRescheduleRequest change => change.NewStartAt,
                _ => null
            };
            if (serviceDate is { } date && (CounselingScope.AcademicYear(DateOnly.FromDateTime(date))!=year ||
                !(await scope.Assignments(actor.Id,DateOnly.FromDateTime(date),ct,booking:true)).Any(a=>CounselingScope.Matches(a,eligible[0]))))
                return 404;
            if (values.BoundValue("body") is CounselorFollowUpRescheduleRequest && values.BoundValue("followUpId") is int followUp)
            {
                using var connection=connections.CreateConnection();
                var pending=await connection.ExecuteScalarAsync<int>(new CommandDefinition("""
                    SELECT COUNT(*) FROM dbo.SessionFollowUp WITH(UPDLOCK,HOLDLOCK)
                    WHERE OriginalAppointmentId=@id AND FollowUpStatus='Pending' AND ScheduledStartAt IS NOT NULL AND FollowUpId<>@followUp;
                    """,new {id,followUp},cancellationToken:ct));
                if (pending!=0)
                {
                    context.HttpContext.Items[CareConflict]="active_managed_followup";
                    return 409;
                }
            }
            if (values.BoundValue("body") is CreateFollowUpRequest create)
            {
                using var connection=connections.CreateConnection();
                var allowed=await connection.ExecuteScalarAsync<bool>(new CommandDefinition("""
                    SELECT CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM clauth.CaseResponsibility r WITH(HOLDLOCK)
                      JOIN clauth.ClinicalHandoff h WITH(HOLDLOCK) ON h.CaseId=r.CaseId AND h.RecipientAccount=r.CurrentAccount
                      JOIN clauth.ClinicalHandoffItem i WITH(HOLDLOCK) ON i.HandoffId=h.HandoffId
                      WHERE r.CaseId=@id AND r.CurrentAccount=@Account AND i.ItemType='assessment' AND i.ItemId=@AssessmentID
                        AND h.RevokedUtc IS NULL AND h.ActivatedUtc IS NOT NULL AND h.ExpiresUtc>SYSUTCDATETIME()) THEN 1 ELSE 0 END);
                    """,new {id,actor.Account,create.AssessmentID},cancellationToken:ct));
                if (!allowed)
                {
                    context.HttpContext.Items[CareConflict]="care_records_restricted";
                    return 409;
                }
                if (!await scope.HasGrant(actor.Account,"clinical_read",year,eligible[0].DepartmentCode,ct) ||
                    !await scope.HasGrant(actor.Account,"clinical_handoff_accept",year,eligible[0].DepartmentCode,ct)) return 403;
            }
        }
        if (permission is not null)
        {
            EnrollmentFact? granted = null;
            foreach (var fact in eligible)
            {
                if (await scope.HasGrant(actor.Account, permission, year, fact.DepartmentCode, ct))
                {
                    granted = fact;
                    break;
                }
            }
            if (granted is null) return 403;
            if (operation.ControllerName is "ClinicalCompletion" or "ClinicalFollowUpAppointments")
                context.HttpContext.Items[ClinicalPermit] = new ClinicalWritePermit(actor, granted,facts.AsOf);
        }
        if (policy == CounselingPolicy.StudentOrCounselor) return BindProposal(values, actor);
        if (values.BoundValue("dto") is ConfirmAppointmentDto confirm)
        {
            if (confirm.EmployeeID != actor.Id) return 404;
            confirm.EmployeeID = actor.Id;
        }
        if (values.BoundValue("dto") is ClinicalCompletionRequest clinical)
        {
            if (clinical.EmployeeId != actor.Id) return 404;
            clinical.EmployeeId = actor.Id;
        }
        if (values.BoundValue("dto") is CounselingSessionDto session)
        {
            if (session.EmployeeID is not null && session.EmployeeID != actor.Id ||
                session.IDNumber is not null && session.IDNumber != row.Student) return 404;
            session.EmployeeID = actor.Id;
            session.IDNumber = row.Student;
        }
        if (values.BoundValue("filter") is CounselingSessionFilterDto sessions)
        {
            if (sessions.SearchIDNumber is not null && sessions.SearchIDNumber != row.Student) return 404;
            sessions.SearchIDNumber = row.Student;
        }
        if (values.BoundValue("filter") is ClinicalTrackingFilterDto tracking)
        {
            if (tracking.SearchIDNumber is not null && tracking.SearchIDNumber != row.Student ||
                tracking.SearchEmployeeID is not null && tracking.SearchEmployeeID != actor.Id) return 404;
            tracking.SearchAppointmentID = id;
            tracking.SearchIDNumber = row.Student;
            tracking.SearchEmployeeID = actor.Id;
        }
        if (values.BoundValue("filter") is ClinicalFollowUpDetailsFilterDto details)
        {
            if (details.SearchIDNumber is not null && details.SearchIDNumber != row.Student ||
                details.SearchEmployeeID is not null && details.SearchEmployeeID != actor.Id) return 404;
            details.SearchAppointmentID = id;
            details.SearchIDNumber = row.Student;
            details.SearchEmployeeID = actor.Id;
        }
        if (operation.ControllerName == "Clinical" && HttpMethods.IsGet(context.HttpContext.Request.Method))
            context.HttpContext.Items[ReportCaseIds] = new[] { id };
        return 200;
    }

    private async Task<bool> HasTransferred(int id,CancellationToken ct)
    {
        using var connection=connections.CreateConnection();
        return await connection.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM clauth.CaseTransferEvent WITH(HOLDLOCK) WHERE CaseId=@id)
                THEN 1 ELSE 0 END);
            """,new {id},cancellationToken:ct));
    }

    private static readonly object CareConflict=new();

    private async Task<(int Status,int Id)> ResolveClinicalCase(IDictionary<string,object?> values,
        CounselingActor actor, ControllerActionDescriptor operation, CancellationToken ct,bool continuity)
    {
        var dto = values.BoundValue("dto");
        var body = values.BoundValue("body");
        var filter = values.BoundValue("filter");
        if (dto is CounselingSessionDto session) return (200,session.AppointmentID);
        if (filter is CounselingSessionFilterDto sessions)
        {
            if (sessions.SearchEmployeeID is not null && sessions.SearchEmployeeID != actor.Id) return (404,0);
            sessions.SearchEmployeeID = actor.Id;
            if (sessions.SearchAppointmentID is not { } id) return (503,0);
            return (200,id);
        }

        var mode = ChildSelector.Assessment;
        var selected = dto switch
        {
            StudentAssessmentDto assessment => assessment.SessionID,
            SessionFollowUpDto followUp => followUp.AssessmentID,
            StudentAssessmentUpdateDto => values.BoundValue("assessmentId") as int?,
            SessionFollowUpUpdateDto => values.BoundValue("followUpId") as int?,
            _ => null
        };
        if (dto is StudentAssessmentDto) mode = ChildSelector.Session;
        if (dto is SessionFollowUpUpdateDto) mode = ChildSelector.FollowUp;
        if (filter is StudentAssessmentFilterDto assessments)
        {
            selected = assessments.SearchAssessmentID ?? assessments.SearchSessionID;
            if (assessments.SearchAssessmentID is null) mode = ChildSelector.Session;
        }
        if (filter is SessionFollowUpFilterDto followUps) selected = followUps.SearchAssessmentID;
        if (filter is ClinicalTrackingFilterDto tracking)
        {
            if (tracking.SearchAppointmentID is { } id) return (200,id);
            selected = tracking.SearchSessionID;
            mode = ChildSelector.Session;
        }
        if (filter is ClinicalFollowUpDetailsFilterDto details)
        {
            if (details.SearchAppointmentID is { } id) return (200,id);
            selected = details.SearchAssessmentID ?? details.SearchSessionID;
            mode = details.SearchAssessmentID is not null ? ChildSelector.Assessment : ChildSelector.Session;
        }
        if (operation.ControllerName == "FollowUps")
        {
            var employee = body switch
            {
                CreateFollowUpRequest create => create.EmployeeID,
                CounselorDecisionRequest decision => decision.EmployeeID,
                CounselorFollowUpRescheduleRequest schedule => schedule.EmployeeID,
                CompleteFollowUpRequest complete => complete.EmployeeID,
                CancelFollowUpRequest cancel => cancel.EmployeeID,
                _ => null
            };
            if (employee != actor.Id) return (404,0);
            if (body is CreateFollowUpRequest createRequest)
                selected = createRequest.AssessmentID;
            else if (values.BoundValue("requestId") is int requestId)
                (mode,selected) = (ChildSelector.Decision,requestId);
            else
                (mode,selected) = (ChildSelector.FollowUp,values.BoundValue("followUpId") as int?);
        }

        if (selected is null) return (503,0);
        if (selected <= 0) return (400,0);
        var idForChild = await scope.ResolveChild(mode,selected.Value,actor.Id,ct,continuity && operation.ControllerName=="FollowUps");
        if (idForChild is null || body is CreateFollowUpRequest createBody && createBody.OriginalAppointmentID != idForChild)
            return (404,0);
        return (200,idForChild.Value);
    }

    private async Task<int> StudentBooking(ActionExecutingContext context, VerifiedRequest request)
    {
        var values = context.ActionArguments;
        var actor = request.Actor;
        var ct = context.HttpContext.RequestAborted;
        var dto = values.BoundValue("dto");
        if (dto is SubmitDraftDto submit)
        {
            if (submit.IDNumber != actor.Id) return 404;
            if (values.BoundValue("appointmentId") is not int appointmentId || appointmentId <= 0) return 400;
            BookingTarget? selected;
            using (var connection = connections.CreateConnection())
                selected = await connection.QuerySingleOrDefaultAsync<BookingTarget>(new CommandDefinition("""
                    EXEC dbo.spCL_LockScheduleKeys @Id;
                    SELECT EmployeeID AS Employee,AppointmentDate AS ScheduleDay FROM dbo.Appointment WITH(UPDLOCK,HOLDLOCK)
                    WHERE AppointmentID=@Id AND IDNumber=@Student AND AppointmentStatusID=5 AND AppointmentTypeID=1;
                    """, new { Id = appointmentId, Student = CounselingScope.Id(actor.Id) }, cancellationToken: ct));
            if (selected is null) return 404;
            if (!AuthorityClient.ValidId(selected.Employee) || !selected.ScheduleDay.HasValue) return 400;
            var submitted=await EligibleBooking(request,selected.Employee!,selected.ScheduleDay,ct);
            if (submitted.Fact is { } submittedFact) context.HttpContext.Items[BookingEnrollment]=submittedFact;
            return submitted.Status;
        }
        if (dto is DraftAppointmentDto draft)
        {
            if (draft.IDNumber != actor.Id) return 404;
            if (draft.AppointmentTypeID is not (null or 1)) return 403;
            draft.IDNumber = actor.Id;
            draft.GradeOrYearLevel = null;
            draft.ProgramOrCourse = null;
            draft.ReferredBy = null;
            draft.ReferralDate = null;
            if (draft.EmployeeID is not null)
            {
                if (!AuthorityClient.ValidId(draft.EmployeeID)) return 400;
                var eligibility = await EligibleBooking(request, draft.EmployeeID, draft.AppointmentDate, ct);
                if (eligibility.Fact is not { } fact) return eligibility.Status;
                draft.GradeOrYearLevel = fact.Grade;
                draft.ProgramOrCourse = fact.ProgramCode;
            }
            draft.AppointmentTypeID = 1;
            return 200;
        }
        if (dto is not CreateAppointmentDto create) return 403;
        if (create.IDNumber != actor.Id) return 404;
        if (create.AppointmentTypeID is not (null or 1) || !AuthorityClient.ValidId(create.EmployeeID)) return 400;
        var eligible = await EligibleBooking(request, create.EmployeeID!, create.AppointmentDate, ct);
        if (eligible.Fact is not { } enrollment) return eligible.Status;
        context.HttpContext.Items[BookingEnrollment]=enrollment;
        create.IDNumber = actor.Id;
        create.GradeOrYearLevel = enrollment.Grade;
        create.ProgramOrCourse = enrollment.ProgramCode;
        create.AppointmentTypeID = 1;
        create.ReferredBy = null;
        create.ReferralDate = null;
        return 200;
    }

    private async Task<int> Availability(ActionExecutingContext context, VerifiedRequest request)
    {
        if (context.ActionArguments.BoundValue("employeeId") is not string employee || !AuthorityClient.ValidId(employee))
            return 400;
        var eligibility = await EligibleBooking(request, employee, context.ActionArguments.BoundValue("startDate") as DateTime?,
            context.HttpContext.RequestAborted);
        return eligibility.Fact is { } fact && !DatesInYear(context.ActionArguments,fact.StartYear) ? 404 : eligibility.Status;
    }

    private static bool DatesInYear(IDictionary<string, object?> values, int year) =>
        values.BoundValue("startDate") is DateTime start && values.BoundValue("endDate") is DateTime end &&
        CounselingScope.AcademicYear(DateOnly.FromDateTime(start)) == year &&
        CounselingScope.AcademicYear(DateOnly.FromDateTime(end)) == year;

    private async Task<(int Status, EnrollmentFact? Fact)> EligibleBooking(VerifiedRequest request,
        string employee, DateTime? day, CancellationToken ct)
    {
        var facts = await authority.Facts(request.Token, "student_enrollment", request.Actor.Id, ct);
        var service = await authority.Facts(request.Token, "booking_target", employee, ct);
        if (facts?.Facts is null) return (503, null);
        if (!CounselingScope.Active(service) || !await scope.Roster(employee,facts.AsOf,ct)) return (404, null);
        var year = CounselingScope.AcademicYear(facts.AsOf);
        if (day is not null && CounselingScope.AcademicYear(DateOnly.FromDateTime(day.Value)) != year) return (404, null);
        if (day is { } bookedDay && service?.Service?.EffectiveTo is { } through &&
            DateOnly.FromDateTime(bookedDay)>=through) return (404,null);
        var assignments = await scope.Assignments(employee,day.HasValue ? DateOnly.FromDateTime(day.Value) : facts.AsOf,ct,booking:true);
        var matches = facts.Facts.Where(f => f.IdNumber == request.Actor.Id && f.StartYear == year && f.Status == "ENROLLED" &&
            assignments.Any(a => CounselingScope.Matches(a, f))).ToArray();
        return matches.Length == 1 ? (200, matches[0]) : (404, null);
    }

    private static int BindAppointmentRead(IDictionary<string, object?> values, CounselingActor actor)
    {
        if (values.BoundValue("filter") is not AppointmentFilterDto filter) return 400;
        if (filter.SearchIDNumber is not null && filter.SearchIDNumber != actor.Id) return 404;
        if (filter.SearchReferredBy is not null || filter.SearchReferralStart is not null || filter.SearchReferralEnd is not null)
            return 403;
        filter.SearchIDNumber = actor.Id;
        return 200;
    }

    private static int BindCounselorAppointments(IDictionary<string, object?> values, CounselingActor actor)
    {
        if (values.BoundValue("filter") is not AppointmentFilterDto filter ||
            filter.SearchEmployeeID is not null && filter.SearchEmployeeID != actor.Id)
            return 404;
        filter.SearchEmployeeID = actor.Id;
        return 200;
    }

    private static int BindStudent(IDictionary<string, object?> values, CounselingActor actor)
    {
        if (values.BoundValue("filter") is NotificationFilterDto filter)
        {
            if (filter.SearchIDNumber is not null && filter.SearchIDNumber != actor.Id) return 404;
            filter.SearchIDNumber = actor.Id;
            return 200;
        }
        if (values.BoundValue("dto") is ConditionalStudentConfirmDto confirm)
        {
            if (confirm.IDNumber != actor.Id) return 404;
            confirm.IDNumber = actor.Id;
            return 200;
        }
        if (values.BoundValue("dto") is StudentIdNumberDto legacy)
        {
            if (legacy.IDNumber != actor.Id) return 404;
            legacy.IDNumber = actor.Id;
            return 200;
        }
        if (values.BoundValue("body") is StudentFollowUpRescheduleRequest followUp)
        {
            if (followUp.IDNumber != actor.Id) return 404;
            followUp.IDNumber = actor.Id;
            return 200;
        }
        return Bind(values, "idNumber", actor.Id) ? 200 : 404;
    }

    private static int BindProposal(IDictionary<string, object?> values, CounselingActor actor)
    {
        var role = actor.Student ? "Student" : "Counselor";
        if (values.BoundValue("request") is RescheduleV2ProposalDto proposal)
            return proposal.ActorID == actor.Id && proposal.ActorRole == role ? 200 : 404;
        if (values.BoundValue("request") is RescheduleV2DecisionDto decision)
            return decision.ActorID == actor.Id && decision.ActorRole == role ? 200 : 404;
        return Bind(values, "actorId", actor.Id) && Bind(values, "actorRole", role) ? 200 : 404;
    }

    private static bool Bind(IDictionary<string, object?> values, string key, string canonical)
    {
        if (values.TryGetValue(key, out var value) && value is not null && !Equals(value, canonical)) return false;
        values[key] = canonical;
        return true;
    }

    private sealed record CaseRow(string Student, int Status, DateTime? ScheduleDate);
    private sealed record BookingTarget(string? Employee, DateTime? ScheduleDay);
    internal static readonly object ReportCaseIds = new();
    internal static readonly object ReportOwner = new();
    internal static readonly object DirectoryIds = new();
    internal static readonly object HistoryIds = new();
    internal static readonly object ClinicalPermit = new();
    internal static readonly object ScopeDay = new();
    internal static readonly object BookingEnrollment = new();
    internal static readonly object AssignmentView = new();
}

internal sealed record ClinicalWritePermit(CounselingActor Actor, EnrollmentFact Enrollment,DateOnly AsOf);
internal sealed record DirectorAssignmentView(string[] Departments, int Year,DateOnly AsOf);

internal static class BoundArguments
{
    internal static object? BoundValue(this IDictionary<string, object?> arguments, string name) =>
        arguments.TryGetValue(name, out var value) ? value : null;
}
