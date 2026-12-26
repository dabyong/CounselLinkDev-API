using CounselLink.API.Authorization;
using System.Globalization;
using System.Data;
using CounselLink.API.Data;
using CounselLink.API.DTOs;
using Dapper;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;

namespace CounselLink.API.Controllers;

/// <summary>
/// Saves counselor availability changes for the Update Schedule UI.
/// One transaction is used for all selected slots on a day.
/// </summary>
[ApiController]
[Route("api/counselor-schedules/availability")]
public sealed class ScheduleBlockingController : ControllerBase
{
    private readonly IDbConnectionFactory _factory;

    public ScheduleBlockingController(IDbConnectionFactory factory) => _factory = factory;

    [CounselingAccess(CounselingPolicy.Counselor)]
    [HttpPut]
    public async Task<IActionResult> UpdateDay([FromBody] UpdateBlockedSlotsDto dto)
    {
        if (dto is null || string.IsNullOrWhiteSpace(dto.EmployeeId) ||
            dto.EmployeeId.Length > 7 || dto.Date == default)
        {
            return BadRequest(new { error = "employeeId and date are required." });
        }

        var date = dto.Date.Date;
        var philippineNow = DateTime.UtcNow.AddHours(8);

        if (date < philippineNow.Date)
            return BadRequest(new { error = "Cannot modify past dates." });

        if (dto.Slots is null || dto.Slots.Count == 0)
            return BadRequest(new { error = "Provide one or more slots." });

        if (dto.Slots.Count > 20)
            return BadRequest(new { error = "Too many slots for one day." });

        var seen = new HashSet<(TimeSpan Start, TimeSpan End)>();

        foreach (var slot in dto.Slots)
        {
            if (slot.StartTime.Ticks % TimeSpan.TicksPerSecond != 0 ||
                slot.EndTime.Ticks % TimeSpan.TicksPerSecond != 0 ||
                slot.StartTime < TimeSpan.Zero || slot.EndTime >= TimeSpan.FromDays(1) ||
                slot.EndTime <= slot.StartTime || !seen.Add((slot.StartTime, slot.EndTime)))
            {
                return BadRequest(new { error = "Invalid, duplicate, or out-of-hours UI slot." });
            }

            // A past slot would still show Blocked in the availability GET
            // even if its block were removed. Avoid a misleading success.
            if (date == philippineNow.Date && slot.StartTime <= philippineNow.TimeOfDay)
            {
                return BadRequest(new { error = "Cannot modify a slot that has already started." });
            }
        }

        // School-year starts on August 1, matching the existing schedule convention.
        // Change this boundary if your school uses a different school-year start.
        var schoolYearStart = date.Month >= 8
            ? new DateTime(date.Year, 8, 1)
            : new DateTime(date.Year - 1, 8, 1);

        try
        {
            using var db = _factory.CreateConnection();
            db.Open();
            using var tx = db.BeginTransaction(IsolationLevel.Serializable);
            await db.ExecuteAsync(ManagementStore.ScopeLockSql,new { Mode="Shared" },tx);

            await db.ExecuteAsync("dbo.spCL_LockCounselorDays",
                new { EmployeeID = dto.EmployeeId, FirstDate = date }, tx,
                commandType: CommandType.StoredProcedure);

            var eligible = await db.ExecuteScalarAsync<bool>("""
                SELECT CONVERT(bit,CASE WHEN EXISTS (
                    SELECT 1 FROM clauth.EffectiveCounselorScope(@Date) a
                    WHERE a.EmployeeID=@Employee AND a.SchoolYear=@Year
                ) THEN 1 ELSE 0 END);
                """, new { Employee=CounselingScope.Id(dto.EmployeeId),Year=schoolYearStart,Date=date },tx);
            if (!eligible)
                return StatusCode(403, new { code = "operation_forbidden" });

            foreach (var slot in dto.Slots)
            {
                var args = new
                {
                    id = dto.EmployeeId,
                    date,
                    start = slot.StartTime,
                    end = slot.EndTime,
                    reason = slot.Reason,
                    startAt = date + slot.StartTime,
                    endAt = date + slot.EndTime,
                    schoolYear = schoolYearStart
                };

                var coverage = await db.QuerySingleAsync<CalendarCoverage>("""
                    SELECT c.InOffice,c.HasCoverage,c.IsDisabled,
                        CONVERT(bit,CASE WHEN EXISTS (
                            SELECT 1 FROM clauth.SchedulePublishedRanges(@id,@date)
                            WHERE StartTime=@start AND EndTime=@end) THEN 1 ELSE 0 END) AS ExactRange,
                        CONVERT(bit,CASE WHEN EXISTS (
                            SELECT 1 FROM dbo.CounselorBlockedSlot
                            WHERE EmployeeID=@id AND SlotDate=@date AND StartTime=@start AND EndTime=@end
                        ) THEN 1 ELSE 0 END) AS ExistingBlock
                    FROM clauth.ScheduleCoverage(@id,@date,@start,@end) c;
                    """,args,tx);
                if (!coverage.InOffice || !coverage.ExactRange)
                    return BadRequest(new { error = "Invalid, duplicate, or out-of-hours UI slot." });

                var reservations = (await db.QueryAsync<string>("""
                    SELECT DISTINCT Kind FROM clauth.ScheduleReservations(@id,DATEADD(hour,8,SYSUTCDATETIME()))
                    WHERE StartAt<@endAt AND EndAt>@startAt;
                    """,args,tx)).ToHashSet(StringComparer.Ordinal);

                if (reservations.Contains("appointment"))
                    return SlotConflict(tx, slot, "slot_booked_appointment", "overlaps a confirmed appointment");
                if (reservations.Contains("follow_up"))
                    return SlotConflict(tx, slot, "slot_booked_follow_up", "overlaps a scheduled follow-up");

                if (!slot.IsAvailable)
                {
                    if (!coverage.HasCoverage)
                        return SlotConflict(tx, slot, "slot_schedule_changed", "is outside the counselor's available schedule");
                    if (reservations.Contains("transfer"))
                        return SlotConflict(tx, slot, "slot_pending_transfer", "overlaps a pending confirmed transfer");
                    if (reservations.Contains("legacy") || reservations.Contains("proposal"))
                        return SlotConflict(tx, slot, "slot_pending_reschedule", "overlaps a pending reschedule");
                    if (coverage.IsDisabled && !coverage.ExistingBlock)
                        return SlotConflict(tx, slot, "slot_schedule_changed", "overlaps a disabled schedule period");
                }

                await db.ExecuteAsync("EXEC clauth.WritePersonalCalendarRange @id=@id,@date=@date,@start=@start,@end=@end,@schoolYear=@schoolYear,@reason=@reason,@available=@available;",
                    new { args.id,args.date,args.start,args.end,args.schoolYear,args.reason,available=slot.IsAvailable },tx);
            }

            tx.Commit();
            return Ok(new
            {
                employeeId = dto.EmployeeId,
                date = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                updatedSlots = dto.Slots.Count,
                message = "Schedule changes saved."
            });
        }
        catch (SqlException ex) when (ScheduleWriteErrors.FromSql(ex.Number) is not null)
        {
            return ScheduleWriteErrors.FromSql(ex.Number)!;
        }
        catch (Exception)
        {
            return StatusCode(500, new { error = "Schedule changes could not be saved." });
        }
    }

    private sealed record CalendarCoverage(bool InOffice,bool HasCoverage,bool IsDisabled,
        bool ExactRange,bool ExistingBlock);

    private static IActionResult SlotConflict(IDbTransaction tx, BlockSlotDto slot, string code, string detail)
    {
        tx.Rollback();
        var start = DateTime.MinValue.Add(slot.StartTime).ToString("h:mm tt", CultureInfo.InvariantCulture);
        var end = DateTime.MinValue.Add(slot.EndTime).ToString("h:mm tt", CultureInfo.InvariantCulture);
        return ScheduleWriteErrors.Result(409, code, $"{start}–{end} {detail}. No schedule changes were saved.");
    }
}
