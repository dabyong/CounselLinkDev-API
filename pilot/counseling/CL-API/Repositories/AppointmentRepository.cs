using System.Data;
using CounselLink.API.Authorization;
using CounselLink.API.Data;
using CounselLink.API.DTOs;
using Dapper;

namespace CounselLink.API.Repositories;

/// <summary>
/// Dapper implementation for appointment CRUD and lifecycle stored procedures.
/// </summary>
public sealed class AppointmentRepository : IAppointmentRepository
{
    private readonly IDbConnectionFactory _factory;

    public AppointmentRepository(IDbConnectionFactory factory) => _factory = factory;

    public async Task<IEnumerable<dynamic>> SelectAuthorizedAsync(AppointmentFilterDto filter, int[]? authorizedCaseIds)
    {
        using var connection = _factory.CreateConnection();
        var selection = authorizedCaseIds is null ? "a.IDNumber=@SearchIDNumber" :
            "a.EmployeeID=@SearchEmployeeID AND a.AppointmentID IN @Authorized AND a.AppointmentStatusID NOT IN (5,6)";
        var parameters = new DynamicParameters(filter);
        parameters.Add("Authorized",authorizedCaseIds ?? []);
        return await connection.QueryAsync("""
            SELECT a.AppointmentID,a.IDNumber,a.GradeOrYearLevel,a.ProgramOrCourse,a.EmployeeID,
                   a.AppointmentDate,a.AppointmentTime,COALESCE(a.StartTime,a.AppointmentTime) AS StartTime,
                   a.EndTime,a.AppointmentTypeID,a.AppointmentStatusID,a.AttendanceStatusID,
                   CAST(NULL AS varchar(max)) AS RescheduleNote,ac.ConcernTypeID,ct.ConcernType,a.ConcernDescription,
                   CAST(NULL AS varchar(100)) AS ReferredBy,CAST(NULL AS date) AS ReferralDate,
                   original.AppointmentID AS InitialAppointmentID,parent.AppointmentID AS ParentAppointmentID
            FROM dbo.Appointment a
            OUTER APPLY(SELECT TOP(1) c.ConcernTypeID FROM dbo.AppointmentConcern c
                WHERE c.AppointmentID=a.AppointmentID ORDER BY c.AppointmentConcernID) ac
            LEFT JOIN dbo.CONST_ConcernType ct ON ct.ConcernTypeID=ac.ConcernTypeID
            LEFT JOIN dbo.Appointment original ON original.AppointmentID=a.InitialAppointmentID AND original.IDNumber=a.IDNumber
            LEFT JOIN dbo.Appointment parent ON parent.AppointmentID=a.ParentAppointmentID AND parent.IDNumber=a.IDNumber
            WHERE
            """ + " " + selection + "\n" + """
              AND (@SearchIDNumber IS NULL OR a.IDNumber=@SearchIDNumber)
              AND (@SearchAppointmentID IS NULL OR a.AppointmentID=@SearchAppointmentID)
              AND (@SearchGradeOrYear IS NULL OR a.GradeOrYearLevel=@SearchGradeOrYear)
              AND (@SearchProgram IS NULL OR a.ProgramOrCourse LIKE '%'+@SearchProgram+'%')
              AND (@SearchEmployeeID IS NULL OR a.EmployeeID=@SearchEmployeeID)
              AND (@SearchStartDate IS NULL OR a.AppointmentDate>=@SearchStartDate)
              AND (@SearchEndDate IS NULL OR a.AppointmentDate<=@SearchEndDate)
              AND (@SearchAppointmentTime IS NULL OR a.AppointmentTime=@SearchAppointmentTime)
              AND (@SearchAppointmentTypeID IS NULL OR a.AppointmentTypeID=@SearchAppointmentTypeID)
              AND (@SearchConcernTypeID IS NULL OR ac.ConcernTypeID=@SearchConcernTypeID)
              AND (@SearchStatusID IS NULL OR a.AppointmentStatusID=@SearchStatusID)
              AND (@SearchAttendanceID IS NULL OR a.AttendanceStatusID=@SearchAttendanceID)
            ORDER BY a.AppointmentDate DESC,a.AppointmentID DESC;
            """, parameters);
    }

