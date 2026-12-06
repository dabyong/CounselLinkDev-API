namespace CounselLink.API.Authorization;

internal sealed partial class DirectorManagement
{
    private const string RequestedWorkRead="director_work_review";
    private const string ConfirmedWorkRead="director_confirmed_work_read";
    private const string StudentIdRead="director_student_id_read";

    private static void MapAppointmentLists(RouteGroupBuilder group)
    {
        group.MapGet("/work-items",(HttpContext http,int year,string department,long? after,int? limit,DirectorManagement service) =>
            service.ReadAppointmentList(http,year,department,after,limit,confirmed:false));
        group.MapGet("/confirmed-work-items",(HttpContext http,int year,string department,long? after,int? limit,DirectorManagement service) =>
            service.ReadAppointmentList(http,year,department,after,limit,confirmed:true));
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
