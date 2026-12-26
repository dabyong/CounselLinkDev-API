:ON ERROR EXIT
:r .\Variables.sql
:r .\Predecessor.sql
:r .\VerifyState.sql
SELECT 'PASS' AS Result,'016 signed eligibility and preserved predecessor boundary' AS Verification;
