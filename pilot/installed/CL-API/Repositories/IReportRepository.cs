using CounselLink.API.DTOs;

namespace CounselLink.API.Repositories;

public interface IReportRepository
{
    Task<IEnumerable<dynamic>> CompletedAppointmentsAsync(MonthlyReportFilterDto filter, int[] authorized);
    Task<IEnumerable<dynamic>> ConcernFrequencyAsync(MonthlyReportFilterDto filter, int[] authorized);
    Task<IEnumerable<dynamic>> SessionModesAsync(MonthlyReportFilterDto filter, int[] authorized);
    Task<IEnumerable<dynamic>> ExternalReferralsAsync(MonthlyReportFilterDto filter, int[] authorized);
    Task<IEnumerable<dynamic>> MasterlistAsync(int[] authorized, string? employee);
    Task<AppointmentReportingSummary> SummaryAsync(AppointmentReportingFilterDto filter, int[] authorizedCaseIds);
}
