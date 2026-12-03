CREATE FUNCTION clauth.ScheduleOfficeAllows(@Day date,@Start time(0),@End time(0))
RETURNS TABLE AS RETURN
(
    SELECT 1 AS Allowed FROM clauth.ScheduleOfficeHours
    WHERE Weekday=((DATEDIFF(day,'19000101',@Day)%7+7)%7)
      AND StartTime<=@Start AND EndTime>=@End
);
GO
CREATE FUNCTION clauth.SchedulePublicationAt(@Employee varchar(7),@Day date)
RETURNS TABLE AS RETURN
(
    SELECT TOP (1) p.Revision,p.TemplateId
    FROM clauth.SchedulePublication p
    WHERE p.EmployeeId=@Employee AND p.Kind IN ('weekly','availability')
      AND p.EffectiveFrom<=@Day AND p.EffectiveTo>@Day AND p.WithdrawnByRevision IS NULL
    ORDER BY CASE WHEN p.Kind='availability' THEN 0 ELSE 1 END,p.Revision DESC
);
GO
CREATE FUNCTION clauth.SchedulePublishedRanges(@Employee varchar(7),@Day date)
RETURNS TABLE AS RETURN
(
    SELECT range.StartTime,range.EndTime
    FROM (VALUES(((DATEDIFF(day,'19000101',@Day)%7+7)%7))) d(Weekday)
    OUTER APPLY clauth.SchedulePublicationAt(@Employee,@Day) p
    CROSS APPLY (
        SELECT t.StartTime,t.EndTime FROM clauth.ScheduleTemplateRange t
        WHERE t.TemplateId=COALESCE(p.TemplateId,CASE WHEN p.Revision IS NULL THEN 1 END)
          AND t.Weekday=d.Weekday
        UNION ALL
        SELECT r.StartTime,r.EndTime FROM clauth.SchedulePublicationRange r
        WHERE r.EmployeeId=@Employee AND r.Revision=p.Revision AND r.Weekday=d.Weekday
    ) range
);
GO
CREATE FUNCTION clauth.ScheduleCoverage(@Employee varchar(7),@Day date,@Start time(0),@End time(0))
RETURNS TABLE AS RETURN
(
    SELECT
      CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM clauth.ScheduleOfficeAllows(@Day,@Start,@End)) THEN 1 ELSE 0 END) InOffice,
      CONVERT(bit,CASE WHEN
        (p.Revision IS NULL AND EXISTS (
            SELECT 1 FROM dbo.CounselorSchedule s WHERE s.EmployeeID=@Employee AND s.ScheduleDay=@Day
              AND s.IsAvailable=1 AND s.StartTime<=@Start AND s.EndTime>=@End))
        OR p.TemplateId=1
        OR (p.Revision IS NOT NULL AND p.TemplateId IS NULL
            AND EXISTS(SELECT 1 FROM clauth.SchedulePublishedRanges(@Employee,@Day) w
                WHERE w.StartTime<=@Start AND w.EndTime>@Start)
            AND NOT EXISTS(SELECT 1 FROM clauth.SchedulePublishedRanges(@Employee,@Day) w
                WHERE w.EndTime>@Start AND w.EndTime<@End
                  AND NOT EXISTS(SELECT 1 FROM clauth.SchedulePublishedRanges(@Employee,@Day) nextRange
                      WHERE nextRange.StartTime=w.EndTime)))
        THEN 1 ELSE 0 END) HasCoverage,
      CONVERT(bit,CASE WHEN EXISTS (
          SELECT 1 FROM dbo.CounselorSchedule s WHERE s.EmployeeID=@Employee AND s.ScheduleDay=@Day
            AND s.IsAvailable=0 AND s.StartTime<@End AND s.EndTime>@Start
      ) OR EXISTS (
          SELECT 1 FROM clauth.SchedulePublication e
          LEFT JOIN clauth.SchedulePublicationRange r ON r.EmployeeId=e.EmployeeId AND r.Revision=e.Revision
          WHERE e.EmployeeId=@Employee AND e.Kind IN ('break','leave','closure')
            AND e.EffectiveFrom=@Day AND e.WithdrawnByRevision IS NULL
            AND (r.Revision IS NULL OR (r.StartTime<@End AND r.EndTime>@Start))
      ) THEN 1 ELSE 0 END) IsDisabled,
      CONVERT(bit,CASE WHEN EXISTS (
          SELECT 1 FROM dbo.CounselorBlockedSlot s WHERE s.EmployeeID=@Employee AND s.SlotDate=@Day
            AND s.StartTime<@End AND s.EndTime>@Start
      ) THEN 1 ELSE 0 END) IsManuallyBlocked
    FROM (VALUES(1)) basis(id) OUTER APPLY clauth.SchedulePublicationAt(@Employee,@Day) p
);
GO
CREATE FUNCTION clauth.ScheduleReservations(@Employee varchar(7),@NowPh datetime2(7))
RETURNS TABLE AS RETURN
(
    SELECT 'appointment' Kind,a.AppointmentID SourceId,a.AppointmentID AppointmentId,
        DATEADD(second,DATEDIFF(second,CONVERT(time(0),'00:00'),COALESCE(a.StartTime,a.AppointmentTime)),
            CONVERT(datetime2(0),a.AppointmentDate)) StartAt,
        DATEADD(second,DATEDIFF(second,CONVERT(time(0),'00:00'),
            COALESCE(a.EndTime,CONVERT(time(0),DATEADD(minute,
                CASE WHEN a.AppointmentTime>=CONVERT(time(0),'17:00') THEN 30 ELSE 60 END,
                CONVERT(datetime2(0),a.AppointmentTime))))),CONVERT(datetime2(0),a.AppointmentDate)) EndAt
    FROM dbo.Appointment a WHERE a.EmployeeID=@Employee AND a.AppointmentStatusID=2 AND a.AttendanceStatusID<>3
    UNION ALL
    SELECT 'legacy',a.AppointmentID,a.AppointmentID,s.StartScheduleDate,s.EndScheduleDate
    FROM dbo.AppointmentSchedule s JOIN dbo.Appointment a ON a.AppointmentID=s.AppointmentID
    WHERE a.EmployeeID=@Employee AND a.AppointmentStatusID IN (2,4) AND s.IsAcceptedByStudent=0
    UNION ALL
    SELECT 'proposal',v.RescheduleHistoryID,v.AppointmentID,v.ProposedStartDateTime,v.ProposedEndDateTime
    FROM dbo.fnCL_ActiveV2Reservations(@NowPh) v WHERE v.EmployeeID=@Employee
    UNION ALL
    SELECT 'follow_up',f.FollowUpID,NULL,f.ScheduledStartAt,f.ScheduledEndAt
    FROM dbo.SessionFollowUp f JOIN dbo.StudentAssessment sa ON sa.AssessmentID=f.AssessmentID
    JOIN dbo.CounselingSession cs ON cs.SessionID=sa.SessionID
    LEFT JOIN clauth.ManagedFollowUpResponsibility m ON m.FollowUpId=f.FollowUpID
    WHERE COALESCE(m.CurrentOwner,cs.EmployeeID)=@Employee AND f.FollowUpStatus='Pending'
      AND f.ScheduledStartAt IS NOT NULL AND f.ScheduledEndAt IS NOT NULL
);
