using CounselLink.API.Authorization;
using CounselLink.API.DTOs;
using CounselLink.API.Repositories;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;

namespace CounselLink.API.Controllers;

[ApiController]
[Route("api/reports")]
public class ReportsController : ControllerBase
{
    private readonly IReportRepository _repository;

    public ReportsController(IReportRepository repository) => _repository = repository;
    private int[] Authorized => (int[])HttpContext.Items[CounselingAccessFilter.ReportCaseIds]!;

    /// <summary>Returns completed appointments grouped by historical department within the authorized record set.</summary>
    [CounselingAccess(CounselingPolicy.Report)]
    [HttpGet("monthly/completed")]
    public async Task<IActionResult> Completed([FromQuery] MonthlyReportFilterDto filter)
    {
        try { return Ok(await _repository.CompletedAppointmentsAsync(filter, Authorized)); }
        catch (SqlException ex) { return BadRequest(new { error = ex.Message }); }
    }

    /// <summary>GET /api/reports/monthly/concerns -> dbo.sp_GenerateMonthlyReport_ConcernFrequency</summary>
    [CounselingAccess(CounselingPolicy.Report)]
    [HttpGet("monthly/concerns")]
    public async Task<IActionResult> Concerns([FromQuery] MonthlyReportFilterDto filter)
    {
        try { return Ok(await _repository.ConcernFrequencyAsync(filter, Authorized)); }
        catch (SqlException ex) { return BadRequest(new { error = ex.Message }); }
    }

    /// <summary>GET /api/reports/monthly/modes -> dbo.sp_GenerateMonthlyReport_SessionModes</summary>
    [CounselingAccess(CounselingPolicy.Report)]
    [HttpGet("monthly/modes")]
    public async Task<IActionResult> Modes([FromQuery] MonthlyReportFilterDto filter)
    {
        try { return Ok(await _repository.SessionModesAsync(filter, Authorized)); }
        catch (SqlException ex) { return BadRequest(new { error = ex.Message }); }
    }

    /// <summary>GET /api/reports/monthly/referrals -> dbo.sp_GenerateMonthlyReport_ExternalReferrals</summary>
    [CounselingAccess(CounselingPolicy.Report)]
    [HttpGet("monthly/referrals")]
    public async Task<IActionResult> Referrals([FromQuery] MonthlyReportFilterDto filter)
    {
        try { return Ok(await _repository.ExternalReferralsAsync(filter, Authorized)); }
        catch (SqlException ex) { return BadRequest(new { error = ex.Message }); }
    }

    /// <summary>Appointment-date totals, attended modes and concerns, and unexpected status pairs.</summary>
    [CounselingAccess(CounselingPolicy.Report)]
    [HttpGet("summary")]
    [ProducesResponseType<AppointmentReportingSummary>(200)]
    public async Task<IActionResult> Summary([FromQuery] AppointmentReportingFilterDto filter)
    {
        if (filter.StartDate > filter.EndDate)
            return BadRequest(new { error = "The reporting end date must be on or after the start date." });
        try { return Ok(await _repository.SummaryAsync(filter, Authorized)); }
        catch (SqlException ex) when (ex.Number == 50001)
        { return BadRequest(new { error = "The reporting date range is invalid." }); }
    }

    /// <summary>GET /api/reports/masterlist -> dbo.sp_GetAppointmentMasterlist</summary>
    [CounselingAccess(CounselingPolicy.Report)]
    [HttpGet("masterlist")]
    public async Task<IActionResult> Masterlist()
    {
        try { return Ok(await _repository.MasterlistAsync(Authorized, HttpContext.Items[CounselingAccessFilter.ReportOwner] as string)); }
        catch (SqlException ex) { return BadRequest(new { error = ex.Message }); }
    }
}
