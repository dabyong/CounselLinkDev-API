# 015 · Director report and Active Cases reads

Apply after exact receipts 012, 013 and 014 on `CounselLink_DirectorPhase26_Final` only.
Restore a separate disposable copy and mark it with `CounselLink.DirectorPhase26Disposable`
set to `DIRECTOR-PHASE26-014`. The original disposable markers must also be present.
Run `Apply.sql` and `Verify.sql` from this directory in sqlcmd with error exit enabled.

The package changes two procedures. The report counts appointments at appointment grain.
A concern filter matches appointments by category and the breakdown retains every category of
matching attended appointments. Active Cases returns the stored appointment reason and ordered
concern labels with one row per Confirmed appointment. It fetches one extra row for a reliable
next cursor. The scope and transfer checks are unchanged.

Altering a signed module removes its signature. The two changed procedures are signed with a
new certificate with twelve named ERP column grants and no retained private key. The three other
014 signatures and the original signer and receipts remain. The protected API startup pins 015.

Package SHA-256 `E3E2AE7DB3FDABF7A709B31814DE58F403DEE01C99F12B2E4B22D75CBC5CB08B` covers LF-normalized UTF-8 bytes, each preceded by ASCII filename and NUL.
Hash in this order: Apply.sql, Preflight.sql, VerifyPredecessor.sql, Reporting.sql, ActiveCases.sql,
Sign.sql, VerifyState.sql, Verify.sql. File `Variables.sql` stores the pin.

The migration transaction rolls back on failure. After a committed application, resume the
pre-015 application with its original database binding or restore a pre-015 backup to another
disposable catalog. Retain the 015 catalog and evidence. A binary-only downgrade on the
015 catalog fails the receipt guard. Do not replay 013 or 014.
