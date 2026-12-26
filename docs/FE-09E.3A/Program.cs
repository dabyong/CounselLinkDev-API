using CounselLink.Erp.Portal;

int passed=0;
void Check(bool condition,string name)
{
    if (!condition) throw new InvalidOperationException(name);
    Console.WriteLine("PASS "+name); passed++;
}
Forwarding? Route(string method,string path,string query="",bool portal=true)
{
    var http=new DefaultHttpContext();
    http.Request.Method=method;
    http.Request.Path="/guidance/api/counseling/"+path;
    http.Request.QueryString=new QueryString(query);
    return PortalRoutes.Select(http.Request,protectedPortal:portal);
}
const string root="api/director/v1/";
Check(Route("GET",root+"academic-years","?view=aggregate") is { Erp:false },"exact academic-years read");
Check(Route("GET",root+"dashboard","?year=2026&department=All&asOfDate=2026-12-06") is { Erp:false },"exact dashboard read");
Check(Route("GET",root+"reports/aggregate-scope","?year=2026&department=SHAS") is { Erp:false },"exact aggregate-scope read");
Check(Route("GET",root+"academic-years") is { Erp:false },"optional view accepted");
Check(Route("GET",root+"academic-years","?view=arbitrary") is null,"unsupported view rejected");
Check(Route("POST",root+"dashboard","?year=2026&department=All") is null,"method refused");
Check(Route("GET",root+"dashboard","?year=2026&year=2027&department=All") is null,"repeated query refused");
Check(Route("GET",root+"dashboard","?year=2026&department=All&studentId=SYN0011") is null,"extra query refused");
Check(Route("GET",root+"reports/anything","?year=2026&department=All") is null,"arbitrary report refused");
Check(Route("GET",root+"academic-years","?view=workload",portal:false) is null &&
      Route("GET",root+"dashboard","?year=2026&department=All",portal:false) is null &&
      Route("GET",root+"reports/aggregate-scope","?year=2026&department=All",portal:false) is null,"legacy hosted forwarding unchanged");
Check(Route("GET","api/appointments","?searchStatusID=2",portal:false) is not null,"existing legacy route preserved");
Check(Route("GET","api/appointments/reschedule-history","?employeeId=EMP0301") is not null &&
      Route("GET","api/appointments/reschedule-history","?employeeId=EMP0301",portal:false) is null &&
      Route("GET","api/appointments/reschedule-history","?idNumber=SYN0006") is null &&
      Route("GET","api/appointments/reschedule-history","?employeeId=EMP0301&employeeId=EMP0302") is null,
      "legacy history uses the exact protected counselor route");
Check(Route("PUT","api/appointments/42/concern") is not null &&
      Route("PUT","api/appointments/42/concern",portal:false) is null &&
      Route("POST","api/appointments/42/concern") is null &&
      Route("PUT","api/appointments/42/concern","?actorId=SYN0006") is null,
      "concern edits use the exact protected method and path");
Check(Route("PUT","api/clinical/assessments/42") is not null &&
      Route("PUT","api/clinical/assessments/42",portal:false) is null &&
      Route("POST","api/clinical/assessments") is null &&
      Route("POST","api/clinical/sessions") is null,
      "protected assessment update keeps standalone clinical writes outside the adapter");
Check(Route("GET","api/confirmed-transfers/v2/notifications","?after=0") is not null &&
      Route("GET","api/confirmed-transfers/v1/proposals") is null &&
      Route("POST","api/confirmed-transfers/v1/proposals/00000000-0000-0000-0000-000000000001/decisions") is null,"committed notices only; consent stays retired");
var first=new string('A',64); var second=new string('B',64);
var epoch=PortalStore.BrowserEpoch(first);
Check(epoch.Length==64 && epoch.All(char.IsAsciiHexDigit) && epoch!=first && epoch==PortalStore.BrowserEpoch(first),"stable non-handle epoch");
Check(epoch!=PortalStore.BrowserEpoch(second),"replacement cookie changes epoch");
Console.WriteLine($"TOTAL {passed} passed. Route and epoch unit checks only; not a server/SQL acceptance run.");
