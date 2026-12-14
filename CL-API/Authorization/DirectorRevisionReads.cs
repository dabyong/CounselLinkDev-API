using System.Data;

namespace CounselLink.API.Authorization;

internal sealed record DirectorReportFilter(DateOnly? StartDate,DateOnly? EndDate,string? Department,
    string? Counselor,string? Program,string? Gender,string? Reason,int? AppointmentType,int? ConcernCategory,
    int? AppointmentStatus,int? AttendanceStatus,int? Grade,string? Section);

internal sealed record DirectorActiveCase(int AppointmentId,string EmployeeId,string? StudentId,int? Grade,
    string? Program,string? Section,string? Concern,string? AppointmentReason,string? AppointmentType,DateTime? Date,TimeSpan? Start,
    TimeSpan? End,string? Department,string? TransferBlock);

internal sealed partial class DirectorManagement
{
    private static void MapDirectorRevisionReads(RouteGroupBuilder group)
    {
        group.MapPost("/dashboard/report",(HttpContext http,DirectorManagement service)=>service.ReadFilteredReport(http));
        group.MapGet("/dashboard/filter-options",(HttpContext http,string? department,DirectorManagement service)=>
            service.ReadFilterOptions(http,department));
        group.MapGet("/active-cases",(HttpContext http,string employeeId,int year,string department,int? after,
            int? limit,DirectorManagement service)=>service.ReadActiveCases(http,employeeId,year,department,after,limit));
    }

    private static bool ReportDimension(string? value,int length) =>
        value is null || value.Length>0 && value.Length<=length && !value.Any(char.IsControl);

    private async Task<IResult> ReadFilteredReport(HttpContext http)
    {
        DirectorReportFilter? filter;
        try { filter=await http.Request.ReadFromJsonAsync<DirectorReportFilter>(Json,http.RequestAborted); }
        catch (Exception error) when (error is System.Text.Json.JsonException or InvalidOperationException)
        { return Results.BadRequest(); }
        if (filter is null || (filter.StartDate is null)!=(filter.EndDate is null) ||
            filter.Department is not null && !ManagementStore.Departments.Contains(filter.Department) ||
            filter.Counselor is not null && !AuthorityClient.ValidId(filter.Counselor) ||
            !ReportDimension(filter.Program,50) || !ReportDimension(filter.Gender,20) ||
            !ReportDimension(filter.Reason,120) || !ReportDimension(filter.Section,32) ||
            filter.Grade is <1 or >12 || filter.AppointmentType is <=0 || filter.AppointmentStatus is <=0 ||
            filter.ConcernCategory is <=0 || filter.AttendanceStatus is <=0)
            return Results.BadRequest();
        var today=DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8));
        var month=new DateOnly(today.Year,today.Month,1);
        var start=filter.StartDate ?? month;
        var end=filter.EndDate ?? month.AddMonths(1).AddDays(-1);
        if (start.Year<1900 || end.Year>2199 || end.DayNumber-start.DayNumber is <0 or >365)
            return Results.BadRequest();

        return await Within(http,false,async (store,request,ct) =>
        {
            await RequireDirectorService(request,ct);
            var report=await store.One<string>("""
                EXEC clauth.ReadDirectorDashboardReport @account,@startDate,@endDate,@department,@employee,
                    @program,@gender,@reason,@type,@concern,@status,@attendance,@grade,@section;
                """,new { request.Actor.Account,startDate=ManagementStore.Day(start),endDate=ManagementStore.Day(end),
                    filter.Department,employee=filter.Counselor,filter.Program,filter.Gender,filter.Reason,
                    type=filter.AppointmentType,concern=filter.ConcernCategory,status=filter.AppointmentStatus,
                    attendance=filter.AttendanceStatus,filter.Grade,filter.Section });
            if (report is null) throw new ManagementFailure(503,"report_unavailable");
            return Results.Content(report,"application/json");
        },isolation:IsolationLevel.Serializable);
    }

    private Task<IResult> ReadFilterOptions(HttpContext http,string? department)
    {
        if (department is not null && !ManagementStore.Departments.Contains(department))
            return Task.FromResult<IResult>(Results.BadRequest());
        return Within(http,false,async (store,request,ct) =>
        {
            await RequireDirectorService(request,ct);
            var report=await store.One<string>("EXEC clauth.ReadDirectorReportOptions @account,@department;",
                new { request.Actor.Account,department });
            if (report is null) throw new ManagementFailure(503,"report_unavailable");
            return Results.Content(report,"application/json");
        });
    }

    private async Task RequireDirectorService(VerifiedRequest request,CancellationToken ct)
    {
        var service=await authority.Facts(request.Token,"employee_service",request.Actor.Id,ct);
        if (service is null || !CounselingScope.Active(service))
            throw new ManagementFailure(403,"operation_forbidden");
    }

    private Task<IResult> ReadActiveCases(HttpContext http,string employee,int year,string department,int? after,int? limit)
    {
        if (!AuthorityClient.ValidId(employee) || !ManagementStore.Departments.Contains(department) ||
            after is <0 || limit is <1 or >50) return Task.FromResult<IResult>(Results.BadRequest());
        http.Response.Headers.CacheControl="no-store";
        var enabled=ConfirmedTransfers.Enabled(http.RequestServices.GetRequiredService<IConfiguration>());
        return Within(http,false,async (store,request,ct) =>
        {
            await store.Grants(request.Actor.Account,ConfirmedWorkRead,year,[department]);
            if (await authority.DirectorFacts(request.Token,null,department,year,null,null,ConfirmedWorkRead,ct) is null)
                return Results.NotFound();
            var includeStudent=await store.HasGrant(request.Actor.Account,StudentIdRead,year,department) &&
                await authority.DirectorFacts(request.Token,null,department,year,null,null,StudentIdRead,ct) is not null;
            var pageSize=limit ?? 25;
            var rows=(await store.Many<DirectorActiveCase>("""
                EXEC clauth.ReadDirectorActiveCases @account,@employee,@year,@department,@includeStudent,@enabled,@after,@limit;
                """,new { request.Actor.Account,employee,year,department,includeStudent,enabled,after=after ?? 0,limit=pageSize })).ToArray();
            var items=new List<object>(Math.Min(pageSize,rows.Length));
            foreach (var row in rows.Take(pageSize))
            {
                var operational=row.TransferBlock is null ? await store.Operational(row.AppointmentId) : null;
                var reason=row.TransferBlock ?? (operational is { Consistent:true } && operational.Owner==employee
                    ? null : "appointment_version_unverified");
                items.Add(new { row,transfer=new { available=reason is null,reason,version=reason is null ? operational?.Version : null } });
            }
            return Results.Ok(new { items,next=rows.Length>pageSize ? rows[pageSize-1].AppointmentId : (int?)null });
        });
    }
}
