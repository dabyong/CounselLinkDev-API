using CounselLink.Erp.Resource;
using Microsoft.AspNetCore.RateLimiting;
using CounselLink.Erp.Data;
using CounselLink.Erp.DTOs;
using CounselLink.Erp.Repositories;
using Microsoft.AspNetCore.Mvc;

namespace CounselLink.Erp.Controllers;

[Route("api/GuidanceManagementSystem/Student")]
public sealed class StudentController(StudentRepository students, SyntheticFixture fixture) : ErpReadController
{
    [EnableRateLimiting("scope_lookup")]
    [ErpPolicy(Policy.CounselorScope)]
    [HttpGet("Lookup/{keyword}/{level}")]
    [ProducesResponseType<ResponseResult<List<LookupStudent>>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ResponseResult<object>>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Lookup(string keyword, string level, CancellationToken ct)
    {
        keyword = keyword.Trim(' ');
        if (keyword.Length is 0 or > 120 || keyword.Any(char.IsControl) || Levels(level) is not { } levels)
            return Invalid();

        var permit = await Access.Check(ResourceGate.Actor(HttpContext), "student_lookup", null, null, levels, false, ct);
        if (permit.Reason is { } reason)
            return Error(permit.Status, reason);

        var rows = await students.LookupAsync(keyword, levels, fixture.AsOf, permit.EnrollmentIds!, ct);
        return rows.Any(row => row.Matches != 1)
            ? Error(StatusCodes.Status409Conflict, "ambiguous_enrollment")
            : Success(rows.ConvertAll(row => row.ToDto()));
    }

    [ErpPolicy(Policy.StudentOrScope, true)]
    [HttpGet("Info/{idNumber}/{schoolYear}/{level}")]
    [ProducesResponseType<ResponseResult<StudentInfo>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ResponseResult<object>>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ResponseResult<object>>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Info(string idNumber, string schoolYear, string level, CancellationToken ct)
    {
        if (!IsIdentifier(idNumber, 7) || AcademicSelector.ParsePortal(schoolYear, includeAnnual: true) is not { } period
            || Levels(level) is not { } levels)
            return Invalid();

        var permit = await Access.Check(ResourceGate.Actor(HttpContext), "student_info", idNumber, period, levels, true, ct);
        if (permit.Reason is { } reason)
            return Error(permit.Status, reason);

        var rows = await students.InfoAsync(idNumber, period, levels, ct, permit.EnrollmentIds);
        return Single(rows);
    }

    [ErpPolicy(Policy.StudentOrScope, true)]
    [HttpGet("Demography/{idNumber}/{schoolYear}")]
    [ProducesResponseType<ResponseResult<StudentDemography>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ResponseResult<object>>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ResponseResult<object>>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Demography(string idNumber, string schoolYear, CancellationToken ct)
    {
        if (!IsIdentifier(idNumber, 7) || AcademicSelector.Parse(schoolYear) is not { } period)
            return Invalid();

        var permit = await Access.Check(ResourceGate.Actor(HttpContext), "student_demography", idNumber, period, StudentRepository.AllLevels, true, ct);
        if (permit.Reason is { } reason)
            return Error(permit.Status, reason);

        var rows = await students.DemographyAsync(idNumber, period, ct, permit.EnrollmentIds);
        return Single(rows);
    }

    [ErpPolicy(Policy.StudentOrScope, true)]
    [HttpGet("FamilyBG/{idNumber}")]
    [ProducesResponseType<ResponseResult<List<FamilyContact>>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ResponseResult<object>>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> FamilyBackground(string idNumber, CancellationToken ct)
    {
        if (!IsIdentifier(idNumber, 7))
            return Invalid();

        var permit = await Access.Check(ResourceGate.Actor(HttpContext), "student_family", idNumber, null, StudentRepository.AllLevels, true, ct);
        if (permit.Reason is { } reason)
            return Error(permit.Status, reason);

        var rows = await students.FamilyAsync(idNumber, ct);
        return rows is null ? Error(StatusCodes.Status404NotFound, "student_not_found") : Success(rows);
    }

    [ErpPolicy(Policy.Parent, true)]
    [HttpGet("Parent/Details")]
    [ProducesResponseType<ResponseResult<ParentDetails>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ResponseResult<object>>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Parent([FromQuery] string? parentId, [FromQuery] string? studentId, CancellationToken ct)
    {
        if (parentId is null || Request.Query["parentId"].Count != 1 || !IsIdentifier(parentId, 12))
            return Invalid();

        var actor = ResourceGate.Actor(HttpContext);
        if (!actor.Student)
        {
            var identity = HttpContext.RequestServices.GetRequiredService<ResourceIdentity>();
            if (studentId is null)
                return await identity.RecordLive(actor, "erp_denied") ?
                    Error(403, "student_context_required") : Error(401, "invalid_token");
            if (Request.Query["studentId"].Count != 1 || studentId.Length != 7 || !ResourceGate.ValidId(studentId))
                return Invalid();
            var permit = await Access.Check(actor, "student_parent", studentId, null, StudentRepository.AllLevels, true, ct);
            if (permit.Status != 200)
                return Error(permit.Status, permit.Reason!);
            var scopedParent = await students.ParentAsync(studentId, parentId, ct);
            return scopedParent is null ? Error(StatusCodes.Status404NotFound, "parent_not_found") : Success(scopedParent);
        }
        if (studentId is not null && (studentId != actor.Id || Request.Query["studentId"].Count != 1))
            return Error(404, "parent_not_found");
        var parent = await students.ParentAsync(actor.Id, parentId, ct);
        return parent is null ? Error(StatusCodes.Status404NotFound, "parent_not_found") : Success(parent);
    }

    [ErpPolicy(Policy.StudentOrScope)]
    [HttpGet("Enrollement/Details/{idNumber}/{schoolYear}")]
    [ProducesResponseType<ResponseResult<List<EnrollmentDetails>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Enrollment(string idNumber, string schoolYear, CancellationToken ct)
    {
        if (!IsIdentifier(idNumber, 7) || AcademicSelector.Parse(schoolYear) is not { } period)
            return Invalid();

        var permit = await Access.Check(ResourceGate.Actor(HttpContext), "student_enrollment", idNumber, period, StudentRepository.AllLevels, false, ct);
        if (permit.Reason is { } reason)
            return Error(permit.Status, reason);

        return Success(await students.EnrollmentAsync(idNumber, period, ct, permit.EnrollmentIds));
    }

    [ErpPolicy(Policy.StudentOrScope, true)]
    [HttpGet("College/EnrolledSubjects/{idNumber}/{schoolYear}")]
    [ProducesResponseType<ResponseResult<List<CollegeSubject>>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ResponseResult<object>>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ResponseResult<object>>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CollegeSubjects(string idNumber, string schoolYear, CancellationToken ct)
    {
        if (!IsIdentifier(idNumber, 7) || AcademicSelector.ParsePortal(schoolYear) is not { } period)
            return Invalid();

        var permit = await Access.Check(ResourceGate.Actor(HttpContext), "college_timetable", idNumber, period, StudentRepository.CollegeLevels, true, ct);
        if (permit.Reason is { } reason)
            return Error(permit.Status, reason);

        var rows = await students.ResolveEnrollmentAsync(idNumber, period, StudentRepository.CollegeLevels, ct, permit.EnrollmentIds);
        if (MissingOrAmbiguous(rows.Count) is { } failure)
            return failure;

        return Success(await students.CollegeSubjectsAsync(rows[0].EnrollmentId, ct));
    }

    [ErpPolicy(Policy.StudentOrScope, true)]
    [HttpGet("BES/Schedule/{schoolYear}/{section}/{idNumber}")]
    [ProducesResponseType<ResponseResult<object>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ResponseResult<object>>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ResponseResult<object>>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ResponseResult<object>>(StatusCodes.Status501NotImplemented)]
    public async Task<IActionResult> BesSchedule(string schoolYear, string section, string idNumber, CancellationToken ct)
    {
        if (!IsIdentifier(idNumber, 7) || AcademicSelector.Parse(schoolYear) is not { } period
            || section.Length is 0 or > 24 || !section.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c == '-'))
            return Invalid();

        var permit = await Access.Check(ResourceGate.Actor(HttpContext), "bes_timetable", idNumber, period, StudentRepository.BesLevels, true, ct);
        if (permit.Reason is { } reason)
            return Error(permit.Status, reason);

        var rows = await students.ResolveEnrollmentAsync(idNumber, period, StudentRepository.BesLevels, ct, permit.EnrollmentIds);
        if (MissingOrAmbiguous(rows.Count) is { } failure)
            return failure;
        if (!string.Equals(rows[0].Section, section, StringComparison.Ordinal))
            return Error(StatusCodes.Status404NotFound, "section_not_found");

        // Preserve the documented route contract while institutional timetable evidence is pending.
        return Error(StatusCodes.Status501NotImplemented, "bes_schedule_evidence_required");
    }

    private StudentAccess Access => HttpContext.RequestServices.GetRequiredService<StudentAccess>();

    private static string[]? Levels(string level) => level.ToUpperInvariant() switch
    {
        "COLLEGE" => StudentRepository.CollegeLevels,
        "HIGHSCHOOL" => StudentRepository.BesLevels,
        "ELEM" => ["ELEM"],
        "JHS" => ["JHS"],
        "SHS" => ["SHS"],
        _ => null
    };

}
