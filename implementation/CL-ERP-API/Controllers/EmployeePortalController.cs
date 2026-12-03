using CounselLink.Erp.Resource;
using CounselLink.Erp.Data;
using CounselLink.Erp.DTOs;
using CounselLink.Erp.Repositories;
using Microsoft.AspNetCore.Mvc;

namespace CounselLink.Erp.Controllers;

[Route("api/EmployeePortal")]
[ProducesResponseType<ResponseResult<object>>(StatusCodes.Status404NotFound)]
public sealed class EmployeePortalController(DirectoryRepository directory, SyntheticFixture fixture) : ErpReadController
{
    [ErpPolicy(Policy.EmployeeSelf)]
    [HttpGet("{idNumber}")]
    [ProducesResponseType<ResponseResult<List<EmployeeSummary>>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ResponseResult<object>>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Summary(string idNumber, CancellationToken ct)
    {
        if (!IsIdentifier(idNumber, 7))
            return Invalid();

        var rows = await directory.EmploymentAsync(idNumber, fixture.AsOf, ct);
        return rows.Count switch
        {
            0 => Error(StatusCodes.Status404NotFound, "employee_service_not_found"),
            1 => Success(rows),
            _ => Error(StatusCodes.Status409Conflict, "ambiguous_employee_service")
        };
    }

    [ErpPolicy(Policy.EmployeeSelf)]
    [HttpGet("BasicInfo/{idNumber}")]
    [ProducesResponseType<ResponseResult<EmployeeBasicInfo>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> BasicInfo(string idNumber, CancellationToken ct)
        => IsIdentifier(idNumber, 7) ? Found(await directory.EmployeeBasicAsync(idNumber, ct), "employee_not_found") : Invalid();

    [ErpPolicy(Policy.EmployeeSelf, true)]
    [HttpGet("PersonalInfo/{idNumber}")]
    [ProducesResponseType<ResponseResult<EmployeePersonalInfo>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> PersonalInfo(string idNumber, CancellationToken ct)
        => IsIdentifier(idNumber, 7) ? Found(await directory.EmployeePersonalAsync(idNumber, ct), "employee_not_found") : Invalid();
}