    public async Task<IEnumerable<dynamic>> GetAuthorizedProposalHistoryAsync(int? appointmentId, string? employeeId, string? student,
        int[]? authorized)
    {
        using var connection = _factory.CreateConnection();
        var selection = authorized is null ? "h.ProposalStudentID=@Student" : "h.RescheduleHistoryID IN @Authorized";
        return await connection.QueryAsync("""
            DECLARE @NowPh datetime2(7)=DATEADD(hour,8,SYSUTCDATETIME());
            SELECT h.RescheduleHistoryID,h.AppointmentID,h.ProposalStudentID AS StudentID,h.ProposalCounselorID AS EmployeeID,
                h.OriginalStartDateTime,h.OriginalEndDateTime,h.ProposedStartDateTime,h.ProposedEndDateTime,
                h.RescheduleNote,h.ProposalStatus,h.Origin,h.ProposedAt,h.DecidedAt,h.DecisionByIDNumber,
                CAST(CASE WHEN v.RescheduleHistoryID IS NOT NULL THEN 1 ELSE 0 END AS bit) AS HasPendingReschedule,
                CASE WHEN h.ProposalStatus='Pending' AND v.RescheduleHistoryID IS NULL
                    THEN CASE WHEN h.ProposedStartDateTime<=@NowPh THEN 'Expired' ELSE 'Invalidated' END
                    ELSE h.ProposalStatus END AS EffectiveProposalStatus,
                CASE WHEN h.ProposalStatus='Pending' AND h.ProposedStartDateTime<=@NowPh
                    THEN h.ProposedStartDateTime ELSE h.DecidedAt END AS EffectiveDecidedAt,
                h.DecisionByEmployeeID
            FROM dbo.AppointmentRescheduleHistory h
            JOIN dbo.Appointment a ON a.AppointmentID=h.AppointmentID AND a.IDNumber=h.ProposalStudentID
            LEFT JOIN dbo.fnCL_ActiveV2Reservations(@NowPh) v ON v.RescheduleHistoryID=h.RescheduleHistoryID
            WHERE
            """ + " " + selection + "\n" + """
                AND h.Origin IN ('Student','Counselor') AND (@Student IS NULL OR h.ProposalStudentID=@Student)
                AND (@AppointmentId IS NULL OR h.AppointmentID=@AppointmentId)
                AND (@EmployeeId IS NULL OR h.ProposalCounselorID=@EmployeeId)
            ORDER BY h.RescheduleHistoryID DESC;
            """, new { AppointmentId = appointmentId, EmployeeId = employeeId, Student = student, Authorized = authorized ?? [] });
    }

    public async Task<WriteResult> CancelStudentAsync(int id, Guid account, string student)
    {
        using var connection = _factory.CreateConnection();
        var parameters = new DynamicParameters();
        parameters.Add("@AppointmentID", id, DbType.Int32);
        parameters.Add("@AccountID", account, DbType.Guid);
        parameters.Add("@StudentID", student, DbType.AnsiString, size: 7);
        parameters.Add("@Message", dbType: DbType.AnsiString, direction: ParameterDirection.Output, size: 255);
        await connection.ExecuteAsync("clauth.CancelStudentAppointment", parameters, commandType: CommandType.StoredProcedure);
        return new WriteResult { Message = parameters.Get<string>("@Message") };
    }

