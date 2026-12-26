using Microsoft.AspNetCore.Mvc;

namespace CounselLink.API.Controllers;

internal static class ScheduleWriteErrors
{
    internal static ObjectResult? FromSql(int number) => number switch
    {
        51909 => Result(400, "invalid_booking_hours", "The booking must fit office hours and cannot cross lunch."),
        51910 or 51911 => Result(400, "invalid_booking_time", "Provide a counselor, a date and a valid start and end time."),
        51912 => Result(400, "booking_time_elapsed", "The selected booking time has passed. Choose a future time."),
        51913 => Result(409, "counselor_not_found", "The counselor no longer exists."),
        51915 or 51916 => Result(409, "slot_schedule_changed", "The slot is outside the counselor's available schedule."),
        51917 => Result(409, "slot_manually_blocked", "The slot has been blocked by the counselor. Choose a different time."),
        51918 => Result(409, "slot_booked_appointment", "The slot overlaps a confirmed appointment. Choose a different time."),
        51919 => Result(409, "slot_pending_reschedule", "The slot overlaps a pending reschedule. Choose a different time."),
        52021 => Result(409, "slot_booked_follow_up", "The slot overlaps a scheduled follow-up. Choose a different time."),
        53432 => Result(409, "schedule_changed", "The schedule changed while the request was being processed. Refresh and review it."),
        53433 => Result(409, "scheduled_follow_up_reactivation", "A completed or cancelled scheduled follow-up cannot be reopened through this action."),
        53470 => Result(400, "invalid_reschedule_request", "Provide the required reviewed proposal or schedule."),
        53471 => Result(404, "proposal_not_found", "The appointment or proposal could not be found."),
        53472 => Result(409, "proposal_stale", "The proposal changed. Refresh and review it again."),
        53473 => Result(409, "proposal_expired", "The proposed time has already started. Refresh to review your options."),
        53474 => Result(409, "proposal_ineligible", "This appointment or proposal can no longer use that schedule."),
        53475 => Result(409, "proposal_action_forbidden", "This action is unavailable for your role on this proposal."),
        53476 => Result(409, "proposal_pending", "Resolve the pending reschedule before continuing."),
        53530 => Result(409, "managed_follow_up_edit_forbidden", "Use the managed follow-up workflow to change this follow-up."),
        51914 or 52006 or 52214 or 53105 or 53121 or 1205 or 1222 =>
            Result(503, "schedule_temporarily_busy", "The schedule is busy. Refresh it before trying again."),
        -2 => Result(503, "schedule_response_timeout", "The schedule request timed out. Refresh to verify its outcome before trying again."),
        _ => null
    };

    internal static ObjectResult Result(int status, string code, string message) =>
        new(new { code, message, error = message }) { StatusCode = status };
}
