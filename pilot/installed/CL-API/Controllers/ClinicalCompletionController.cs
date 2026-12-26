using CounselLink.API.Authorization;
using System.Net;
using CounselLink.API.DTOs;
using CounselLink.API.Repositories;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;

namespace CounselLink.API.Controllers;

[ApiController]
[Route("api/appointments")]
public sealed class ClinicalCompletionController(ClinicalCompletionRepository repository, ClinicalCompletionKey key,
        IConfiguration configuration)
    : ControllerBase
{
    [CounselingAccess(CounselingPolicy.Operations)]
    [HttpGet("clinical-completion/readiness")]
    public IActionResult Readiness()
    {
        if (!TrustedClinicalRequest()) return NotFound();
        return key.Ready ? Ok(new { status = "ready" }) : Unavailable();
    }

    [CounselingAccess(CounselingPolicy.Clinical)]
    [HttpPut("{id:int}/clinical-completion")]
    [ProducesResponseType<ClinicalCompletionResult>(200)]
    [ProducesResponseType<ClinicalError>(400)]
    [ProducesResponseType<ClinicalError>(404)]
    [ProducesResponseType<ClinicalError>(409)]
    [ProducesResponseType<ClinicalError>(503)]
    [ProducesResponseType<ClinicalError>(500)]
    public async Task<IActionResult> Complete(int id, ClinicalCompletionRequest dto)
    {
        if (!TrustedClinicalRequest()) return NotFound();
        if (!key.Ready) return Unavailable();
        var notes = dto.GeneralNotes?.Trim();
        if (id <= 0 || dto.RequestId?.Length != 36 || !Guid.TryParseExact(dto.RequestId, "D", out var requestId) ||
            requestId.Version != 4 || dto.RequestId[19] is not ('8' or '9' or 'a' or 'b' or 'A' or 'B') ||
            !AppointmentInput.CanBindId(dto.EmployeeId) || !ClinicalInput.Report(notes) ||
            dto.Outcome is not ("None" or "Monitoring" or "Follow-up") ||
            dto.SpecialistReferralId is not (null or 1))
            return ClinicalWriteErrors.Invalid("Provide a valid request identifier, counselor, report, outcome and referral.");
        if (!ClinicalInput.TryTimes(dto.SessionDate, dto.SessionStartTime, dto.SessionEndTime,
                dto.StartTime, dto.EndTime, false, out var times))
            return ClinicalWriteErrors.Invalid("Enter valid actual session times on the reported date, with end after start.");

        try
        {
            var permit = (ClinicalWritePermit)HttpContext.Items[CounselingAccessFilter.ClinicalPermit]!;
            var committed = await repository.CompleteAsync(id, requestId, permit, times,
                notes!, dto.Outcome, dto.SpecialistReferralId);
            if (committed is null) return ClinicalWriteErrors.MissingAppointment();
            if (committed.AppointmentId != id || committed.RequestId != requestId ||
                committed.SessionId <= 0 || committed.AssessmentId <= 0)
                return ClinicalWriteErrors.Unexpected();
            return Ok(committed);
        }
        catch (SqlException ex) { return ClinicalWriteErrors.FromSql(ex); }
        catch (InvalidOperationException) { return ClinicalWriteErrors.Unexpected(); }
    }

    private bool TrustedClinicalRequest() => CounselLink.Hosting.HostedStage.Enabled(configuration)
        ? DisposableHost.TrustedRequest(HttpContext, configuration) :
        HttpContext.Connection.RemoteIpAddress is { } remote && IPAddress.IsLoopback(remote) &&
        HttpContext.Connection.LocalIpAddress is { } local && IPAddress.IsLoopback(local);

    private static ObjectResult Unavailable() =>
        ScheduleWriteErrors.Result(503, "clinical_completion_unavailable", "Clinical completion is unavailable.");
}
