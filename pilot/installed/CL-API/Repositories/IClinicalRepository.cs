using CounselLink.API.DTOs;

namespace CounselLink.API.Repositories;

public interface IClinicalRepository
{
    Task<WriteResult> InsertSessionAsync(CounselingSessionDto dto);
    Task<IEnumerable<CounselingSessionResponse>> SelectSessionsAsync(CounselingSessionFilterDto filter, int[] authorized, string owner);

    Task<WriteResult> InsertAssessmentAsync(StudentAssessmentDto dto);
    Task<WriteResult> UpdateAssessmentAsync(int assessmentId, StudentAssessmentUpdateDto dto);
    Task<IEnumerable<dynamic>> SelectAssessmentsAsync(StudentAssessmentFilterDto filter, int[] authorized, string owner);
    Task<IEnumerable<dynamic>> SelectMonitoringAsync(ClinicalTrackingFilterDto filter, int[] authorized, string owner);
    Task<IEnumerable<dynamic>> SelectFollowUpNeedsAsync(ClinicalTrackingFilterDto filter, int[] authorized, string owner);

    Task<WriteResult> InsertFollowUpAsync(SessionFollowUpDto dto);
    Task<WriteResult> UpdateFollowUpAsync(int followUpId, SessionFollowUpUpdateDto dto);
    Task<IEnumerable<dynamic>> SelectFollowUpsAsync(SessionFollowUpFilterDto filter, int[] authorized, string owner);
    Task<IEnumerable<dynamic>> SelectFollowUpDetailsAsync(ClinicalFollowUpDetailsFilterDto filter, int[] authorized, string owner);
}
