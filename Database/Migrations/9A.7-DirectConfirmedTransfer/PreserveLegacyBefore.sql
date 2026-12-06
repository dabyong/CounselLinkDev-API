-- Captured under the migration's exclusive scope lock; no row content is emitted.
CREATE TABLE #REV11LegacyDigest(TableName sysname PRIMARY KEY,EvidenceCount bigint NOT NULL,Digest binary(32) NOT NULL);
INSERT #REV11LegacyDigest(TableName,EvidenceCount,Digest) VALUES
('ConfirmedTransferProposal',(SELECT COUNT_BIG(*) FROM clauth.ConfirmedTransferProposal),(SELECT HASHBYTES('SHA2_256',COALESCE(CONVERT(nvarchar(max),(SELECT * FROM clauth.ConfirmedTransferProposal ORDER BY ProposalId FOR JSON PATH,INCLUDE_NULL_VALUES)),N'[]')))),
('ConfirmedTransferEvent',(SELECT COUNT_BIG(*) FROM clauth.ConfirmedTransferEvent),(SELECT HASHBYTES('SHA2_256',COALESCE(CONVERT(nvarchar(max),(SELECT * FROM clauth.ConfirmedTransferEvent ORDER BY EventId FOR JSON PATH,INCLUDE_NULL_VALUES)),N'[]')))),
('ConfirmedTransferNotice',(SELECT COUNT_BIG(*) FROM clauth.ConfirmedTransferNotice),(SELECT HASHBYTES('SHA2_256',COALESCE(CONVERT(nvarchar(max),(SELECT * FROM clauth.ConfirmedTransferNotice ORDER BY NoticeId FOR JSON PATH,INCLUDE_NULL_VALUES)),N'[]')))),
('AppointmentOwnerEvent',(SELECT COUNT_BIG(*) FROM clauth.AppointmentOwnerEvent),(SELECT HASHBYTES('SHA2_256',COALESCE(CONVERT(nvarchar(max),(SELECT * FROM clauth.AppointmentOwnerEvent ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES)),N'[]')))),
('AppointmentScopeEvidence',(SELECT COUNT_BIG(*) FROM clauth.AppointmentScopeEvidence),(SELECT HASHBYTES('SHA2_256',COALESCE(CONVERT(nvarchar(max),(SELECT * FROM clauth.AppointmentScopeEvidence ORDER BY AppointmentId FOR JSON PATH,INCLUDE_NULL_VALUES)),N'[]'))));
