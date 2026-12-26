using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;

namespace CounselLink.Erp.Portal;

internal static class PortalBootstrap
{
    internal static async Task<IResult> Read(HttpContext http,PortalTicket ticket,PortalGrant erp,PortalGrant counseling,
        PortalUpstreams upstream,IAntiforgery csrf,string handle)
    {
        var ct=http.RequestAborted;
        using var access=await upstream.Context(counseling.AccessToken,ct);
        if ((int)access.StatusCode is 401 or 403) return Results.StatusCode((int)access.StatusCode);
        access.EnsureSuccessStatusCode();
        using var guidance=JsonDocument.Parse(await access.Content.ReadAsStringAsync(ct));
        var id=ticket.Alias!;
        var path=ticket.Student ? "api/StudentPortal/PersonInfo/"+id : "api/EmployeePortal/BasicInfo/"+id;
        using var profileResponse=await upstream.Forward(true,path,HttpMethod.Get,erp.AccessToken,null,ct);
        profileResponse.EnsureSuccessStatusCode();
        using var profile=JsonDocument.Parse(await profileResponse.Content.ReadAsStringAsync(ct));
        var user=profile.RootElement.GetProperty("data");
        if (user.ValueKind==JsonValueKind.Array && user.GetArrayLength()==1) user=user[0];
        var name=string.Join(' ',user.EnumerateObject().Where(p=>p.Name.Equals("firstName",StringComparison.OrdinalIgnoreCase) ||
            p.Name.Equals("lastName",StringComparison.OrdinalIgnoreCase)).Select(p=>p.Value.GetString()));
        if (string.IsNullOrWhiteSpace(name)) throw new InvalidDataException("Portal display profile refused.");
        using var calendarResponse=await upstream.Forward(true,"api/PublicAPI/ActiveSchoolYear",HttpMethod.Get,erp.AccessToken,null,ct);
        calendarResponse.EnsureSuccessStatusCode();
        using var calendar=JsonDocument.Parse(await calendarResponse.Content.ReadAsStringAsync(ct));
        var schoolYear=calendar.RootElement.GetProperty("data").GetProperty("schoolYear").GetString();
        if (schoolYear is not { Length:>=6 and <=7 } || !int.TryParse(schoolYear.AsSpan(0,4),NumberStyles.None,CultureInfo.InvariantCulture,out var start) || start is <1900 or >2198)
            throw new InvalidDataException("Portal academic context refused.");
        var context=guidance.RootElement;
        var mode=context.GetProperty("mode").GetString();
        if (ticket.Student ? mode!="student" : mode is not ("counselor" or "unassignedCounselor" or "director"))
            throw new InvalidDataException("Portal guidance mode refused.");
        return Results.Ok(new
        {
            version=1,user=new { kind=ticket.Student ? "student" : "employee",idNumber=id,displayName=name },
            guidance=new { mode,capabilities=context.GetProperty("capabilities").Clone(),assignments=context.GetProperty("assignments").Clone(),
                managementDepartments=context.GetProperty("managementDepartments").Clone(),
                rev11=context.GetProperty("rev11").Clone() },
            calendar=new { activeSchoolYear=schoolYear,schoolYearStart=new DateOnly(start,8,1) },
            session=new { absoluteExpiresAtUtc=DateTime.SpecifyKind(ticket.DeadlineUtc,DateTimeKind.Utc),epoch=PortalStore.BrowserEpoch(handle) },
            shell=PortalShells.Enabled(http.RequestServices.GetRequiredService<IConfiguration>()) ?
                (ticket.Student ? "/guidance/student/" : "/guidance/erp/") : null,
            csrfToken=csrf.GetAndStoreTokens(http).RequestToken
        });
    }
}
