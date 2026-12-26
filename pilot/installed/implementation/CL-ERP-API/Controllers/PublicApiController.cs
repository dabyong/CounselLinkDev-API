using CounselLink.Erp.Resource;
using CounselLink.Erp.Data;
using CounselLink.Erp.DTOs;
using CounselLink.Erp.Repositories;
using Microsoft.AspNetCore.Mvc;

namespace CounselLink.Erp.Controllers;

[Route("api/PublicAPI")]
public sealed class PublicApiController(CalendarRepository calendar, DirectoryRepository directory, SyntheticFixture fixture)
    : ErpReadController
{
    [ErpPolicy(Policy.Public)]
    [HttpGet("ActiveSchoolYear")]
    [ProducesResponseType<ResponseResult<ActiveSchoolYear>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ResponseResult<object>>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ResponseResult<object>>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ActiveYear(CancellationToken ct)
    {
        var rows = await calendar.ActiveAsync(fixture.AsOf, ct);
        return rows.Count == 1 ? Success(new ActiveSchoolYear(rows[0].PortalCode)) : CalendarFailure(rows.Count);
    }

    [ErpPolicy(Policy.Reference)]
    [HttpGet("SYOptionsList")]
    [ProducesResponseType<ResponseResult<List<SchoolYearOption>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> YearOptions(CancellationToken ct)
        => Success((await calendar.OptionsAsync(ct)).ConvertAll(row => new SchoolYearOption(row.PortalCode)));

    [ErpPolicy(Policy.Reference)]
    [HttpGet("SYSettings/{syWithSem}")]
    [ProducesResponseType<ResponseResult<SchoolYearSettings>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ResponseResult<object>>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ResponseResult<object>>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> YearSettings(string syWithSem, CancellationToken ct)
    {
        if (AcademicSelector.ParsePortal(syWithSem) is not { } selector)
            return Invalid();

        var rows = await calendar.SettingsAsync(selector, ct);
        if (rows.Count != 1)
            return CalendarFailure(rows.Count);

        var row = rows[0];
        return Success(new SchoolYearSettings(row.PortalCode, row.PeriodKind, row.StartDate, row.EndDate));
    }

    [ErpPolicy(Policy.Public)]
    [HttpGet("CurrentServerTime")]
    [ProducesResponseType<ResponseResult<string>>(StatusCodes.Status200OK)]
    public IActionResult CurrentServerTime()
        => Success(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).ToString("O", System.Globalization.CultureInfo.InvariantCulture));

    [ErpPolicy(Policy.Reference)]
    [HttpGet("Departments")]
    [ProducesResponseType<ResponseResult<List<DepartmentOption>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Departments(CancellationToken ct) => Success(await directory.DepartmentsAsync(ct));

    [ErpPolicy(Policy.Reference)]
    [HttpGet("ProgramLevels")]
    [ProducesResponseType<ResponseResult<List<ProgramLevelOption>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ProgramLevels(CancellationToken ct) => Success(await directory.LevelsAsync(ct));

    [ErpPolicy(Policy.Employee)]
    [HttpGet("Offices")]
    [ProducesResponseType<ResponseResult<List<OfficeOption>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Offices([FromQuery] string? active, CancellationToken ct)
    {
        if (!Request.Query.TryGetValue("active", out var values))
            return Success(await directory.OfficesAsync(null, ct));

        bool? filter = active?.ToLowerInvariant() switch
        {
            "true" or "1" => true,
            "false" or "0" => false,
            _ => null
        };
        return values.Count != 1 || filter is null ? Invalid() : Success(await directory.OfficesAsync(filter, ct));
    }

    private IActionResult CalendarFailure(int count) => count == 0
        ? Error(StatusCodes.Status404NotFound, "period_not_found")
        : Error(StatusCodes.Status409Conflict, "ambiguous_period");
}
