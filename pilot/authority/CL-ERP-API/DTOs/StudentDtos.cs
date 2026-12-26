namespace CounselLink.Erp.DTOs;

public sealed record ResponseResult<T>(string? Message, T? Data) where T : class;

public sealed class LookupStudent
{
    public required string IdNumber { get; init; }
    public required string Name { get; init; }
    public required string Program { get; init; }
    public required string DepartmentCode { get; init; }
    public required string DepartmentName { get; init; }
    public int YearOrGradeLevel { get; init; }
    public required string Level { get; init; }
}

public class StudentInfo
{
    public required string IdNumber { get; init; }
    public required string FirstName { get; init; }
    public string? MiddleName { get; init; }
    public required string LastName { get; init; }
    public string? SuffixName { get; init; }
    public required string Course { get; init; }
    public required string CourseCode { get; init; }
    public int DepartmentId { get; init; }
    public required string DepartmentCode { get; init; }
    public required string DepartmentName { get; init; }
    public int YearOrGradeLevel { get; init; }
    public string? Section { get; init; }
    public required string Level { get; init; }
    public string? Gender { get; init; }
    public string? ContactNo { get; init; }
    public string? Email { get; init; }
    public string? Address { get; init; }
}

public sealed class StudentDemography
{
    public string? DateOfBirth { get; init; }
    public string? PlaceOfBirth { get; init; }
    public string? Gender { get; init; }
    public string? Nationality { get; init; }
    public string? Religion { get; init; }
    public string? TelNo { get; init; }
    public string? MobileNo { get; init; }
    public string? EmailAdd { get; init; }
    public string? HomeAddress { get; init; }
    public string? CurrentAddress { get; init; }
}

public sealed class FamilyContact
{
    public required string MemberIdNumber { get; init; }
    public required string FullName { get; init; }
    public required string RelDesc { get; init; }
    public string? LandlineNo { get; init; }
    public string? CellphoneNo { get; init; }
    public bool IsPrimaryGuardian { get; init; }
}

public sealed class ParentDetails
{
    public required string ParentId { get; init; }
    public required string FullName { get; init; }
    public string? Occupation { get; init; }
    public string? LandlineNo { get; init; }
    public string? CellphoneNo { get; init; }
}

public sealed class EnrollmentDetails
{
    public required string SchoolYear { get; init; }
    public required string PeriodKind { get; init; }
    public required string ProgramLevel { get; init; }
    public required string CourseCode { get; init; }
    public required string DepartmentCode { get; init; }
    public int YearOrGradeLevel { get; init; }
    public string? Section { get; init; }
    public required string EnrollmentStatus { get; init; }
    public string? EnrollmentType { get; init; }
    public required string RecordedOn { get; init; }
}

public sealed class CollegeSubject
{
    public required string ClassCode { get; init; }
    public required string SubjectCode { get; init; }
    public required string DescriptiveTitle { get; init; }
    public string? Day { get; init; }
    public string? Time { get; init; }
    public string? Room { get; init; }
    public decimal? Units { get; init; }
}
