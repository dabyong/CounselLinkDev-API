CREATE TABLE clauth.ScheduleTemplate (
    TemplateId int NOT NULL CONSTRAINT PK_ScheduleTemplate PRIMARY KEY,
    TemplateName varchar(40) NOT NULL CONSTRAINT UQ_ScheduleTemplate_Name UNIQUE
);

CREATE TABLE clauth.ScheduleTemplateRange (
    TemplateId int NOT NULL CONSTRAINT FK_ScheduleTemplateRange_Template REFERENCES clauth.ScheduleTemplate(TemplateId),
    Weekday tinyint NOT NULL CONSTRAINT CK_ScheduleTemplateRange_Weekday CHECK (Weekday BETWEEN 0 AND 6),
    StartTime time(0) NOT NULL,
    EndTime time(0) NOT NULL,
    CONSTRAINT PK_ScheduleTemplateRange PRIMARY KEY (TemplateId,Weekday,StartTime),
    CONSTRAINT CK_ScheduleTemplateRange_Time CHECK (StartTime<EndTime)
);

CREATE TABLE clauth.ScheduleOfficeHours (
    Weekday tinyint NOT NULL CONSTRAINT CK_ScheduleOfficeHours_Weekday CHECK (Weekday BETWEEN 0 AND 4),
    StartTime time(0) NOT NULL,
    EndTime time(0) NOT NULL,
    CONSTRAINT PK_ScheduleOfficeHours PRIMARY KEY (Weekday,StartTime),
    CONSTRAINT CK_ScheduleOfficeHours_Time CHECK (StartTime<EndTime)
);

CREATE TABLE clauth.ScheduleRevision (
    EmployeeId varchar(7) NOT NULL CONSTRAINT PK_ScheduleRevision PRIMARY KEY
        CONSTRAINT FK_ScheduleRevision_Counselor REFERENCES dbo.Counselor(EmployeeID),
    Revision bigint NOT NULL CONSTRAINT CK_ScheduleRevision_Revision CHECK (Revision>0)
);

CREATE TABLE clauth.SchedulePublication (
    EmployeeId varchar(7) NOT NULL CONSTRAINT FK_SchedulePublication_Revision REFERENCES clauth.ScheduleRevision(EmployeeId),
    Revision bigint NOT NULL,
    Kind varchar(12) NOT NULL CONSTRAINT CK_SchedulePublication_Kind CHECK (Kind IN ('weekly','availability','break','leave','closure')),
    EffectiveFrom date NOT NULL,
    EffectiveTo date NOT NULL,
    TemplateId int NULL CONSTRAINT FK_SchedulePublication_Template REFERENCES clauth.ScheduleTemplate(TemplateId),
    WithdrawnByRevision bigint NULL,
    CONSTRAINT PK_SchedulePublication PRIMARY KEY(EmployeeId,Revision),
    CONSTRAINT CK_SchedulePublication_Dates CHECK(EffectiveFrom<EffectiveTo AND
        (Kind='weekly' OR DATEDIFF(day,EffectiveFrom,EffectiveTo)=1)),
    CONSTRAINT CK_SchedulePublication_Template CHECK(TemplateId IS NULL OR Kind='weekly')
);

CREATE TABLE clauth.SchedulePublicationRange (
    EmployeeId varchar(7) NOT NULL,
    Revision bigint NOT NULL,
    Weekday tinyint NOT NULL CONSTRAINT CK_SchedulePublicationRange_Weekday CHECK(Weekday BETWEEN 0 AND 6),
    StartTime time(0) NOT NULL,
    EndTime time(0) NOT NULL,
    CONSTRAINT PK_SchedulePublicationRange PRIMARY KEY (EmployeeId,Revision,Weekday,StartTime),
    CONSTRAINT FK_SchedulePublicationRange FOREIGN KEY(EmployeeId,Revision)
        REFERENCES clauth.SchedulePublication(EmployeeId,Revision),
    CONSTRAINT CK_SchedulePublicationRange_Time CHECK(StartTime<EndTime)
);

CREATE TABLE clauth.SchedulePredecessor (
    ModuleName sysname NOT NULL CONSTRAINT PK_SchedulePredecessor PRIMARY KEY,
    Definition nvarchar(max) NOT NULL,
    DefinitionHash binary(32) NOT NULL
);

INSERT clauth.ScheduleTemplate VALUES(1,'accepted-office-default');

INSERT clauth.ScheduleTemplateRange
SELECT 1,d.Weekday,r.StartTime,r.EndTime
FROM (VALUES(0),(1),(2),(3),(4),(5),(6)) d(Weekday)
CROSS JOIN (VALUES
    ('07:30','08:30'),('08:30','09:30'),('09:30','10:30'),('10:30','11:30'),('11:30','12:30'),
    ('13:00','14:00'),('14:00','15:00'),('15:00','16:00'),('16:00','17:00'),('17:00','17:30'),
    ('16:00','16:30')
) r(StartTime,EndTime)
WHERE (d.Weekday=4 AND r.EndTime<='16:30')
   OR (d.Weekday<>4 AND r.EndTime<>'16:30');

INSERT clauth.ScheduleOfficeHours
SELECT d.Weekday,'07:30','12:30' FROM (VALUES(0),(1),(2),(3),(4)) d(Weekday)
UNION ALL
SELECT d.Weekday,'13:00',CASE WHEN d.Weekday=4 THEN '16:30' ELSE '17:30' END
FROM (VALUES(0),(1),(2),(3),(4)) d(Weekday);
