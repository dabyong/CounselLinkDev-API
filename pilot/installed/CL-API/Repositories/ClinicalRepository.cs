using System.Data;
using CounselLink.API.Data;
using CounselLink.API.DTOs;
using Dapper;

namespace CounselLink.API.Repositories;

/// <summary>
/// Dapper implementation for clinical sessions, assessments, monitoring and follow-ups.
/// Keeps existing stored-procedure contracts; new read procedures are additive.
/// </summary>
public sealed class ClinicalRepository : IClinicalRepository
{
    private readonly IDbConnectionFactory _factory;

    public ClinicalRepository(IDbConnectionFactory factory) => _factory = factory;

    public async Task<WriteResult> InsertSessionAsync(CounselingSessionDto dto)
    {
        using var connection = _factory.CreateConnection();
        // spCounselingSession_Insert: the procedure accepts NULL but normal API sessions
        // must default to ID 3; explicit 1 (monitoring) and 2 (follow-up) remain valid.
        var parameters = new DynamicParameters();
        if (!ClinicalInput.TryTimes(dto.SessionDate, dto.SessionStartTime, dto.SessionEndTime,
                dto.StartTime, dto.EndTime, true, out var times))
            throw new ArgumentException("Enter valid actual session times on the reported date, with end after start.");
        parameters.Add("@AppointmentID", dto.AppointmentID, DbType.Int32);
        parameters.Add("@IDNumber", dto.IDNumber, DbType.AnsiString, size: 7);
        parameters.Add("@EmployeeID", dto.EmployeeID, DbType.AnsiString, size: 7);
        parameters.Add("@SessionDate", ClinicalInput.StandaloneDate(dto.SessionDate!, times.Date), DbType.DateTime);
        parameters.Add("@SessionTypeID", dto.SessionTypeID ?? 3, DbType.Int32);
        parameters.Add("@GeneralNotes", dto.GeneralNotes, DbType.AnsiString, size: -1);
        parameters.Add("@SessionStartTime", times.Start, DbType.DateTime);
        parameters.Add("@SessionEndTime", times.End, DbType.DateTime);
        parameters.AddStandardOutputs();

        await connection.ExecuteAsync(
            "dbo.spCounselingSession_Insert",
            parameters,
            commandType: CommandType.StoredProcedure);

        return parameters.ReadWriteResult();
    }

    public async Task<IEnumerable<CounselingSessionResponse>> SelectSessionsAsync(CounselingSessionFilterDto filter, int[] authorized, string owner)
    {
        using var connection = _factory.CreateConnection();
        var parameters = new DynamicParameters();
        parameters.Add("@SearchAppointmentID", filter.SearchAppointmentID);
        parameters.Add("@SearchIDNumber", filter.SearchIDNumber);
        parameters.Add("@SearchEmployeeID", filter.SearchEmployeeID);

        parameters.Add("@Authorized", authorized);
        parameters.Add("@Owner", owner, DbType.AnsiString, size: 7);
        return await connection.QueryAsync<CounselingSessionResponse>(
            ScopedClinicalSql.Sessions, parameters);
    }

    public async Task<WriteResult> InsertAssessmentAsync(StudentAssessmentDto dto)
    {
        using var connection = _factory.CreateConnection();
        var parameters = new DynamicParameters();
        parameters.Add("@SessionID", dto.SessionID);
        parameters.Add("@ProgressNotes", dto.ProgressNotes, DbType.AnsiString, size: -1);
        parameters.Add("@IsFollowUpNeeded", dto.IsFollowUpNeeded);
        parameters.Add("@IsForMonitoring", dto.IsForMonitoring);
        parameters.Add("@SpecialistReferralID", dto.SpecialistReferralID);
        parameters.AddStandardOutputs();

        await connection.ExecuteAsync(
            "dbo.spStudentAssessment_Insert",
            parameters,
            commandType: CommandType.StoredProcedure);

        return parameters.ReadWriteResult();
    }

    public async Task<WriteResult> UpdateAssessmentAsync(int assessmentId, StudentAssessmentUpdateDto dto)
    {
        using var connection = _factory.CreateConnection();
        var parameters = new DynamicParameters();
        parameters.Add("@AssessmentID", assessmentId);
        parameters.Add("@ProgressNotes", dto.ProgressNotes);
        parameters.Add("@IsFollowUpNeeded", dto.IsFollowUpNeeded);
        parameters.Add("@IsForMonitoring", dto.IsForMonitoring);
        parameters.Add("@SpecialistReferralID", dto.SpecialistReferralID);
        parameters.AddMessageOutput();

        await connection.ExecuteAsync(
            "dbo.spStudentAssessment_Update",
            parameters,
            commandType: CommandType.StoredProcedure);

        return parameters.ReadMessageResult();
    }

    public async Task<IEnumerable<dynamic>> SelectAssessmentsAsync(StudentAssessmentFilterDto filter, int[] authorized, string owner)
    {
        using var connection = _factory.CreateConnection();
        var parameters = new DynamicParameters();
        parameters.Add("@SearchAssessmentID", filter.SearchAssessmentID);
        parameters.Add("@SearchSessionID", filter.SearchSessionID);

        parameters.Add("@Authorized", authorized);
        parameters.Add("@Owner", owner, DbType.AnsiString, size: 7);
        return await connection.QueryAsync(
            ScopedClinicalSql.Assessments, parameters);
    }

