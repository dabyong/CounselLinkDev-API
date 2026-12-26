using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;

namespace CounselLink.Erp.Portal;

internal sealed record Forwarding(bool Erp,string Path,bool Bes);

internal static class PortalRoutes
{
    private sealed record Rule(bool Erp,string Method,Regex Path,string[] Query,bool ProtectedOnly);
    private static Rule Route(bool erp,string method,string path,string query="",bool protectedOnly=false) =>
        new(erp,method,new Regex("\\A"+path+"\\z",RegexOptions.CultureInvariant | RegexOptions.NonBacktracking),
            query.Split(' ',StringSplitOptions.RemoveEmptyEntries),protectedOnly);
    private const string Id="[A-Z0-9]{7}";
    private const string Key="[1-9][0-9]{0,9}";
    private const string Academic="[A-Z0-9-]{6,30}";
    private const string GuidKey="[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}";
    private static readonly Rule[] Allow =
    [
        Route(true,"GET","api/PublicAPI/(ActiveSchoolYear|CurrentServerTime|SYOptionsList|Departments|ProgramLevels|Offices)","active"),
        Route(true,"GET",$"api/PublicAPI/SYSettings/{Academic}"),
        Route(true,"GET",$"api/StudentPortal/(PersonInfo|EnrollmentHistory|FamilyBackground|EducBackground)/{Id}"),
        Route(true,"GET",$"api/StudentPortal/(StudentInfo|Demography|ClassSchedule)/{Id}/{Academic}"),
        Route(true,"GET",$"api/EmployeePortal/((BasicInfo|PersonalInfo)/)?{Id}"),
        Route(true,"GET",$"api/GuidanceManagementSystem/Student/Info/{Id}/{Academic}/(COLLEGE|HIGHSCHOOL|SHS|JHS|ELEM)"),
        Route(true,"GET",$"api/GuidanceManagementSystem/Student/(Demography|Enrollement/Details|College/EnrolledSubjects)/{Id}/{Academic}"),
        Route(true,"GET",$"api/GuidanceManagementSystem/Student/FamilyBG/{Id}"),
        Route(true,"GET","api/GuidanceManagementSystem/Student/Parent/Details","parentId studentId"),
        Route(true,"GET",$"api/GuidanceManagementSystem/Student/BES/Schedule/{Academic}/[A-Z0-9-]{{1,16}}/{Id}"),
        Route(true,"GET","api/GuidanceManagementSystem/Student/Lookup/[A-Za-z0-9 -]{1,80}/(COLLEGE|HIGHSCHOOL|SHS|JHS|ELEM)"),
        Route(false,"GET","api/constants/(AppointmentType|AppointmentStatus|AttendanceStatus|ConcernType|SessionType|SpecialistReferral)"),
        Route(false,"GET","api/(counselors|counselor-assignments)"),
        Route(false,"GET","api/director/v1/eligibility-candidates","employeeId year department"),
        Route(false,"GET","api/director/v1/employee-search","year department q",protectedOnly:true),
        Route(false,"GET",$"api/director/v1/counselors/{Id}/eligibility","year department"),
        Route(false,"GET",$"api/director/v1/counselors/{Id}/schedule","year department from to"),
        Route(false,"GET","api/director/v1/responsibilities","year department"),
        Route(false,"GET","api/director/v1/coverage","year department date program grade"),
        Route(false,"GET","api/director/v1/(work-items|confirmed-work-items)","year department after limit studentId"),
        Route(false,"GET","api/director/v1/(confirmed-transfers|confirmed-transfer-destinations)","year department appointmentId"),
        Route(false,"GET","api/confirmed-transfers/v2/notifications","after"),
        Route(false,"GET","api/director/v1/audit-events","year department after limit"),
        Route(false,"GET","api/director/v1/(workload|reports/aggregate)","year department"),
        Route(false,"GET","api/director/v1/appointment-list-years","view",protectedOnly:true),
        Route(false,"GET","api/director/v1/academic-years","view",protectedOnly:true),
        Route(false,"GET","api/director/v1/dashboard","year department asOfDate",protectedOnly:true),
        Route(false,"POST","api/director/v1/dashboard/report",protectedOnly:true),
        Route(false,"GET","api/director/v1/dashboard/filter-options","department",protectedOnly:true),
        Route(false,"GET","api/director/v1/active-cases","employeeId year department after limit",protectedOnly:true),
        Route(false,"GET","api/director/v1/reports/aggregate-scope","year department",protectedOnly:true),
        Route(false,"POST","api/director/v1/previews"),
        Route(false,"POST",$"api/director/v1/commands/{GuidKey}"),
        Route(false,"POST","api/clinical/v1/previews"),
        Route(false,"POST",$"api/clinical/v1/commands/{GuidKey}"),
        Route(false,"GET","api/clinical/v1/cases/[0-9]+","year department"),
        Route(false,"GET","api/director/v1/cases/[0-9]+","year department"),
        Route(false,"GET","api/clinical/v1/cases/[0-9]+/items/(assessment|session)/[0-9]+"),
        Route(false,"GET","api/counselor-records/(me/assignments|appointments|sessions|assessments|follow-ups|masterlist)","employeeId schoolYear searchIDNumber"),
        Route(false,"GET","api/counselor-schedules/availability","employeeId startDate endDate"),
        Route(false,"GET","api/scheduling/v1/availability","employeeId startDate endDate"),
        Route(false,"PUT","api/counselor-schedules/availability"),
        Route(false,"GET","api/appointments","searchAppointmentID searchIDNumber searchEmployeeID searchStatusID searchStartDate searchEndDate searchAppointmentTypeID searchAttendanceID"),
        Route(false,"POST","api/appointments"),
        Route(false,"POST","api/appointments/intake"),
        Route(false,"POST","api/appointment-drafts"),
        Route(false,"PUT",$"api/appointment-drafts/{Key}"),
        Route(false,"POST",$"api/appointment-drafts/{Key}/submit"),
        Route(false,"DELETE",$"api/appointment-drafts/{Key}","idNumber"),
        Route(false,"DELETE",$"api/appointments/{Key}"),
        Route(false,"PUT",$"api/appointments/{Key}(/(confirm|student-confirm|no-show|clinical-completion|accept-reschedule))?"),
        Route(false,"PUT",$"api/appointments/{Key}/concern",protectedOnly:true),
        Route(false,"GET",$"api/appointments/{Key}/reschedule-v2/pending","actorRole actorId"),
        Route(false,"POST",$"api/appointments/{Key}/reschedule-v2/proposals"),
        Route(false,"PUT",$"api/appointments/{Key}/reschedule-v2/(accept|decline|withdraw)"),
        Route(false,"GET","api/appointments/reschedule-history/permanent","appointmentId employeeId idNumber"),
        Route(false,"GET","api/appointments/reschedule-history","employeeId",protectedOnly:true),
        Route(false,"GET","api/notifications","searchNotificationID searchIDNumber searchStatus"),
        Route(false,"GET","api/follow-ups/(student|counselor|reschedule-requests/student|reschedule-requests/counselor)","employeeId idNumber originalAppointmentId view status followUpId"),
        Route(false,"POST",$"api/follow-ups(/{Key}/(reschedule-requests|complete|cancel)|/reschedule-requests/{Key}/(approve|decline))?"),
        Route(false,"PUT",$"api/follow-ups/{Key}/schedule"),
        Route(false,"GET",$"api/clinical/(sessions|assessments|monitoring|follow-up-needs|follow-ups(/details)?|counseling-form/{Key})",
            "searchAppointmentID searchSessionID searchAssessmentID searchIDNumber searchEmployeeID searchStatus"),
        Route(false,"PUT",$"api/clinical/assessments/{Key}",protectedOnly:true),
        Route(false,"GET","api/reports/(summary|masterlist|monthly/(completed|concerns|modes|referrals))","startDate endDate employeeID schoolYearStart reportMonth")
    ];

