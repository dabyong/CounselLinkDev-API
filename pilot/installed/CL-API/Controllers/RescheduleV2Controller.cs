using CounselLink.API.Authorization;
using CounselLink.API.DTOs;
using CounselLink.API.Repositories;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;

namespace CounselLink.API.Controllers;

/// <summary>
/// V2 bidirectional rescheduling using the application's existing ID-based requests.
/// WARNING: This has no server-verified authentication. Use only with synthetic data.
/// Before storing real records, replace supplied actor identifiers with authenticated claims.
/// </summary>
[ApiController]
[Route("api/appointments/{id:int}/reschedule-v2")]
public sealed class RescheduleV2Controller : ControllerBase
{
    private readonly IRescheduleV2Repository _repository;
    private readonly ILogger<RescheduleV2Controller> _logger;

    public RescheduleV2Controller(IRescheduleV2Repository repository, ILogger<RescheduleV2Controller> logger)
    {
        _repository = repository;
        _logger = logger;
    }

    private static bool ValidActor(string? role, string? actorId) =>
        (role is "Student" or "Counselor") &&
        AppointmentInput.CanBindId(actorId);

    [CounselingAccess(CounselingPolicy.StudentOrCounselor)]
    [HttpGet("pending")]
    public async Task<IActionResult> Pending(
        int id, [FromQuery] string? actorRole, [FromQuery] string? actorId, CancellationToken ct)
    {
        if (id <= 0 || !ValidActor(actorRole, actorId))
            return ScheduleWriteErrors.Result(400, "invalid_reschedule_request", "A valid appointment and actor are required.");
        try
        {
            var pending = await _repository.GetPendingAsync(id, actorRole!, actorId!, ct);
            return pending is null
                ? NotFound(new { message = "No active V2 proposal for this appointment and actor." })
                : Ok(pending);
        }
        catch (SqlException ex)
        {
            _logger.LogError(ex, "V2 pending read database error for appointment {AppointmentID}", id);
            return StatusCode(500, new { message = "Could not load pending reschedule." });
        }
    }

    [CounselingAccess(CounselingPolicy.StudentOrCounselor)]
    [HttpPost("proposals")]
    public async Task<IActionResult> Propose(
        int id, [FromBody] RescheduleV2ProposalDto request, CancellationToken ct)
    {
        if (id <= 0 || !ValidActor(request.ActorRole, request.ActorID) || request.ExpectedPendingProposalId <= 0 ||
            !AppointmentInput.TryWallTime(request.NewStart, out var start) ||
            !AppointmentInput.TryWallTime(request.NewEnd, out var end) || start.Date != end.Date ||
            end <= start || string.IsNullOrWhiteSpace(request.RescheduleNote))
            return ScheduleWriteErrors.Result(400, "invalid_reschedule_request", "Provide a valid actor, proposal expectation, replacement time and reason.");
        try
        {
            var result = await _repository.ProposeAsync(id, request, start, end, ct);
            return Ok(new { appointmentId = id, proposalId = result.ProposalId, message = result.Message });
        }
        catch (SqlException ex) { return Failure(ex, id); }
    }

    [CounselingAccess(CounselingPolicy.StudentOrCounselor)]
    [HttpPut("accept")]
    public Task<IActionResult> Accept(int id, [FromBody] RescheduleV2DecisionDto request, CancellationToken ct) =>
        Decide(id, request, "Accept", "Accepted", ct);

    [CounselingAccess(CounselingPolicy.StudentOrCounselor)]
    [HttpPut("decline")]
    public Task<IActionResult> Decline(int id, [FromBody] RescheduleV2DecisionDto request, CancellationToken ct) =>
        Decide(id, request, "Decline", "Declined", ct);

    [CounselingAccess(CounselingPolicy.StudentOrCounselor)]
    [HttpPut("withdraw")]
    public Task<IActionResult> Withdraw(int id, [FromBody] RescheduleV2DecisionDto request, CancellationToken ct) =>
        Decide(id, request, "Withdraw", "Withdrawn", ct);

    private async Task<IActionResult> Decide(
        int id, RescheduleV2DecisionDto request, string decision, string outcome, CancellationToken ct)
    {
        if (id <= 0 || request.ProposalId <= 0 || !ValidActor(request.ActorRole, request.ActorID))
            return ScheduleWriteErrors.Result(400, "invalid_reschedule_request", "A valid appointment, actor and proposal ID are required.");
        try
        {
            var message = await _repository.DecideAsync(id, request, decision, ct);
            return Ok(new { appointmentId = id, proposalId = request.ProposalId, outcome, message });
        }
        catch (SqlException ex) { return Failure(ex, id); }
    }

    private ObjectResult Failure(SqlException ex, int id)
    {
        var mapped = ScheduleWriteErrors.FromSql(ex.Number);
        if (mapped is not null)
            return mapped;
        _logger.LogError(ex, "V2 reschedule failed for appointment {AppointmentID}", id);
        return ScheduleWriteErrors.Result(500, "reschedule_failed", "The reschedule could not be processed.");
    }
}
