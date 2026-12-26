:ON ERROR EXIT
:r .\Variables.sql
:r .\Guard.sql
:r .\Predecessor.sql
SET NOCOUNT ON;
SELECT State,COUNT_BIG(*) ProposalCount FROM clauth.ConfirmedTransferProposal GROUP BY State ORDER BY State;
SELECT COUNT_BIG(*) LegacyEvents FROM clauth.ConfirmedTransferEvent;
SELECT COUNT_BIG(*) LegacyNotices FROM clauth.ConfirmedTransferNotice;
-- Fictional guarded catalog only: inventory, not a closure command. No identities or clinical text.
SELECT ProposalId,AppointmentId,State,AppointmentDate,StartTime,EndTime,ExpiresUtc,
       CONVERT(bit,CASE WHEN ExpiresUtc>SYSUTCDATETIME() THEN 1 ELSE 0 END) EffectiveHold
FROM clauth.ConfirmedTransferProposal WHERE State IN ('AwaitingCounselor','AwaitingStudent') ORDER BY AppointmentId,ProposalId;
