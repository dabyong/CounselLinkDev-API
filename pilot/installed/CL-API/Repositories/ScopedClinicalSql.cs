namespace CounselLink.API.Repositories;

internal static class ScopedClinicalSql
{

    internal const string Sessions = """
        DECLARE @SearchSessionID int=NULL;
        SELECT
                cs.SessionID,
                cs.AppointmentID,
                cs.IDNumber,
                cs.GradeOrYearLevel,
                cs.EmployeeID,
                cs.ProgramOrCourse,
                cs.AppointmentStatusID,
                cs.SessionDate,
                cs.SessionTypeID,
                cs.GeneralNotes,
                cs.SessionStartTime,
                cs.SessionEndTime
            FROM CounselingSession cs
            JOIN dbo.Appointment scopeAppointment ON scopeAppointment.AppointmentID=cs.AppointmentID
              AND scopeAppointment.EmployeeID=cs.EmployeeID AND scopeAppointment.IDNumber=cs.IDNumber
            WHERE scopeAppointment.AppointmentID IN @Authorized AND scopeAppointment.EmployeeID=@Owner
              AND (@SearchSessionID IS NULL OR cs.SessionID = @SearchSessionID)
              AND (@SearchAppointmentID IS NULL OR cs.AppointmentID = @SearchAppointmentID)
              AND (@SearchIDNumber IS NULL OR cs.IDNumber = @SearchIDNumber)
              AND (@SearchEmployeeID IS NULL OR cs.EmployeeID = @SearchEmployeeID);
        """;

    internal const string Assessments = """
        SELECT
                sa.AssessmentID,
                sa.SessionID,
                sa.ProgressNotes,
                sa.IsFollowUpNeeded,
                sa.IsForMonitoring,
                sa.SpecialistReferralID
            FROM StudentAssessment sa
            JOIN dbo.CounselingSession cs ON cs.SessionID=sa.SessionID
            JOIN dbo.Appointment scopeAppointment ON scopeAppointment.AppointmentID=cs.AppointmentID
              AND scopeAppointment.EmployeeID=cs.EmployeeID AND scopeAppointment.IDNumber=cs.IDNumber
            WHERE scopeAppointment.AppointmentID IN @Authorized AND scopeAppointment.EmployeeID=@Owner
              AND (@SearchAssessmentID IS NULL OR sa.AssessmentID = @SearchAssessmentID)
              AND (@SearchSessionID IS NULL OR sa.SessionID = @SearchSessionID);
        """;

    internal const string Monitoring = """
        SELECT
                sa.AssessmentID,
                sa.SessionID,
                cs.AppointmentID,
                cs.IDNumber,
                cs.EmployeeID,
                cs.SessionDate,
                cs.SessionTypeID,
                st.SessionType,
                sa.ProgressNotes,
                sa.IsForMonitoring,
                sa.IsFollowUpNeeded,
                sa.SpecialistReferralID
            FROM dbo.StudentAssessment AS sa
            INNER JOIN dbo.CounselingSession AS cs
                ON cs.SessionID = sa.SessionID
            LEFT JOIN dbo.CONST_SessionType AS st
                ON st.SessionTypeID = cs.SessionTypeID
            JOIN dbo.Appointment scopeAppointment ON scopeAppointment.AppointmentID=cs.AppointmentID
              AND scopeAppointment.EmployeeID=cs.EmployeeID AND scopeAppointment.IDNumber=cs.IDNumber
            WHERE scopeAppointment.AppointmentID IN @Authorized AND scopeAppointment.EmployeeID=@Owner
              AND sa.IsForMonitoring = 1
              AND (@SearchIDNumber IS NULL OR cs.IDNumber = @SearchIDNumber)
              AND (@SearchEmployeeID IS NULL OR cs.EmployeeID = @SearchEmployeeID)
              AND (@SearchAppointmentID IS NULL OR cs.AppointmentID = @SearchAppointmentID)
              AND (@SearchSessionID IS NULL OR cs.SessionID = @SearchSessionID)
            ORDER BY cs.SessionDate DESC, sa.AssessmentID DESC;
        """;

    internal const string FollowUpNeeds = """
        SELECT
                sa.AssessmentID,
                sa.SessionID,
                cs.AppointmentID,
                cs.IDNumber,
                cs.EmployeeID,
                cs.SessionDate,
                cs.SessionTypeID,
                st.SessionType,
                sa.ProgressNotes,
                sa.IsForMonitoring,
                sa.IsFollowUpNeeded,
                sa.SpecialistReferralID
            FROM dbo.StudentAssessment AS sa
            INNER JOIN dbo.CounselingSession AS cs
                ON cs.SessionID = sa.SessionID
            LEFT JOIN dbo.CONST_SessionType AS st
                ON st.SessionTypeID = cs.SessionTypeID
            JOIN dbo.Appointment scopeAppointment ON scopeAppointment.AppointmentID=cs.AppointmentID
              AND scopeAppointment.EmployeeID=cs.EmployeeID AND scopeAppointment.IDNumber=cs.IDNumber
            WHERE scopeAppointment.AppointmentID IN @Authorized AND scopeAppointment.EmployeeID=@Owner
              AND sa.IsFollowUpNeeded = 1
              AND (@SearchIDNumber IS NULL OR cs.IDNumber = @SearchIDNumber)
              AND (@SearchEmployeeID IS NULL OR cs.EmployeeID = @SearchEmployeeID)
              AND (@SearchAppointmentID IS NULL OR cs.AppointmentID = @SearchAppointmentID)
              AND (@SearchSessionID IS NULL OR cs.SessionID = @SearchSessionID)
            ORDER BY cs.SessionDate DESC, sa.AssessmentID DESC;
        """;

