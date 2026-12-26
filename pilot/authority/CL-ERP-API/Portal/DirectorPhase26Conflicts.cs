using System.Text.Json;
using CounselLink.Erp.Hosting;

namespace CounselLink.Erp.Portal;

internal static class DirectorPhase26Conflicts
{
    internal static bool Enabled(HttpContext http) =>
        RestrictedRuntime.DirectorRevision(http.RequestServices.GetRequiredService<IConfiguration>());

    internal static async Task<string?> Read(HttpContent content,CancellationToken ct)
    {
        const int maxBytes=4096;
        if (content.Headers.ContentType?.MediaType!="application/json" ||
            content.Headers.ContentLength>maxBytes) return null;
        try
        {
            await using var stream=await content.ReadAsStreamAsync(ct);
            var buffer=new byte[maxBytes+1];
            var length=await stream.ReadAtLeastAsync(buffer,buffer.Length,false,ct);
            if (length>maxBytes) return null;
            using var json=JsonDocument.Parse(buffer.AsMemory(0,length));
            if (json.RootElement.ValueKind!=JsonValueKind.Object ||
                !json.RootElement.TryGetProperty("code",out var value) || value.ValueKind!=JsonValueKind.String)
                return null;
            var code=value.GetString();
            return code is "guidance_service_required" or "eligibility_transition_required" or "unresolved_work" or
                "coverage_active" or "overlapping_primary" or "effective_period_invalid" or
                "assignment_version_conflict" or "employee_name_unrepresentable" or "version_conflict" or
                "counselor_ineligible" or "transfer_scope_changed" ? code : null;
        }
        catch (JsonException) { return null; }
    }
}
