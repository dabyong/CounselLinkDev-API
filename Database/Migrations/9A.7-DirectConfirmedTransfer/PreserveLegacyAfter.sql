DECLARE @afterLegacy TABLE(TableName sysname PRIMARY KEY,EvidenceCount bigint NOT NULL,Digest binary(32) NOT NULL);
INSERT @afterLegacy(TableName,EvidenceCount,Digest) VALUES
('ConfirmedTransferProposal',(SELECT COUNT_BIG(*) FROM clauth.ConfirmedTransferProposal),(SELECT HASHBYTES('SHA2_256',COALESCE(CONVERT(nvarchar(max),(SELECT * FROM clauth.ConfirmedTransferProposal ORDER BY ProposalId FOR JSON PATH,INCLUDE_NULL_VALUES)),N'[]')))),
('ConfirmedTransferEvent',(SELECT COUNT_BIG(*) FROM clauth.ConfirmedTransferEvent),(SELECT HASHBYTES('SHA2_256',COALESCE(CONVERT(nvarchar(max),(SELECT * FROM clauth.ConfirmedTransferEvent ORDER BY EventId FOR JSON PATH,INCLUDE_NULL_VALUES)),N'[]')))),
('ConfirmedTransferNotice',(SELECT COUNT_BIG(*) FROM clauth.ConfirmedTransferNotice),(SELECT HASHBYTES('SHA2_256',COALESCE(CONVERT(nvarchar(max),(SELECT * FROM clauth.ConfirmedTransferNotice ORDER BY NoticeId FOR JSON PATH,INCLUDE_NULL_VALUES)),N'[]')))),
('AppointmentOwnerEvent',(SELECT COUNT_BIG(*) FROM clauth.AppointmentOwnerEvent),(SELECT HASHBYTES('SHA2_256',COALESCE(CONVERT(nvarchar(max),(SELECT * FROM clauth.AppointmentOwnerEvent ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES)),N'[]')))),
('AppointmentScopeEvidence',(SELECT COUNT_BIG(*) FROM clauth.AppointmentScopeEvidence),(SELECT HASHBYTES('SHA2_256',COALESCE(CONVERT(nvarchar(max),(SELECT * FROM clauth.AppointmentScopeEvidence ORDER BY AppointmentId FOR JSON PATH,INCLUDE_NULL_VALUES)),N'[]'))));
IF EXISTS(SELECT TableName,EvidenceCount,Digest FROM #REV11LegacyDigest EXCEPT SELECT TableName,EvidenceCount,Digest FROM @afterLegacy)
 OR EXISTS(SELECT TableName,EvidenceCount,Digest FROM @afterLegacy EXCEPT SELECT TableName,EvidenceCount,Digest FROM #REV11LegacyDigest)
 THROW 56539,'Legacy evidence digest changed.',1;
DROP TABLE #REV11LegacyDigest;
