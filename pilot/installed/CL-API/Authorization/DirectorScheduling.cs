using System.Globalization;
using System.Text.Json;

namespace CounselLink.API.Authorization;

internal sealed record ScheduleWindow(int Weekday,TimeOnly StartTime,TimeOnly EndTime);
internal sealed record ScheduleChange(string Kind,ScheduleWindow[] Windows,int? TemplateId=null);

internal sealed partial class DirectorManagement
{
    private const string ScheduleRead="director_schedule_read";
    private const string ScheduleWrite="director_schedule_write";

    private static bool ValidSchedule(DirectorCommand command)
    {
        if (!AuthorityClient.ValidId(command.EmployeeId) || command.EmployeeId=="EMP0307" ||
            command.Destination is not null || command.Program is not null || command.Grade is not null ||
            command.HandoffId is not null || command.HandoffExpiresUtc is not null || command.HandoffItems is not null ||
            command.To is not { } to || to<=command.From || to.DayNumber-command.From.DayNumber>366 ||
            command.ExpectedVersion is not { Length:16 } version ||
            !long.TryParse(version,NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out var revision) || revision<0)
            return false;
        if (command.Operation=="withdraw_schedule") return command.Id>0 && command.Schedule is null;
        if (command.Id is not null || command.Schedule is not { Windows: { Length:<=70 } windows } change ||
            change.Kind is not ("weekly" or "availability" or "break" or "leave" or "closure") ||
            change.Kind!="weekly" && to.DayNumber-command.From.DayNumber!=1 ||
            change.TemplateId.HasValue && (change.Kind!="weekly" || change.TemplateId!=1 || windows.Length!=0) ||
            change.Kind=="weekly" && change.TemplateId is null && windows.Length==0)
            return false;
        return windows.All(w=>w is not null && w.Weekday is >=0 and <=4 &&
            w.StartTime.Ticks%TimeSpan.TicksPerSecond==0 && w.EndTime.Ticks%TimeSpan.TicksPerSecond==0 &&
            w.StartTime<w.EndTime);
    }

    private static async Task ScheduleScope(ManagementStore store,VerifiedRequest request,string employee,int year,
        string department,DateOnly from,DateOnly to,DirectorFact fact,string capability)
    {
        var first=ManagementStore.Day(from);
        var end=ManagementStore.Day(to);
        if (year!=ManagementStore.Year || first<ManagementStore.Start || end>ManagementStore.End ||
            fact.EffectiveFrom>first || fact.EffectiveTo<end)
            throw new ManagementFailure(409,"effective_period_invalid");
        var known=await store.EmployeeScopes(employee,first);
        var effective=await store.Many<ScheduleScopeDay>("""
            ;WITH Days AS (
                SELECT @first AS Day
                UNION ALL SELECT DATEADD(day,1,Day) FROM Days WHERE DATEADD(day,1,Day)<@end
            )
            SELECT DISTINCT d.Day,s.Department
            FROM Days d CROSS APPLY clauth.EffectiveCounselorScope(d.Day) s
            WHERE s.EmployeeID=@employee AND s.SchoolYear=@yearStart
            OPTION (MAXRECURSION 366);
            """,new { first,end,employee,yearStart=ManagementStore.Start });
        var scope=effective.ToArray();
        var departments=known.Concat(scope.Select(s=>s.Department)).Distinct(StringComparer.Ordinal).ToArray();
        if (!departments.Contains(department,StringComparer.Ordinal) ||
            scope.Select(s=>s.Day).Distinct().Count()!=to.DayNumber-from.DayNumber)
            throw new ManagementFailure(404,"resource_not_found");
        await store.Grants(request.Actor.Account,capability,year,departments);
    }

    private sealed record ScheduleScopeDay(DateTime Day,string Department);
    private sealed record Publication(long Revision,string Kind,DateTime EffectiveFrom,DateTime EffectiveTo,int? TemplateId);
    private sealed record PublishedWindow(long Revision,byte Weekday,TimeSpan StartTime,TimeSpan EndTime);

