namespace CounselLink.API.Authorization;

internal sealed partial class DirectorManagement
{
    private const string RequestedWorkRead="director_work_review";
    private const string ConfirmedWorkRead="director_confirmed_work_read";
    private const string StudentIdRead="director_student_id_read";

    private static void MapAppointmentLists(RouteGroupBuilder group,bool combinedCatalog)
    {
        if (combinedCatalog) group.MapGet("/appointment-list-years",(HttpContext http,string view,DirectorManagement service) =>
            service.ReadAppointmentListYears(http,view));
        group.MapGet("/work-items",(HttpContext http,int year,string department,long? after,int? limit,DirectorManagement service) =>
            service.ReadAppointmentList(http,year,department,after,limit,confirmed:false));
        group.MapGet("/confirmed-work-items",(HttpContext http,int year,string department,long? after,int? limit,DirectorManagement service) =>
            service.ReadAppointmentList(http,year,department,after,limit,confirmed:true));
    }

    // Discovery is list-specific, not a workload or mutation grant. The list still reauthorizes every read.
    private Task<IResult> ReadAppointmentListYears(HttpContext http,string view)
    {
        if (view is not ("requested" or "confirmed")) return Task.FromResult<IResult>(Results.BadRequest());
        var capability=view=="requested" ? RequestedWorkRead : ConfirmedWorkRead;
        return Within(http,false,async (store,request,ct) =>
        {
            var grants=(await store.DashboardDepartments(request.Actor.Account,capability,null)).ToArray();
            if (grants.Length==0) throw new ManagementFailure(403,"operation_forbidden");
            foreach (var grant in grants)
            {
                await store.Grants(request.Actor.Account,capability,grant.Year,[grant.Department]);
                if (await authority.DirectorFacts(request.Token,null,grant.Department,grant.Year,null,null,capability,ct) is null)
                    throw new ManagementFailure(503,"authorization_unavailable");
            }
            var years=await store.DashboardYears(grants.Select(g=>g.Year).Distinct().ToArray());
            return Results.Ok(new { view,years=years.Select(y=>new {
                academicYear=y.Year,academicYearLabel=y.Label,startDate=DateOnly.FromDateTime(y.StartDate),
                endDateExclusive=DateOnly.FromDateTime(y.EndDate),authorizedDepartments=grants.Where(g=>g.Year==y.Year).Select(g=>g.Department).ToArray(),
                periods=Array.Empty<object>() }) });
        },isolation:System.Data.IsolationLevel.Serializable);
    }

    private Task<IResult> ReadAppointmentList(HttpContext http,int year,string department,long? after,int? limit,bool confirmed)
    {
        if (!ManagementStore.Departments.Contains(department) || after is <0 or >int.MaxValue || limit is <1 or >100)
            return Task.FromResult<IResult>(Results.BadRequest());

        return Within(http,false,async (store,request,ct) =>
        {
            var capability=confirmed ? ConfirmedWorkRead : RequestedWorkRead;
            await store.Grants(request.Actor.Account,capability,year,[department]);
            if (await authority.DirectorFacts(request.Token,null,department,year,null,null,capability,ct) is null)
                return Results.NotFound();

            var search=http.Request.Query.TryGetValue("studentId",out var values);
            var canReadStudentId=await store.HasGrant(request.Actor.Account,StudentIdRead,year,department);
            if (search && !canReadStudentId)
                throw new ManagementFailure(403,"operation_forbidden");
            if (canReadStudentId && await authority.DirectorFacts(request.Token,null,department,year,null,null,StudentIdRead,ct) is null)
                return Results.NotFound();
            if (search && (values.Count!=1 || !AuthorityClient.ValidId(values[0])))
                return Results.BadRequest(new { code="invalid_student_id" });

            var pageSize=limit ?? 25;
            var items=(await store.Queue(department,(int)(after ?? 0),pageSize,confirmed,canReadStudentId,
                search ? values[0] : null)).ToArray();
            return Results.Ok(new { items,next=items.Length==pageSize ? items[^1].AppointmentId : (int?)null,canReadStudentId });
        });
    }
}