    internal const string FollowUps = """
        DECLARE @SearchFollowUpID int=NULL;
        SELECT
                sfu.FollowUpID,
                sfu.AssessmentID,
                sfu.TargetDate,
                sfu.FollowUpStatus,
                sfu.ActionRequired,
                sfu.ResolutionNotes
            FROM SessionFollowUp sfu
            JOIN dbo.StudentAssessment sa ON sa.AssessmentID=sfu.AssessmentID
            JOIN dbo.CounselingSession cs ON cs.SessionID=sa.SessionID
            JOIN dbo.Appointment scopeAppointment ON scopeAppointment.AppointmentID=cs.AppointmentID
              AND scopeAppointment.EmployeeID=cs.EmployeeID AND scopeAppointment.IDNumber=cs.IDNumber
            WHERE scopeAppointment.AppointmentID IN @Authorized AND scopeAppointment.EmployeeID=@Owner
              AND (sfu.OriginalAppointmentID IS NULL OR sfu.OriginalAppointmentID=scopeAppointment.AppointmentID)
              AND NOT EXISTS(SELECT 1 FROM clauth.ManagedFollowUpResponsibility owner
                   WHERE owner.FollowUpId=sfu.FollowUpId AND owner.CurrentOwner<>@Owner)
              AND (sfu.FollowUpAppointmentID IS NULL OR EXISTS (SELECT 1 FROM dbo.Appointment linked
                  WHERE linked.AppointmentID=sfu.FollowUpAppointmentID AND linked.EmployeeID=cs.EmployeeID AND linked.IDNumber=cs.IDNumber))
              AND (@SearchFollowUpID IS NULL OR sfu.FollowUpID = @SearchFollowUpID)
              AND (@SearchAssessmentID IS NULL OR sfu.AssessmentID = @SearchAssessmentID)
              AND (@SearchStatus IS NULL OR sfu.FollowUpStatus = @SearchStatus);
        """;

    internal const string FollowUpDetails = """
        SELECT
                f.FollowUpID,
                f.AssessmentID,
                sa.SessionID,
                cs.AppointmentID,
                cs.IDNumber,
                cs.EmployeeID,
                cs.SessionDate,
                cs.SessionTypeID,
                st.SessionType,
                sa.IsForMonitoring,
                sa.IsFollowUpNeeded,
                f.TargetDate,
                f.FollowUpStatus,
                f.ActionRequired,
                f.ResolutionNotes
            FROM dbo.SessionFollowUp AS f
            INNER JOIN dbo.StudentAssessment AS sa
                ON sa.AssessmentID = f.AssessmentID
            INNER JOIN dbo.CounselingSession AS cs
                ON cs.SessionID = sa.SessionID
            LEFT JOIN dbo.CONST_SessionType AS st
                ON st.SessionTypeID = cs.SessionTypeID
            JOIN dbo.Appointment scopeAppointment ON scopeAppointment.AppointmentID=cs.AppointmentID
              AND scopeAppointment.EmployeeID=cs.EmployeeID AND scopeAppointment.IDNumber=cs.IDNumber
            WHERE scopeAppointment.AppointmentID IN @Authorized AND scopeAppointment.EmployeeID=@Owner
              AND (f.OriginalAppointmentID IS NULL OR f.OriginalAppointmentID=scopeAppointment.AppointmentID)
              AND NOT EXISTS(SELECT 1 FROM clauth.ManagedFollowUpResponsibility owner
                   WHERE owner.FollowUpId=f.FollowUpId AND owner.CurrentOwner<>@Owner)
              AND (f.FollowUpAppointmentID IS NULL OR EXISTS (SELECT 1 FROM dbo.Appointment linked
                  WHERE linked.AppointmentID=f.FollowUpAppointmentID AND linked.EmployeeID=cs.EmployeeID AND linked.IDNumber=cs.IDNumber))
              AND (@SearchIDNumber IS NULL OR cs.IDNumber = @SearchIDNumber)
              AND (@SearchEmployeeID IS NULL OR cs.EmployeeID = @SearchEmployeeID)
              AND (@SearchAppointmentID IS NULL OR cs.AppointmentID = @SearchAppointmentID)
              AND (@SearchSessionID IS NULL OR cs.SessionID = @SearchSessionID)
              AND (@SearchAssessmentID IS NULL OR f.AssessmentID = @SearchAssessmentID)
              AND (@SearchStatus IS NULL OR f.FollowUpStatus = @SearchStatus)
            ORDER BY f.TargetDate DESC, f.FollowUpID DESC;
        """;

}
