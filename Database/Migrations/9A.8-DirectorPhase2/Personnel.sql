CREATE TABLE clauth.DirectorResponsibilityName
(
    ResponsibilityId bigint NOT NULL CONSTRAINT PK_CLDirectorResponsibilityName PRIMARY KEY
        REFERENCES clauth.ResponsibilityPeriod(Id),
    DisplayName nvarchar(250) NOT NULL,
    RecordedUtc datetime2(7) NOT NULL
);
GO

CREATE PROCEDURE clauth.SearchDirectorEmployees
    @Account uniqueidentifier,@Year int,@Department varchar(10),@Day date,@Query nvarchar(50)
AS
BEGIN
    SET NOCOUNT ON;
    IF @Query IS NULL OR LEN(@Query)<2 OR EXISTS
    (
        SELECT capability FROM (VALUES ('director_assignment_write'),('director_eligibility_write')) needed(capability)
        EXCEPT
        SELECT g.Capability FROM clauth.PermissionGrant g
        JOIN clauth.DirectorGrantExpiry x ON x.GrantId=g.GrantId
        WHERE g.AccountId=@Account AND g.SchoolYearStart=@Year AND g.DepartmentCode=@Department
          AND g.GrantedUtc<=SYSUTCDATETIME() AND g.RevokedUtc IS NULL AND x.ExpiresUtc>SYSUTCDATETIME()
    ) THROW 56602,'Directory search requires scoped appointment and assignment authority.',1;

    SELECT TOP (25) e.EmployeeID, names.DisplayName,
        CONVERT(bit,CASE WHEN service.Total=1 AND service.ActiveGuidance=1 AND e.EmployeeID<>'EMP0307' THEN 1 ELSE 0 END) AS Eligible,
        CASE WHEN e.EmployeeID='EMP0307' THEN 'director_cannot_be_appointed'
             WHEN service.Total<>1 OR service.ActiveGuidance<>1 THEN 'guidance_service_required' END AS Ineligibility
    FROM directory.Employee e
    JOIN directory.Person p ON p.PersonID=e.PersonID
    CROSS APPLY (SELECT CONCAT_WS(N' ',p.FirstName,p.MiddleName,p.LastName,p.SuffixName) AS DisplayName) names
    CROSS APPLY
    (
        SELECT COUNT(*) Total, COUNT(CASE WHEN s.EmploymentStatus='ACTIVE' AND o.OfficeCode='GUIDANCE' AND o.IsActive=1 THEN 1 END) ActiveGuidance
        FROM directory.EmployeeServicePeriod s JOIN directory.Office o ON o.OfficeID=s.OfficeID
        WHERE s.EmployeeID=e.EmployeeID AND s.EffectiveFrom<=@Day AND (s.EffectiveTo IS NULL OR s.EffectiveTo>@Day)
    ) service
    WHERE CHARINDEX(@Query,e.EmployeeID COLLATE Latin1_General_100_CI_AI)>0
       OR CHARINDEX(@Query,names.DisplayName COLLATE Latin1_General_100_CI_AI)>0
    ORDER BY CASE WHEN e.EmployeeID COLLATE Latin1_General_100_CI_AI=@Query THEN 0 ELSE 1 END, names.DisplayName,e.EmployeeID;
END;
GO

CREATE PROCEDURE clauth.SetDirectorPersonnel
    @Account uniqueidentifier,@Employee varchar(7),@Year int,@Department varchar(10),@TargetDepartment varchar(10),
    @Program varchar(10),@Grade int,@From date,@Until date,@Day date,@Id bigint,@Version varchar(16),@Apply bit
