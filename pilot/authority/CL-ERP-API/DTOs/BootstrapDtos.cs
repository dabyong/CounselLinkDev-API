using System.Text.Json.Serialization;
using CounselLink.Erp.Data;

namespace CounselLink.Erp.DTOs;

public sealed record ActiveSchoolYear(string SchoolYear);

public sealed record SchoolYearOption(string SyWithSem);

public sealed record SchoolYearSettings(string SchoolYear, string? PeriodKind, string StartDate, string EndDate)
{
    // These fixture values keep the unrelated legacy enrollment branches closed.
    public int Enrollment => -1;
    public int RequireAdmission => -1;
    public int OnlineEnrollment => 0;
    public int HsEnrollment => 0;
    public int ShsEnrollment => 0;
    public int JhsGrade7Enrollment => 0;
    public int ShsGrade11Enrollment => 0;
}

public sealed class DepartmentOption
{
    public int DepartmentId { get; init; }
    public required string DepartmentCode { get; init; }
    public required string DepartmentName { get; init; }
}

public sealed class ProgramLevelOption
{
    public required string Level { get; init; }
    public required string LevelName { get; init; }
    public int ProgramLevel => PortalLevel.DisplayCode(Level);
}

public sealed class OfficeOption
{
    public int OfficeId { get; init; }
    public required string OfficeCode { get; init; }
    public required string OfficeName { get; init; }
    public bool IsActive { get; init; }
}

public sealed class PortalStudentInfo : StudentInfo
{
    [JsonIgnore]
    public int StartYear { get; init; }

    public string SchoolYear => AcademicSelector.FormatPortal(StartYear, PeriodKind);
    public required string PeriodKind { get; init; }

    [JsonPropertyName("programID")]
    public int ProgramId { get; init; }

    public required string EnrollmentStatus { get; init; }
    public string? EnrollmentType { get; init; }
    public string? IdPicture => null;
    public bool? Foreign => null;
}

public sealed class PortalEnrollment
{
    [JsonIgnore]
    public int StartYear { get; init; }

    public string SchoolYear => AcademicSelector.FormatPortal(StartYear, PeriodKind);
    public required string PeriodKind { get; init; }
    public required string Level { get; init; }
    public int ProgramLevel => PortalLevel.DisplayCode(Level);
    public required string CourseCode { get; init; }
    public required string DepartmentCode { get; init; }
    public int YearOrGradeLevel { get; init; }
    public string? Section { get; init; }
    public required string Status { get; init; }
}

public sealed class PortalPerson
{
    public required string IdNumber { get; init; }
    public required string FirstName { get; init; }
    public string? MiddleName { get; init; }
    public required string LastName { get; init; }
    public string? SuffixName { get; init; }
    public string? Gender { get; init; }
    public string? CivilStatus => null;
    public string? DateOfBirth { get; init; }
}

public sealed class PriorEducation
{
    public required string ProgramName { get; init; }
    public required string SchoolName { get; init; }
    public int? YearGraduated { get; init; }
}

public sealed class EmployeeSummary
{
    [JsonPropertyName("idnumber")]
    public required string IdNumber { get; init; }

    [JsonPropertyName("fullname")]
    public required string FullName { get; init; }

    public required string Position { get; init; }
    public required string OfficeCode { get; init; }
    public required string OfficeName { get; init; }
    public required string EmploymentStatus { get; init; }
}

public sealed class EmployeeBasicInfo
{
    public required string FirstName { get; init; }
    public string? MiddleName { get; init; }
    public required string LastName { get; init; }
    public string? SuffixName { get; init; }
    public string? Gender { get; init; }
    public string? PlaceOfBirth { get; init; }
}

public sealed class EmployeePersonalInfo
{
    public string? IdPicture => null;
    [JsonPropertyName("dateofbirth")]
    public string? DateOfBirth { get; init; }

    public string? Nationality { get; init; }
    public string? Religion { get; init; }
    public string? EmailAdd { get; init; }

    [JsonPropertyName("mobileno")]
    public string? MobileNo { get; init; }

    [JsonPropertyName("telno")]
    public string? TelNo { get; init; }

    [JsonPropertyName("permanentaddress")]
    public string? PermanentAddress { get; init; }

    [JsonPropertyName("currentaddress")]
    public string? CurrentAddress { get; init; }
}
