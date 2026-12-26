using CounselLink.API.DTOs;

namespace CounselLink.API.Repositories;

public interface IAppointmentRepository
{
    Task<IEnumerable<dynamic>> SelectAuthorizedAsync(AppointmentFilterDto filter, int[]? authorizedCaseIds);
    Task<IEnumerable<dynamic>> GetAuthorizedProposalHistoryAsync(int? appointmentId, string? employeeId, string? student, int[]? authorized);
    Task<WriteResult> CancelStudentAsync(int id, Guid account, string student);
    Task<IEnumerable<dynamic>> SelectAsync(AppointmentFilterDto filter);
    Task<WriteResult> InsertAsync(CreateAppointmentDto dto);
    Task<WriteResult> UpdateAsync(int id, UpdateAppointmentDto dto);
    Task<WriteResult> DeleteAsync(int id);

    Task<WriteResult> ConfirmAsync(int id, ConfirmAppointmentDto dto);
    Task<WriteResult> StudentConfirmAsync(int id, string idNumber, ReviewedSchedule schedule);
    Task<WriteResult> CompleteAsync(int id);
    Task<WriteResult> RescheduleAsync(int id, RescheduleDto dto);
    Task<WriteResult> AcceptRescheduleAsync(int id, string idNumber);
    Task<WriteResult> SetNoShowAsync(int id);

    Task<IEnumerable<dynamic>> GetRescheduleHistoryAsync(string employeeId, int[] authorized);
    Task<WriteResult> EditConcernAsync(int id,string actor,bool student,EditAppointmentConcern detail);
    Task<IEnumerable<dynamic>> GetPermanentRescheduleHistoryAsync(int? appointmentId, string? employeeId, string? idNumber);
}