    public async Task<IEnumerable<dynamic>> SelectAsync(AppointmentFilterDto filter)
    {
        using var connection = _factory.CreateConnection();
        var parameters = new DynamicParameters();
        parameters.Add("@SearchAppointmentID", filter.SearchAppointmentID);
        parameters.Add("@SearchIDNumber", filter.SearchIDNumber);
        parameters.Add("@SearchGradeOrYear", filter.SearchGradeOrYear);
        parameters.Add("@SearchProgram", filter.SearchProgram);
        parameters.Add("@SearchEmployeeID", filter.SearchEmployeeID);
        parameters.Add("@SearchStartDate", filter.SearchStartDate);
        parameters.Add("@SearchEndDate", filter.SearchEndDate);
        parameters.Add("@SearchAppointmentTime", filter.SearchAppointmentTime);
        parameters.Add("@SearchAppointmentTypeID", filter.SearchAppointmentTypeID);
        parameters.Add("@SearchConcernTypeID", filter.SearchConcernTypeID);
        parameters.Add("@SearchStatusID", filter.SearchStatusID);
        parameters.Add("@SearchAttendanceID", filter.SearchAttendanceID);
        parameters.Add("@SearchReferredBy", filter.SearchReferredBy);
        parameters.Add("@SearchReferralStart", filter.SearchReferralStart);
        parameters.Add("@SearchReferralEnd", filter.SearchReferralEnd);

        return await connection.QueryAsync(
            "dbo.spAppointment_Select",
            parameters,
            commandType: CommandType.StoredProcedure);
    }

    public async Task<WriteResult> InsertAsync(CreateAppointmentDto dto)
    {
        using var connection = _factory.CreateConnection();
        var parameters = new DynamicParameters();
        parameters.Add("@IDNumber", dto.IDNumber);
        parameters.Add("@GradeOrYearLevel", dto.GradeOrYearLevel);
        parameters.Add("@ProgramOrCourse", dto.ProgramOrCourse);
        parameters.Add("@EmployeeID", dto.EmployeeID);
        parameters.Add("@AppointmentDate", dto.AppointmentDate);
        parameters.Add("@AppointmentTime", dto.AppointmentTime ?? dto.StartTime);
        parameters.Add("@StartTime", dto.StartTime ?? dto.AppointmentTime);
        parameters.Add("@EndTime", dto.EndTime);
        parameters.Add("@AppointmentTypeID", dto.AppointmentTypeID);
        // Included by the non-destructive spAppointment_Insert migration.
        // Must be installed in the database before deploying this repository change.
        parameters.Add("@ConcernTypeID", dto.ConcernTypeID, DbType.Int32);
        // Student-created appointments always start Requested (1), attendance Pending (1).
        // Never trust caller-supplied lifecycle status IDs during creation.
        parameters.Add("@AppointmentStatusID", 1, DbType.Int32);
        parameters.Add("@AttendanceStatusID", 1, DbType.Int32);
        parameters.Add("@ConcernDescription", dto.ConcernDescription);
        parameters.Add("@ReferredBy", dto.ReferredBy);
        parameters.Add("@ReferralDate", dto.ReferralDate);
        parameters.AddStandardOutputs();

        await connection.ExecuteAsync(
            "dbo.spAppointment_Insert",
            parameters,
            commandType: CommandType.StoredProcedure);

        return parameters.ReadWriteResult();
    }

    public async Task<WriteResult> UpdateAsync(int id, UpdateAppointmentDto dto)
    {
        using var connection = _factory.CreateConnection();
        var parameters = new DynamicParameters();
        parameters.Add("@AppointmentID", id);
        parameters.Add("@AppointmentStatusID", dto.AppointmentStatusID);
        parameters.Add("@AttendanceStatusID", dto.AttendanceStatusID);
        parameters.Add("@RescheduleNote", dto.RescheduleNote);
        parameters.Add("@ConcernDescription", dto.ConcernDescription);
        parameters.Add("@ConcernTypeID", dto.ConcernTypeID, DbType.Int32);
        // spAppointment_Update declares only @Message OUTPUT (no @NewID).
        parameters.AddMessageOutput();

        await connection.ExecuteAsync(
            "dbo.spAppointment_Update",
            parameters,
            commandType: CommandType.StoredProcedure);

        return parameters.ReadMessageResult();
    }

