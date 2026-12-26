CREATE PROCEDURE clauth.CheckDirectorDashboardService
    @employee varchar(7),
    @day date
AS
BEGIN
    SET NOCOUNT ON;
    -- The existing Director management routes admit only this verified pilot actor.
    IF @employee IS NULL OR @employee COLLATE Latin1_General_100_BIN2 <> 'EMP0307' OR @day IS NULL
    BEGIN
        SELECT CONVERT(bit,0);
        RETURN;
    END;
    SELECT CONVERT(bit,CASE WHEN COUNT_BIG(*)=1 AND
        MAX(CASE WHEN o.OfficeCode='GUIDANCE' AND o.IsActive=1 AND s.EmploymentStatus='ACTIVE'
            THEN 1 ELSE 0 END)=1 THEN 1 ELSE 0 END)
    FROM directory.EmployeeServicePeriod s
    LEFT JOIN directory.Office o ON o.OfficeId=s.OfficeId
    WHERE s.EmployeeId=@employee AND s.EffectiveFrom<=@day
      AND (s.EffectiveTo IS NULL OR s.EffectiveTo>@day);
END;
GO
