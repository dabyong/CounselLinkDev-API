using CounselLink.Erp.Resource;
using CounselLink.Erp.Data;
using CounselLink.Erp.DTOs;
using CounselLink.Erp.Repositories;
using Microsoft.AspNetCore.Mvc;

namespace CounselLink.Erp.Controllers;

[Route("api/StudentPortal")]
[ProducesResponseType<ResponseResult<object>>(StatusCodes.Status404NotFound)]
public sealed class StudentPortalController(StudentRepository students) : ErpReadController
{
    [ErpPolicy(Policy.StudentSelf, true)]
    [HttpGet("StudentInfo/{idNumber}/{sy}")]
    [ProducesResponseType<ResponseResult<PortalStudentInfo>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ResponseResult<object>>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Info(string idNumber, string sy, CancellationToken ct)
    {
        if (!IsIdentifier(idNumber, 7) || AcademicSelector.ParsePortal(sy, includeAnnual: true) is not { } period)
            return Invalid();
        return Single(await students.PortalInfoAsync(idNumber, period, ct));
    }

    [ErpPolicy(Policy.StudentSelf, true)]
    [HttpGet("EnrollmentHistory/{idNumber}")]
    [ProducesResponseType<ResponseResult<List<PortalEnrollment>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> EnrollmentHistory(string idNumber, CancellationToken ct)
        => IsIdentifier(idNumber, 7) ? Found(await students.PortalHistoryAsync(idNumber, ct), "student_not_found") : Invalid();

    [ErpPolicy(Policy.StudentSelf, true)]
    [HttpGet("Demography/{idNumber}/{sy}")]
    [ProducesResponseType<ResponseResult<StudentDemography>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ResponseResult<object>>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Demography(string idNumber, string sy, CancellationToken ct)
    {
        if (!IsIdentifier(idNumber, 7) || AcademicSelector.ParsePortal(sy, includeAnnual: true) is not { } period)
            return Invalid();
        return Single(await students.DemographyAsync(idNumber, period, ct));
    }

    [ErpPolicy(Policy.StudentSelf, true)]
    [HttpGet("PersonInfo/{idNumber}")]
    [ProducesResponseType<ResponseResult<PortalPerson>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> PersonInfo(string idNumber, CancellationToken ct)
        => IsIdentifier(idNumber, 7) ? Found(await students.PortalPersonAsync(idNumber, ct), "student_not_found") : Invalid();

    [ErpPolicy(Policy.StudentSelf, true)]
    [HttpGet("FamilyBackground/{idNumber}")]
    [ProducesResponseType<ResponseResult<List<FamilyContact>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> FamilyBackground(string idNumber, CancellationToken ct)
        => IsIdentifier(idNumber, 7) ? Found(await students.FamilyAsync(idNumber, ct), "student_not_found") : Invalid();

    [ErpPolicy(Policy.StudentSelf, true)]
    [HttpGet("EducBackground/{idNumber}")]
    [ProducesResponseType<ResponseResult<List<PriorEducation>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Education(string idNumber, CancellationToken ct)
        => IsIdentifier(idNumber, 7) ? Found(await students.EducationAsync(idNumber, ct), "student_not_found") : Invalid();

    [ErpPolicy(Policy.StudentSelf, true)]
    [HttpGet("ClassSchedule/{idNumber}/{sy}")]
    [ProducesResponseType<ResponseResult<List<CollegeSubject>>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ResponseResult<object>>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ResponseResult<object>>(StatusCodes.Status501NotImplemented)]
    public async Task<IActionResult> ClassSchedule(string idNumber, string sy, CancellationToken ct)
    {
        if (!IsIdentifier(idNumber, 7) || AcademicSelector.ParsePortal(sy, includeAnnual: true) is not { } period)
            return Invalid();

        var rows = await students.ResolvePortalEnrollmentAsync(idNumber, period, ct);
        if (MissingOrAmbiguous(rows.Count) is { } failure)
            return failure;
        if (rows[0].Level != "COLLEGE")
            return Error(StatusCodes.Status501NotImplemented, "bes_schedule_evidence_required");

        return Success(await students.CollegeSubjectsAsync(rows[0].EnrollmentId, ct));
    }
}