    public async Task<WriteResult> EditConcernAsync(int id,string actor,bool student,EditAppointmentConcern detail)
    {
        using var connection=_factory.CreateConnection();
        return await connection.QuerySingleAsync<WriteResult>("""
            SET NOCOUNT ON;
            SET XACT_ABORT ON;
            BEGIN TRANSACTION;
            DECLARE @Status int,@Attendance int,@Note varchar(max),@Message varchar(255);
            SELECT @Status=AppointmentStatusID,@Attendance=AttendanceStatusID,@Note=RescheduleNote
            FROM dbo.Appointment WITH(UPDLOCK,HOLDLOCK)
            WHERE AppointmentID=@Id AND ((@Student=1 AND IDNumber=@Actor) OR (@Student=0 AND EmployeeID=@Actor));
            IF @Status IS NULL THROW 51950,'Appointment not found.',1;
            IF @Status NOT IN (1,2,4) OR @Attendance<>1 THROW 51954,'Appointment changed.',1;
            EXEC dbo.spAppointment_Update @AppointmentID=@Id,@AppointmentStatusID=@Status,
                @AttendanceStatusID=@Attendance,@RescheduleNote=@Note,@ConcernDescription=@Description,
                @Message=@Message OUTPUT,@ConcernTypeID=@Concern;
            COMMIT;
            SELECT @Message AS Message;
            """, new { Id=id,Actor=CounselingScope.Id(actor),Student=student,Description=detail.ConcernDescription,Concern=detail.ConcernTypeID });
    }

    public async Task<WriteResult> DeleteAsync(int id)
    {
        using var connection = _factory.CreateConnection();
        // spAppointment_Delete binds only @AppointmentID and @Message (OUTPUT).
        var parameters = new DynamicParameters();
        parameters.Add("@AppointmentID", id, DbType.Int32);
        parameters.Add("@Message", dbType: DbType.String, direction: ParameterDirection.Output, size: 255);

        await connection.ExecuteAsync(
            "dbo.spAppointment_Delete",
            parameters,
            commandType: CommandType.StoredProcedure);

        return new WriteResult { Message = parameters.Get<string>("@Message") };
    }

    public async Task<WriteResult> ConfirmAsync(int id, ConfirmAppointmentDto dto)
    {
        using var connection = _factory.CreateConnection();
        var parameters = new DynamicParameters();
        parameters.Add("@AppointmentID", id);
        parameters.Add("@EmployeeID", dto.EmployeeID, DbType.AnsiString, size: 7);
        parameters.Add("@ConfirmedDate", dto.ConfirmedDate);
        parameters.Add("@ConfirmedTime", dto.ConfirmedTime ?? dto.StartTime);
        parameters.Add("@StartTime", dto.StartTime ?? dto.ConfirmedTime);
        parameters.Add("@EndTime", dto.EndTime);
        // spConfirmAppointment declares only @Message OUTPUT (no @NewID).
        parameters.Add("@Message", dbType: DbType.String, direction: ParameterDirection.Output, size: 255);

        await connection.ExecuteAsync(
            "dbo.spConfirmAppointment",
            parameters,
            commandType: CommandType.StoredProcedure);

        return new WriteResult { Message = parameters.Get<string>("@Message") };
    }

    public async Task<WriteResult> StudentConfirmAsync(int id, string idNumber, ReviewedSchedule schedule)
    {
        using var connection = _factory.CreateConnection();
        var parameters = new DynamicParameters();
        parameters.Add("@AppointmentID", id, DbType.Int32);
        parameters.Add("@IDNumber", idNumber, DbType.AnsiString, size: 7);
        parameters.Add("@ExpectedEmployeeID", schedule.CounselorId, DbType.AnsiString, size: 7);
        parameters.Add("@ExpectedDate", schedule.Start.Date, DbType.Date);
        parameters.Add("@ExpectedStart", schedule.Start.TimeOfDay, DbType.Time);
        parameters.Add("@ExpectedEnd", schedule.End.TimeOfDay, DbType.Time);
        parameters.AddMessageOutput();

        await connection.ExecuteAsync(
            "dbo.spStudentConfirmAppointment",
            parameters,
            commandType: CommandType.StoredProcedure);

        return parameters.ReadMessageResult();
    }

    public async Task<WriteResult> CompleteAsync(int id)
    {
        using var connection = _factory.CreateConnection();
        var parameters = new DynamicParameters();
        parameters.Add("@AppointmentID", id, DbType.Int32);
        parameters.AddMessageOutput();

        await connection.ExecuteAsync(
            "dbo.spCompleteAppointment",
            parameters,
            commandType: CommandType.StoredProcedure);

        return parameters.ReadMessageResult();
    }