    internal static Forwarding? Select(HttpRequest request,bool protectedPortal=false)
    {
        var parts=request.Path.Value?.Split('/',StringSplitOptions.None);
        if (parts is not { Length:>=5 } || parts[3] is not ("erp" or "counseling") ||
            parts.Skip(4).Any(part=>part.Length is 0 or >120 || part is "." or "..")) return null;
        var erp=parts[3]=="erp";
        var unencoded=string.Join('/',parts.Skip(4));
        var rule=Allow.FirstOrDefault(item=>(!item.ProtectedOnly || protectedPortal) && item.Erp==erp && item.Method==request.Method && item.Path.IsMatch(unencoded));
        if (rule is null || request.Query.Count>rule.Query.Length) return null;
        var query=new Dictionary<string,string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name,values) in request.Query)
        {
            if (!rule.Query.Contains(name,StringComparer.OrdinalIgnoreCase) || values.Count!=1 ||
                values[0] is not { Length:>0 and <=50 } value || (unencoded=="api/director/v1/employee-search" && name=="q"
                    ? value.Any(char.IsControl)
                    : value.Any(c=>!char.IsAsciiLetterOrDigit(c) && c is not ('-' or ':' or ' '))))
                return null;
            if (!query.TryAdd(name,value)) return null;
        }
        if (!erp && unencoded=="api/director/v1/academic-years" &&
            query.TryGetValue("view",out var view) && view is not ("workload" or "aggregate")) return null;
        if (!erp && unencoded=="api/director/v1/appointment-list-years" &&
            (!query.TryGetValue("view",out var listView) || listView is not ("requested" or "confirmed"))) return null;
        var escaped=string.Join('/',parts.Skip(4).Select(Uri.EscapeDataString));
        return new Forwarding(erp,QueryHelpers.AddQueryString(escaped,query),erp &&
            (unencoded.Contains("/BES/Schedule/",StringComparison.Ordinal) || unencoded.StartsWith("api/StudentPortal/ClassSchedule/",StringComparison.Ordinal)));
    }

    internal static async Task<(bool Accepted,byte[]? Payload)> Body(HttpRequest request)
    {
        if (HttpMethods.IsGet(request.Method) || HttpMethods.IsDelete(request.Method))
            return (request.ContentLength is null or 0 && !request.Headers.ContainsKey("Transfer-Encoding"),null);
        if (!request.HasJsonContentType() || request.ContentLength is > 12*1024) return (false,null);
        try
        {
            using var json=await JsonDocument.ParseAsync(request.Body,new JsonDocumentOptions { MaxDepth=16 },request.HttpContext.RequestAborted);
            return json.RootElement.ValueKind==JsonValueKind.Object ? (true,JsonSerializer.SerializeToUtf8Bytes(json.RootElement)) : (false,null);
        }
        catch (JsonException) { return (false,null); }
    }
}
