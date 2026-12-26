using CounselLink.API.Authorization;
using CounselLink.API.DTOs;
using CounselLink.API.Repositories;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;

namespace CounselLink.API.Controllers;

[ApiController]
[Route("api/counselors")]
public class CounselorsController : ControllerBase
{
    private readonly ICounselorRepository _repository;

    public CounselorsController(ICounselorRepository repository) => _repository = repository;

    /// <summary>GET /api/counselors -> dbo.spCounselor_Select</summary>
    [CounselingAccess(CounselingPolicy.Directory)]
    [HttpGet]
    public async Task<IActionResult> Select()
    {
        var allowed = (string[])HttpContext.Items[CounselingAccessFilter.DirectoryIds]!;
        var scope = HttpContext.RequestServices.GetRequiredService<CounselingScope>();
        try { return Ok(await scope.DirectoryRows(allowed, HttpContext.RequestAborted)); }
        catch (SqlException ex) { return BadRequest(new { error = ex.Message }); }
    }

    /// <summary>POST /api/counselors -> dbo.spCounselor_Insert</summary>
    [CounselingAccess(CounselingPolicy.Director)]
    [HttpPost]
    public async Task<IActionResult> Insert([FromBody] CounselorDto dto)
    {
        try { return Ok(await _repository.InsertAsync(dto)); }
        catch (SqlException ex) { return BadRequest(new { error = ex.Message }); }
    }

    /// <summary>PUT /api/counselors -> dbo.spCounselor_Update</summary>
    [CounselingAccess(CounselingPolicy.Director)]
    [HttpPut]
    public async Task<IActionResult> Update([FromBody] CounselorDto dto)
    {
        try { return Ok(await _repository.UpdateAsync(dto)); }
        catch (SqlException ex) { return BadRequest(new { error = ex.Message }); }
    }

    /// <summary>DELETE /api/counselors/{employeeId} -> dbo.spCounselor_Delete</summary>
    [CounselingAccess(CounselingPolicy.Maintenance)]
    [HttpDelete("{employeeId}")]
    public async Task<IActionResult> Delete(string employeeId)
    {
        try { return Ok(await _repository.DeleteAsync(employeeId)); }
        catch (SqlException ex) { return BadRequest(new { error = ex.Message }); }
    }
}

[ApiController]
[Route("api/counselor-assignments")]
public class CounselorAssignmentsController : ControllerBase
{
    private readonly ICounselorAssignmentRepository _repository;

    public CounselorAssignmentsController(ICounselorAssignmentRepository repository) => _repository = repository;

    /// <summary>GET /api/counselor-assignments -> dbo.spCounselorAssignment_Select</summary>
    [CounselingAccess(CounselingPolicy.AssignmentRead)]
    [HttpGet]
    public async Task<IActionResult> Select()
    {
        var scope = HttpContext.RequestServices.GetRequiredService<CounselingScope>();
        var employee = PolicyGate.Get(HttpContext).Actor.Id;
        try
        {
            var director = HttpContext.Items[CounselingAccessFilter.AssignmentView] as DirectorAssignmentView;
            return Ok(director is null ? await scope.AssignmentRows(employee,(DateOnly)HttpContext.Items[CounselingAccessFilter.ScopeDay]!,HttpContext.RequestAborted)
                : await scope.AssignmentRows(director, HttpContext.RequestAborted));
        }
        catch (SqlException ex) { return BadRequest(new { error = ex.Message }); }
    }

    /// <summary>POST /api/counselor-assignments -> dbo.spCounselorAssignment_Insert</summary>
    [CounselingAccess(CounselingPolicy.Director)]
    [HttpPost]
    public async Task<IActionResult> Insert([FromBody] CounselorAssignmentDto dto)
    {
        try { return Ok(await _repository.InsertAsync(dto)); }
        catch (SqlException ex) { return BadRequest(new { error = ex.Message }); }
    }
}