    public async Task<WriteResult> RescheduleAsync(int id, RescheduleDto dto)
    {
        using var connection = _factory.CreateConnection();
        var parameters = new DynamicParameters();
        // spRescheduleAppointment: @AppointmentID, @NewStartDate, @NewEndDate, @RescheduleNote, @Message.
        parameters.Add("@AppointmentID", id, DbType.Int32);
        var newStart = dto.AppointmentDate.HasValue && dto.StartTime.HasValue
            ? dto.AppointmentDate.Value.Date.Add(dto.StartTime.Value)
            : dto.NewStartDate;
        var newEnd = dto.AppointmentDate.HasValue && dto.EndTime.HasValue
            ? dto.AppointmentDate.Value.Date.Add(dto.EndTime.Value)
            : dto.NewEndDate;
        if (!newStart.HasValue || !newEnd.HasValue)
            throw new ArgumentException("Provide appointmentDate, startTime and endTime, or the legacy NewStartDate/NewEndDate.");
        parameters.Add("@NewStartDate", newStart.Value);
        parameters.Add("@NewEndDate", newEnd.Value);
        parameters.Add("@RescheduleNote", dto.RescheduleNote);
        parameters.AddMessageOutput();

        await connection.ExecuteAsync(
            "dbo.spRescheduleAppointment",
            parameters,
            commandType: CommandType.StoredProcedure);

        return parameters.ReadMessageResult();
    }

    public async Task<WriteResult> AcceptRescheduleAsync(int id, string idNumber)
    {
        using var connection = _factory.CreateConnection();
        var parameters = new DynamicParameters();
        parameters.Add("@AppointmentID", id, DbType.Int32);
        parameters.Add("@IDNumber", idNumber);
        parameters.AddMessageOutput();

        await connection.ExecuteAsync(
            "dbo.spStudentAcceptReschedule",
            parameters,
            commandType: CommandType.StoredProcedure);

        return parameters.ReadMessageResult();
    }

    public async Task<WriteResult> SetNoShowAsync(int id)
    {
        using var connection = _factory.CreateConnection();
        var parameters = new DynamicParameters();
        parameters.Add("@AppointmentID", id, DbType.Int32);
        parameters.AddMessageOutput();

        await connection.ExecuteAsync(
            "dbo.spSetAppointmentNoShow",
            parameters,
            commandType: CommandType.StoredProcedure);

        return parameters.ReadMessageResult();
    }

    public async Task<IEnumerable<dynamic>> GetPermanentRescheduleHistoryAsync(
        int? appointmentId, string? employeeId, string? idNumber)
    {
        using var connection = _factory.CreateConnection();
        var parameters = new DynamicParameters();
        parameters.Add("@AppointmentID", appointmentId, DbType.Int32);
        parameters.Add("@EmployeeID", employeeId, DbType.AnsiString, size: 7);
        parameters.Add("@IDNumber", idNumber, DbType.AnsiString, size: 7);

        return await connection.QueryAsync(
            "dbo.spCL_AppointmentRescheduleHistory_Select",
            parameters,
            commandType: CommandType.StoredProcedure);
    }

    public async Task<IEnumerable<dynamic>> GetRescheduleHistoryAsync(string employeeId, int[] authorized)
    {
        if (authorized.Length == 0) return [];
        using var connection = _factory.CreateConnection();
        return await connection.QueryAsync("""
            SELECT a.AppointmentID,a.IDNumber AS StudentID,a.EmployeeID,s.StartScheduleDate,s.EndScheduleDate,
                s.RescheduleNote,s.IsAcceptedByStudent,s.UpdatedAt
            FROM dbo.AppointmentSchedule s
            """ + CounselingScope.LegacyHistoryOwner + """
                AND s.ScheduleID IN @Authorized
            ORDER BY s.UpdatedAt DESC,s.ScheduleID DESC;
            """, new { Employee = new DbString { Value=employeeId, IsAnsi=true, Length=7 }, Authorized=authorized });
    }

}
