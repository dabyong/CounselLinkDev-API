-- The zero-awaiting guard runs while holding the exclusive scope transaction.
-- Legacy evidence and signed modules are retained, but no serving role can call consent procedures.
REVOKE EXECUTE ON clauth.CreateConfirmedTransfer FROM cl9a_counseling_runtime;
REVOKE EXECUTE ON clauth.DecideConfirmedTransfer FROM cl9a_counseling_runtime;
REVOKE EXECUTE ON clauth.ReadConfirmedTransfers FROM cl9a_counseling_runtime;
REVOKE EXECUTE ON clauth.ReadConfirmedTransferNotices FROM cl9a_counseling_runtime;
REVOKE EXECUTE ON clauth.ReadConfirmedTransferReconcile FROM cl9a_counseling_runtime;
GRANT EXECUTE ON clauth.ExecuteDirectConfirmedTransfer TO cl9a_counseling_runtime;
GRANT EXECUTE ON clauth.ReadDirectConfirmedTransfers TO cl9a_counseling_runtime;
GRANT EXECUTE ON clauth.ReadDirectConfirmedTransferNotices TO cl9a_counseling_runtime;
