"""Rollback rehearsal followed by two competing transactions on a fresh fictional pair."""
import pyodbc
pyodbc.pooling=False
from install import p,verify
from concurrent.futures import ThreadPoolExecutor
from threading import Barrier
for name in ['Portal','Login']:
    db=p.connection(name)
    try:
        verify(db,name=='Login')
        assert not p.val(db,'select Enabled from '+('sa01.Installation' if name=='Portal' else 'sa03.Switch'))
        if name=='Portal':
            assert not p.val(db,'select count(*) from sa02.Alert')
            account=p.val(db,"select AccountId from auth.Account where EmployeeId='SA00005'")
            revision=p.val(db,'select Revision from sa01.AccessState where AccountId=?',account)
            p.run(db,"""BEGIN TRANSACTION;
              EXECUTE AS USER='sa02_host';
              DECLARE @a uniqueidentifier=?,@id uniqueidentifier=NEWID(),@request uniqueidentifier=NEWID();
              EXEC sa02.Policy @a;
              EXEC sa04.Mirror @a,@id,1;
              EXEC sa04.Snapshot 'SA00005';
              EXEC sa04.Cutoff @request,@a,'SA00005',@id;
              EXEC sa04.Cutoff @request,@a,'SA00005',@id;
              ROLLBACK;""",account)
    finally:db.close()
print('PASS transactional mirror, policy, snapshot, selected cutoff and receipt replay rolled back')
barrier=Barrier(2,timeout=30)
def compete(index):
    conn=p.connection('Portal')
    try:
        barrier.wait()
        p.run(conn,"""BEGIN TRANSACTION; EXECUTE AS USER='sa02_host';
            DECLARE @a uniqueidentifier=?,@prior bigint=?;
            EXEC sa02.Advance @a,@prior,0;
            REVERT; COMMIT;""",account,revision)
        return True
    except Exception as e:
        if '58413' not in str(e):raise
        return False
    finally:conn.close()
with ThreadPoolExecutor(2) as pool:
    assert sorted(pool.map(compete,range(2)))==[False,True]
db=p.connection('Portal')
assert p.val(db,'select Revision from sa01.AccessState where AccountId=?',account)==revision+1
db.close()
print('PASS same-version race, one commit and one stale refusal')
