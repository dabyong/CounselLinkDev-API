ALTER FUNCTION clauth.ScheduleReservations(@Employee varchar(7),@NowPh datetime2(7))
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
    UNION ALL
    SELECT 'transfer',p.AppointmentId,p.AppointmentId,
        DATEADD(second,DATEDIFF(second,CONVERT(time(0),'00:00'),p.StartTime),CONVERT(datetime2(0),p.AppointmentDate)),
        DATEADD(second,DATEDIFF(second,CONVERT(time(0),'00:00'),p.EndTime),CONVERT(datetime2(0),p.AppointmentDate))
    FROM clauth.ConfirmedTransferProposal p
    WHERE p.Destination=@Employee AND p.State IN ('AwaitingCounselor','AwaitingStudent')
      AND p.ExpiresUtc>DATEADD(hour,-8,@NowPh)
);
GO
ALTER PROCEDURE dbo.spCL_ValidateBooking
    @AppointmentID int=NULL,@EmployeeID varchar(7),@AppointmentDate date,
    @StartTime time(0),@EndTime time(0),@IgnoreV2ProposalID int=NULL
AS
BEGIN
    SET NOCOUNT ON;
    IF @EmployeeID IS NULL OR @AppointmentDate IS NULL OR @StartTime IS NULL OR @EndTime IS NULL
        THROW 51910,'Counselor, date, startTime and endTime are required.',1;
    IF @EndTime<=@StartTime THROW 51911,'endTime must be after startTime.',1;
    DECLARE @now datetime2(7)=DATEADD(hour,8,SYSUTCDATETIME()),
        @startAt datetime2(0)=DATEADD(second,DATEDIFF(second,'00:00',@StartTime),CONVERT(datetime2(0),@AppointmentDate)),
        @endAt datetime2(0)=DATEADD(second,DATEDIFF(second,'00:00',@EndTime),CONVERT(datetime2(0),@AppointmentDate));
    IF @startAt<=@now THROW 51912,'Cannot book a past time.',1;
    IF DATEDIFF(minute,@StartTime,@EndTime)>120 OR
       NOT EXISTS(SELECT 1 FROM clauth.ScheduleOfficeAllows(@AppointmentDate,@StartTime,@EndTime))
        THROW 51909,'Booking must fit office hours and cannot cross lunch.',1;
    EXEC dbo.spCL_LockCounselorDays @EmployeeID,@AppointmentDate;
    DECLARE @covered bit,@disabled bit,@blocked bit;
    SELECT @covered=HasCoverage,@disabled=IsDisabled,@blocked=IsManuallyBlocked
    FROM clauth.ScheduleCoverage(@EmployeeID,@AppointmentDate,@StartTime,@EndTime);
    IF @covered=0 THROW 51915,'Counselor is not scheduled for this entire slot.',1;
    IF @disabled=1 THROW 51916,'Counselor is unavailable for this slot.',1;
    IF @blocked=1 THROW 51917,'Slot has been blocked by the counselor.',1;

    DECLARE @conflicts TABLE(Kind varchar(12) NOT NULL);
    INSERT @conflicts
    SELECT Kind FROM clauth.ScheduleReservations(@EmployeeID,DATEADD(hour,8,SYSUTCDATETIME()))
    WHERE StartAt<@endAt AND EndAt>@startAt
      AND CASE
          WHEN Kind IN ('appointment','legacy') AND AppointmentId=@AppointmentID THEN 0
          WHEN Kind='proposal' AND AppointmentId=@AppointmentID AND SourceId=@IgnoreV2ProposalID THEN 0
          ELSE 1 END=1;
    IF EXISTS(SELECT 1 FROM @conflicts WHERE Kind='appointment')
        THROW 51918,'The counselor already has an appointment overlapping this slot.',1;
    IF EXISTS(SELECT 1 FROM @conflicts WHERE Kind='legacy')
        THROW 51919,'There is a pending reschedule overlapping this slot.',1;
    IF EXISTS(SELECT 1 FROM @conflicts WHERE Kind='follow_up')
        THROW 52021,'The counselor already has a scheduled follow-up overlapping this slot.',1;
    IF EXISTS(SELECT 1 FROM @conflicts WHERE Kind IN ('proposal','transfer'))
        THROW 51919,'There is a pending reschedule overlapping this slot.',1;