    private Task<IResult> ReadSchedule(HttpContext http,string employee,int year,string department,DateOnly from,DateOnly to)
    {
        if (!AuthorityClient.ValidId(employee) || !ManagementStore.Departments.Contains(department) ||
            to<=from || to.DayNumber-from.DayNumber>42 ||
            http.Request.Query.Any(q=>q.Key is not ("year" or "department" or "from" or "to") || q.Value.Count!=1))
            return Task.FromResult<IResult>(Results.BadRequest());
        return Within(http,false,async (store,request,ct)=>
        {
            await store.Grants(request.Actor.Account,ScheduleRead,year,[department]);
            var fact=await authority.DirectorFacts(request.Token,employee,department,year,null,null,ScheduleRead,ct);
            if (fact is not { Eligible:true }) return Results.NotFound();
            await ScheduleScope(store,request,employee,year,department,from,to,fact,ScheduleRead);
            var args=new { employee,first=ManagementStore.Day(from),end=ManagementStore.Day(to) };
            var version=await store.One<long>("SELECT Revision FROM clauth.ScheduleRevision WHERE EmployeeId=@employee;",args);
            var rows=await store.Many<Publication>("""
                SELECT Revision,Kind,EffectiveFrom,EffectiveTo,TemplateId
                FROM clauth.SchedulePublication WHERE EmployeeId=@employee AND WithdrawnByRevision IS NULL
                  AND EffectiveFrom<@end AND EffectiveTo>@first ORDER BY Revision;
                """,args);
            var windows=await store.Many<PublishedWindow>("""
                SELECT p.Revision,r.Weekday,r.StartTime,r.EndTime
                FROM clauth.SchedulePublication p JOIN clauth.SchedulePublicationRange r
                  ON r.EmployeeId=p.EmployeeId AND r.Revision=p.Revision
                WHERE p.EmployeeId=@employee AND p.WithdrawnByRevision IS NULL
                  AND p.EffectiveFrom<@end AND p.EffectiveTo>@first
                UNION ALL
                SELECT p.Revision,t.Weekday,t.StartTime,t.EndTime
                FROM clauth.SchedulePublication p JOIN clauth.ScheduleTemplateRange t ON t.TemplateId=p.TemplateId
                WHERE p.EmployeeId=@employee AND p.WithdrawnByRevision IS NULL
                  AND p.EffectiveFrom<@end AND p.EffectiveTo>@first
                ORDER BY Revision,Weekday,StartTime;
                """,args);
            var lookup=windows.ToLookup(w=>w.Revision);
            http.Response.Headers.CacheControl="no-store";
            return Results.Ok(new { employeeId=employee,year,department,from,to,version=version.ToString("X16"),
                defaultTemplateId=1,publications=rows.Select(r=>new {
                    id=r.Revision,r.Kind,from=DateOnly.FromDateTime(r.EffectiveFrom),to=DateOnly.FromDateTime(r.EffectiveTo),
                    r.TemplateId,windows=lookup[r.Revision].Select(w=>new { w.Weekday,w.StartTime,w.EndTime })
                }) });
        });
    }

    private static async Task<long?> ChangeCalendar(ManagementStore store,DirectorCommand command,bool apply)
    {
        var change=command.Schedule;
        return await store.One<long>("""
            EXEC clauth.ChangeSchedule @EmployeeId,@From,@To,@Expected,@Kind,@TemplateId,@Publication,@Ranges,@Apply;
            """,new { command.EmployeeId, From=ManagementStore.Day(command.From),To=ManagementStore.Day(command.To!.Value),
                Expected=long.Parse(command.ExpectedVersion!,NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture),
                Kind=change?.Kind ?? "withdraw",TemplateId=change?.TemplateId,Publication=command.Id,
                Ranges=JsonSerializer.Serialize(change?.Windows ?? [],Json),Apply=apply });
    }

    private static ManagementFailure? ScheduleError(int number) => number switch
    {
        56443=>new(400,"invalid_schedule_input"),
        56444=>new(409,"schedule_changed"),
        56445=>new(409,"committed_reservation_conflict"),
        56446=>new(409,"protected_hold_conflict"),
        51914 or 56420 or 1205 or 1222=>new(503,"schedule_temporarily_busy"),
        -2=>new(503,"schedule_response_timeout"),
        _=>null
    };
}
