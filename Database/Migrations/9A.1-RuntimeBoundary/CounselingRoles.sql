CREATE ROLE [cl9a_counseling_runtime] AUTHORIZATION dbo;
CREATE ROLE [cl9a_security_operator] AUTHORIZATION dbo;
CREATE ROLE [cl9a_migration] AUTHORIZATION dbo;
CREATE ROLE [cl9a_maintenance] AUTHORIZATION dbo;
GRANT EXECUTE ON OBJECT::clauth.RecordAssignedAppointmentScope TO [cl9a_counseling_runtime];
GRANT EXECUTE ON OBJECT::clauth.OpenStudentIntake TO [cl9a_counseling_runtime];
GRANT EXECUTE ON OBJECT::clauth.SetRequestedAppointmentOwner TO [cl9a_counseling_runtime];
GRANT SELECT ON OBJECT::clauth.SchemaMigration TO [cl9a_counseling_runtime];