END;
GO
ALTER PROCEDURE clauth.ChangeSchedule
    @EmployeeId varchar(7),@From date,@To date,@Expected bigint,@Kind varchar(12),
    @TemplateId int=NULL,@Publication bigint=NULL,@Ranges nvarchar(max),@Apply bit
AS
BEGIN
    SET NOCOUNT ON;
    IF @@TRANCOUNT=0 OR APPLOCK_MODE('public','CounselLink.Director.EffectiveScope','Transaction')
        NOT IN ('Shared','Exclusive') THROW 56443,'Schedule transaction required.',1;
    IF @Apply=1 AND APPLOCK_MODE('public','CounselLink.Director.EffectiveScope','Transaction')<>'Exclusive'
        THROW 56443,'Exclusive scope lock required.',1;
    IF @From IS NULL OR @To IS NULL OR @Expected IS NULL OR @Apply IS NULL OR @Kind IS NULL OR
       @Kind NOT IN ('weekly','availability','break','leave','closure','withdraw') OR ISJSON(@Ranges)<>1 OR
       DATEDIFF(day,@From,@To) NOT BETWEEN 1 AND 366 OR @From<CONVERT(date,DATEADD(hour,8,SYSUTCDATETIME())) OR
       (@Kind NOT IN ('weekly','withdraw') AND DATEDIFF(day,@From,@To)<>1)
        THROW 56443,'Invalid schedule period.',1;

    DECLARE @day date=@From;
    WHILE @day<@To
    BEGIN
        EXEC dbo.spCL_LockCounselorDays @EmployeeId,@day;
        SET @day=DATEADD(day,1,@day);
    END;
    DECLARE @current bigint=0;
    SELECT @current=Revision FROM clauth.ScheduleRevision WITH(UPDLOCK,HOLDLOCK) WHERE EmployeeId=@EmployeeId;
    IF @Expected<>@current THROW 56444,'Calendar version changed.',1;
    IF @Kind='withdraw' AND NOT EXISTS(SELECT 1 FROM clauth.SchedulePublication
       WHERE EmployeeId=@EmployeeId AND Revision=@Publication AND EffectiveFrom=@From AND EffectiveTo=@To
          AND WithdrawnByRevision IS NULL) THROW 56444,'Schedule publication changed.',1;

    DECLARE @windows TABLE(Weekday tinyint,StartTime time(0),EndTime time(0));
    INSERT @windows
    SELECT Weekday,StartTime,EndTime FROM OPENJSON(@Ranges)
        WITH(Weekday tinyint '$.weekday',StartTime time(0) '$.startTime',EndTime time(0) '$.endTime');
    IF EXISTS(SELECT 1 FROM @windows w WHERE w.Weekday IS NULL OR w.StartTime IS NULL OR w.EndTime IS NULL
        OR w.StartTime>=w.EndTime OR NOT EXISTS(SELECT 1 FROM clauth.ScheduleOfficeHours o WHERE o.Weekday=w.Weekday
            AND o.StartTime<=w.StartTime AND o.EndTime>=w.EndTime)
        OR (@Kind<>'weekly' AND w.Weekday<>((DATEDIFF(day,'19000101',@From)%7+7)%7))
        OR (@Kind IN ('weekly','availability') AND DATEDIFF(minute,w.StartTime,w.EndTime)>120))
        OR EXISTS(SELECT 1 FROM @windows a JOIN @windows b ON a.Weekday=b.Weekday AND
            a.StartTime<b.StartTime AND a.EndTime>b.StartTime)
        OR EXISTS(SELECT 1 FROM @windows GROUP BY Weekday,StartTime HAVING COUNT(*)>1)
        THROW 56443,'Invalid schedule ranges.',1;

    IF (@TemplateId IS NOT NULL AND (@TemplateId<>1 OR @Kind<>'weekly' OR EXISTS(SELECT 1 FROM @windows)))
       OR (@Kind='weekly' AND @TemplateId IS NULL AND NOT EXISTS(SELECT 1 FROM @windows))
       OR (@Kind='withdraw' AND EXISTS(SELECT 1 FROM @windows))
        THROW 56443,'Invalid schedule template or publication.',1;

    DECLARE @protected TABLE
        (Kind varchar(12),Day date,StartTime time(0),EndTime time(0),WasCovered bit,WasDisabled bit);
    DECLARE @now datetime2(7)=DATEADD(hour,8,SYSUTCDATETIME());
    IF EXISTS(SELECT 1 FROM clauth.ScheduleReservations(@EmployeeId,@now) r
        WHERE r.StartAt<CONVERT(datetime2(0),@To) AND r.EndAt>CONVERT(datetime2(0),@From)
        AND r.EndAt>@now AND CONVERT(date,r.StartAt)<>CONVERT(date,r.EndAt))
        THROW 56445,'An existing reservation spans more than one calendar day.',1;
    INSERT @protected
    SELECT r.Kind,CONVERT(date,r.StartAt),CONVERT(time(0),r.StartAt),CONVERT(time(0),r.EndAt),
        coverage.HasCoverage,coverage.IsDisabled
    FROM clauth.ScheduleReservations(@EmployeeId,@now) r
    CROSS APPLY clauth.ScheduleCoverage(@EmployeeId,CONVERT(date,r.StartAt),
        CONVERT(time(0),r.StartAt),CONVERT(time(0),r.EndAt)) coverage
    WHERE r.StartAt<CONVERT(datetime2(0),@To) AND r.EndAt>CONVERT(datetime2(0),@From) AND r.EndAt>@now
       AND CONVERT(date,r.StartAt)=CONVERT(date,r.EndAt);

    SAVE TRANSACTION schedule_review;
    DECLARE @next bigint=@current+1;
    IF @current=0 INSERT clauth.ScheduleRevision VALUES(@EmployeeId,@next);
    ELSE UPDATE clauth.ScheduleRevision SET Revision=@next WHERE EmployeeId=@EmployeeId;
    IF @Kind='withdraw'
        UPDATE clauth.SchedulePublication SET WithdrawnByRevision=@next WHERE EmployeeId=@EmployeeId AND Revision=@Publication;
    ELSE
    BEGIN
        INSERT clauth.SchedulePublication(EmployeeId,Revision,Kind,EffectiveFrom,EffectiveTo,TemplateId)
            VALUES(@EmployeeId,@next,@Kind,@From,@To,@TemplateId);
        INSERT clauth.SchedulePublicationRange SELECT @EmployeeId,@next,Weekday,StartTime,EndTime FROM @windows;
    END;

    DECLARE @conflict int=0;
    SELECT @conflict=MAX(CASE WHEN r.Kind IN ('proposal','legacy','transfer') THEN 1 ELSE 2 END)
    FROM @protected r CROSS APPLY clauth.ScheduleCoverage(@EmployeeId,r.Day,r.StartTime,r.EndTime) coverage
    WHERE (r.WasCovered=1 AND coverage.HasCoverage=0) OR (r.WasDisabled=0 AND coverage.IsDisabled=1);
    IF @Apply=0 OR @conflict>0 ROLLBACK TRANSACTION schedule_review;
    IF @conflict=2 THROW 56445,'A committed reservation would lose calendar coverage.',1;
    IF @conflict=1 THROW 56446,'An active proposal would lose calendar coverage.',1;
    SELECT @next;
END;