    public async Task<IEnumerable<dynamic>> SelectMonitoringAsync(ClinicalTrackingFilterDto filter, int[] authorized, string owner)
    {
        using var connection = _factory.CreateConnection();
        var parameters = new DynamicParameters();
        parameters.Add("@SearchIDNumber", filter.SearchIDNumber);
        parameters.Add("@SearchEmployeeID", filter.SearchEmployeeID);
        parameters.Add("@SearchAppointmentID", filter.SearchAppointmentID);
        parameters.Add("@SearchSessionID", filter.SearchSessionID);

        parameters.Add("@Authorized", authorized);
        parameters.Add("@Owner", owner, DbType.AnsiString, size: 7);
        return await connection.QueryAsync(
            ScopedClinicalSql.Monitoring, parameters);
    }

    public async Task<IEnumerable<dynamic>> SelectFollowUpNeedsAsync(ClinicalTrackingFilterDto filter, int[] authorized, string owner)
    {
        using var connection = _factory.CreateConnection();
        var parameters = new DynamicParameters();
        parameters.Add("@SearchIDNumber", filter.SearchIDNumber);
        parameters.Add("@SearchEmployeeID", filter.SearchEmployeeID);
        parameters.Add("@SearchAppointmentID", filter.SearchAppointmentID);
        parameters.Add("@SearchSessionID", filter.SearchSessionID);

        parameters.Add("@Authorized", authorized);
        parameters.Add("@Owner", owner, DbType.AnsiString, size: 7);
        return await connection.QueryAsync(
            ScopedClinicalSql.FollowUpNeeds, parameters);
    }

    public async Task<WriteResult> InsertFollowUpAsync(SessionFollowUpDto dto)
    {
        using var connection = _factory.CreateConnection();
        var parameters = new DynamicParameters();
        parameters.Add("@AssessmentID", dto.AssessmentID);
        parameters.Add("@TargetDate", dto.TargetDate);
        // Dapper sends explicit NULL rather than using SQL parameter defaults.
        // Supply Pending when omitted so the NOT NULL database column is valid.
        parameters.Add("@FollowUpStatus", string.IsNullOrWhiteSpace(dto.FollowUpStatus)
            ? "Pending" : dto.FollowUpStatus.Trim());
        parameters.Add("@ActionRequired", dto.ActionRequired);
        parameters.Add("@ResolutionNotes", dto.ResolutionNotes);
        parameters.AddStandardOutputs();

        await connection.ExecuteAsync(
            "dbo.spSessionFollowUp_Insert",
            parameters,
            commandType: CommandType.StoredProcedure);

        return parameters.ReadWriteResult();
    }

    public async Task<WriteResult> UpdateFollowUpAsync(int followUpId, SessionFollowUpUpdateDto dto)
    {
        using var connection = _factory.CreateConnection();
        var parameters = new DynamicParameters();
        parameters.Add("@FollowUpID", followUpId);
        parameters.Add("@TargetDate", dto.TargetDate);
        parameters.Add("@FollowUpStatus", dto.FollowUpStatus);
        parameters.Add("@ActionRequired", dto.ActionRequired);
        parameters.Add("@ResolutionNotes", dto.ResolutionNotes);
        parameters.AddMessageOutput();

        await connection.ExecuteAsync(
            "dbo.spSessionFollowUp_Update",
            parameters,
            commandType: CommandType.StoredProcedure);

        return parameters.ReadMessageResult();
    }

    public async Task<IEnumerable<dynamic>> SelectFollowUpsAsync(SessionFollowUpFilterDto filter, int[] authorized, string owner)
    {
        using var connection = _factory.CreateConnection();
        var parameters = new DynamicParameters();
        parameters.Add("@SearchAssessmentID", filter.SearchAssessmentID);
        parameters.Add("@SearchStatus", filter.SearchStatus);

        parameters.Add("@Authorized", authorized);
        parameters.Add("@Owner", owner, DbType.AnsiString, size: 7);
        return await connection.QueryAsync(
            ScopedClinicalSql.FollowUps, parameters);
    }

    public async Task<IEnumerable<dynamic>> SelectFollowUpDetailsAsync(ClinicalFollowUpDetailsFilterDto filter, int[] authorized, string owner)
    {
        using var connection = _factory.CreateConnection();
        var parameters = new DynamicParameters();
        parameters.Add("@SearchIDNumber", filter.SearchIDNumber);
        parameters.Add("@SearchEmployeeID", filter.SearchEmployeeID);
        parameters.Add("@SearchAppointmentID", filter.SearchAppointmentID);
        parameters.Add("@SearchSessionID", filter.SearchSessionID);
        parameters.Add("@SearchAssessmentID", filter.SearchAssessmentID);
        parameters.Add("@SearchStatus", filter.SearchStatus);

        parameters.Add("@Authorized", authorized);
        parameters.Add("@Owner", owner, DbType.AnsiString, size: 7);
        return await connection.QueryAsync(
            ScopedClinicalSql.FollowUpDetails, parameters);
    }
}
