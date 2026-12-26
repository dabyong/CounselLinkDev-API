using CounselLink.API.Authorization;
using CounselLink.API.Repositories;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;

namespace CounselLink.API.Controllers;

/// <summary>
/// Counselor record views with verified self and case scope.
/// </summary>
[ApiController]
[Route("api/counselor-records")]
public sealed class CounselorRecordsController : ControllerBase
{
    private readonly ICounselorScopedRepository _repository;
    private readonly ILogger<CounselorRecordsController> _logger;
    private int[] Authorized => (int[])HttpContext.Items[CounselingAccessFilter.ReportCaseIds]!;
    private DateOnly ScopeDay => (DateOnly)HttpContext.Items[CounselingAccessFilter.ScopeDay]!;

    public CounselorRecordsController(
        ICounselorScopedRepository repository,
        ILogger<CounselorRecordsController> logger)
    {
        _repository = repository;
        _logger = logger;
    }

    private async Task<IActionResult> ReadAsync(
        string? employeeId,
        DateTime? schoolYear,
        Func<string, DateTime, Task<IEnumerable<dynamic>>> query)
    {
        if (string.IsNullOrWhiteSpace(employeeId) || employeeId.Trim().Length > 7)
            return BadRequest(new { error = "employeeId is required (e.g., EMP0001)." });
        // If not supplied, use the August 1 start of the current Philippine school year.
        var today = DateTime.UtcNow.AddHours(8);
        var autoYear = new DateTime(today.Month >= 8 ? today.Year : today.Year - 1, 8, 1);
        var id = employeeId.Trim().ToUpperInvariant();
        var year = schoolYear?.Date ?? autoYear;

        try
        {
            // Keep the existing departmental assignment filter.
            var assignments = await _repository.GetAssignmentsAsync(id,year,ScopeDay);
            if (assignments.Count == 0)
                return NotFound(new { error = "No counselor assignment exists for that employeeId and schoolYear." });

            return Ok(await query(id, year));
        }
        catch (SqlException ex)
        {
            _logger.LogError(ex, "Counselor record query failed");
            return StatusCode(500, new { error = "The counselor record query failed." });
        }
    }

    [CounselingAccess(CounselingPolicy.CounselorSelf)]
    [HttpGet("me/assignments")]
    public async Task<IActionResult> MyAssignments([FromQuery] string? employeeId, [FromQuery] DateTime? schoolYear)
        => await ReadAsync(employeeId, schoolYear, async (id, year) =>
            (await _repository.GetAssignmentsAsync(id,year,ScopeDay)).Cast<dynamic>());

    [CounselingAccess(CounselingPolicy.Counselor)]
    [HttpGet("appointments")]
    public async Task<IActionResult> Appointments(
        [FromQuery] string? employeeId, [FromQuery] DateTime? schoolYear,
        [FromQuery] string? searchIDNumber)
        => await ReadAsync(employeeId, schoolYear, (id, year) =>
            _repository.GetAppointmentsAsync(id, year, Authorized, searchIDNumber));

    [CounselingAccess(CounselingPolicy.Clinical)]
    [HttpGet("sessions")]
    public async Task<IActionResult> Sessions([FromQuery] string? employeeId, [FromQuery] DateTime? schoolYear)
        => await ReadAsync(employeeId, schoolYear, (id, year) => _repository.GetSessionsAsync(id, year, Authorized));

    [CounselingAccess(CounselingPolicy.Clinical)]
    [HttpGet("assessments")]
    public async Task<IActionResult> Assessments([FromQuery] string? employeeId, [FromQuery] DateTime? schoolYear)
        => await ReadAsync(employeeId, schoolYear, (id, year) => _repository.GetAssessmentsAsync(id, year, Authorized));

    [CounselingAccess(CounselingPolicy.Clinical)]
    [HttpGet("follow-ups")]
    public async Task<IActionResult> FollowUps([FromQuery] string? employeeId, [FromQuery] DateTime? schoolYear)
        => await ReadAsync(employeeId, schoolYear, (id, year) => _repository.GetFollowUpsAsync(id, year, Authorized));

    [CounselingAccess(CounselingPolicy.Counselor)]
    [HttpGet("masterlist")]
    public async Task<IActionResult> Masterlist([FromQuery] string? employeeId, [FromQuery] DateTime? schoolYear)
        => await ReadAsync(employeeId, schoolYear, (id, year) => _repository.GetMasterlistAsync(id, year, Authorized));
}