AS
BEGIN
    SET NOCOUNT ON;
    DECLARE @lock nvarchar(32)=APPLOCK_MODE('public','CounselLink.Director.EffectiveScope','Transaction');
    IF @@TRANCOUNT=0 OR XACT_STATE()<>1 OR @lock NOT IN ('Exclusive','Shared') OR (@Apply=1 AND @lock<>'Exclusive')
        THROW 56481,'Required scope lock unavailable.',1;
    DECLARE @Start date=DATEFROMPARTS(@Year,8,1),@Destination varchar(10)=COALESCE(@TargetDepartment,@Department);
    IF @From<@Day OR @From<@Start OR @Until<=@From OR @Until>DATEADD(year,1,@Start)
        THROW 56606,'Invalid assignment interval.',1;
    IF EXISTS
    (
        SELECT capability,department FROM
        (
            SELECT 'director_assignment_write' capability,@Department department UNION
            SELECT 'director_assignment_write',@Destination UNION
            SELECT 'director_eligibility_write',@Department WHERE @Id IS NULL
        ) needed
        EXCEPT
        SELECT g.Capability,g.DepartmentCode FROM clauth.PermissionGrant g WITH(HOLDLOCK)
        JOIN clauth.DirectorGrantExpiry x WITH(HOLDLOCK) ON x.GrantId=g.GrantId
        WHERE g.AccountId=@Account AND g.SchoolYearStart=@Year
          AND g.GrantedUtc<=SYSUTCDATETIME() AND g.RevokedUtc IS NULL AND x.ExpiresUtc>SYSUTCDATETIME()
    ) THROW 56602,'Assignment authority changed.',1;

    IF EXISTS
    (
        SELECT day FROM (VALUES (@Day),(@From)) dates(day)
        WHERE 1<>(SELECT COUNT(*) FROM directory.EmployeeServicePeriod s WITH(HOLDLOCK)
            WHERE s.EmployeeID=@Employee COLLATE Latin1_General_100_BIN2 AND s.EffectiveFrom<=dates.day
              AND (s.EffectiveTo IS NULL OR s.EffectiveTo>dates.day))
    ) OR NOT EXISTS
    (
        SELECT 1 FROM directory.EmployeeServicePeriod s WITH(HOLDLOCK)
        JOIN directory.Office o WITH(HOLDLOCK) ON o.OfficeID=s.OfficeID
        WHERE s.EmployeeID=@Employee COLLATE Latin1_General_100_BIN2 AND s.EffectiveFrom<=@Day
          AND (s.EffectiveTo IS NULL OR s.EffectiveTo>=@Until) AND s.EmploymentStatus='ACTIVE'
          AND o.OfficeCode='GUIDANCE' AND o.IsActive=1
    ) OR @Employee='EMP0307' THROW 56603,'Verified active Guidance service is required for the assignment period.',1;

    IF @Id IS NOT NULL AND NOT EXISTS
    (
        SELECT 1 FROM clauth.ResponsibilityPeriod WITH(UPDLOCK,HOLDLOCK)
        WHERE Id=@Id AND EmployeeId=@Employee AND Department=@Department AND SchoolYear=@Start
          AND (Program=@Program OR (Program IS NULL AND @Program IS NULL))
          AND (Grade=@Grade OR (Grade IS NULL AND @Grade IS NULL))
          AND EffectiveFrom<=@From AND EffectiveTo>@From AND Version=TRY_CONVERT(binary(8),@Version,2)
    ) THROW 56607,'The responsibility version changed.',1;

    IF EXISTS
    (
        SELECT 1 FROM clauth.ResponsibilityPeriod WITH(HOLDLOCK)
        WHERE SchoolYear=@Start AND Department=@Destination AND (@Id IS NULL OR Id<>@Id)
          AND (Program=@Program OR (Program IS NULL AND @Program IS NULL))
          AND (Grade=@Grade OR (Grade IS NULL AND @Grade IS NULL))
          AND EffectiveFrom<@Until AND EffectiveTo>@From AND EffectiveFrom<EffectiveTo
    ) THROW 56605,'A primary responsibility already covers this scope and period.',1;

    DECLARE @Active bit=0;
    IF EXISTS
    (
        SELECT 1 FROM clauth.EligibilityPeriod WITH(HOLDLOCK)
        WHERE EmployeeId=@Employee AND State='ACTIVE' AND EffectiveFrom<=@From AND (EffectiveTo IS NULL OR EffectiveTo>=@Until)
    ) SET @Active=1;
    IF @Active=0 AND (@Id IS NOT NULL OR EXISTS
    (
        SELECT 1 FROM clauth.EligibilityPeriod WITH(HOLDLOCK)
        WHERE EmployeeId=@Employee AND (EffectiveTo IS NULL OR EffectiveTo>@From)
    )) THROW 56604,'Review the existing eligibility period before assigning this counselor.',1;

    DECLARE @First nvarchar(250),@Last nvarchar(250),@Middle nvarchar(250),@Name nvarchar(250);
    SELECT @First=p.FirstName,@Last=p.LastName,@Middle=p.MiddleName,
        @Name=CONCAT_WS(N' ',p.FirstName,p.MiddleName,p.LastName,p.SuffixName)
    FROM directory.Employee e WITH(HOLDLOCK) JOIN directory.Person p WITH(HOLDLOCK) ON p.PersonID=e.PersonID
    WHERE e.EmployeeID=@Employee COLLATE Latin1_General_100_BIN2;
    IF @Name IS NULL THROW 56608,'The authoritative employee name is unavailable.',1;

    IF @Apply=0 RETURN;
    IF NOT EXISTS (SELECT 1 FROM dbo.Counselor WITH(UPDLOCK,HOLDLOCK) WHERE EmployeeID=@Employee)
    BEGIN
        IF DATALENGTH(CONVERT(varchar(250),@First))>50 OR DATALENGTH(CONVERT(varchar(250),@Last))>50
           OR DATALENGTH(CONVERT(varchar(250),@Middle))>50
           OR CONVERT(nvarchar(250),CONVERT(varchar(250),@First)) COLLATE Latin1_General_100_BIN2<>@First
           OR CONVERT(nvarchar(250),CONVERT(varchar(250),@Last)) COLLATE Latin1_General_100_BIN2<>@Last
           OR CONVERT(nvarchar(250),CONVERT(varchar(250),@Middle)) COLLATE Latin1_General_100_BIN2<>@Middle
            THROW 56608,'The name cannot be stored without loss in the counselor master.',1;
        INSERT dbo.Counselor(EmployeeID,FirstName,LastName,MiddleName) VALUES(@Employee,@First,@Last,@Middle);
    END;
    IF @Active=0
        INSERT clauth.EligibilityPeriod(EmployeeId,EffectiveFrom,State,Provenance)
            VALUES(@Employee,@From,'ACTIVE','Director appointment from verified ERP Guidance service');
    IF @Id IS NOT NULL UPDATE clauth.ResponsibilityPeriod SET EffectiveTo=@From WHERE Id=@Id;
    DECLARE @created TABLE (Id bigint NOT NULL);
    INSERT clauth.ResponsibilityPeriod(EmployeeId,Department,Program,Grade,SchoolYear,EffectiveFrom,EffectiveTo,PredecessorId,Provenance)
        OUTPUT inserted.Id INTO @created
        VALUES(@Employee,@Destination,@Program,@Grade,@Start,@From,@Until,@Id,'Strongly authenticated Director transition');
    INSERT clauth.DirectorResponsibilityName(ResponsibilityId,DisplayName,RecordedUtc)
        SELECT Id,@Name,SYSUTCDATETIME() FROM @created;
    SELECT Id FROM @created;
END;
GO
