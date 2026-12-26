"""SQL-only permission rehearsal. Simulated foundation state is always rolled back."""
from install import p,verify
db=p.connection('Portal')
verify(db)
assert not p.val(db,'select Enabled from sa01.Installation')
p.run(db,'BEGIN TRANSACTION')
try:
    p.run(db,"""declare @now datetime2(3)=dateadd(second,-2,sysutcdatetime());
    update sa01.Installation set Enabled=1;
    update sa01.AccessState set RecoveryReady=1;
    insert sa01.Appointment(AccountId,Duty,StartsUtc) select AccountId,Duty,@now from sa02.Binding;
    declare @x uniqueidentifier=(select AccountId from auth.Account where Alias='SA00005');
    insert sa01.Appointment(AccountId,Duty,StartsUtc,EndsUtc,RevokedUtc) values
        (@x,'REVIEWER',dateadd(day,1,@now),null,null),
        (@x,'REVIEWER',dateadd(day,-2,@now),dateadd(day,-1,@now),null),
        (@x,'REVIEWER',dateadd(day,-4,@now),null,dateadd(day,-3,@now));
    declare @a uniqueidentifier=(select AccountId from sa02.Binding where Alias='SA00000'),@id uniqueidentifier=newid();
    exec sa02.OpenParent @id,@a,1;
    insert sa01.PrivilegedSession values(@id,@a,0,dateadd(second,1,@now),dateadd(minute,5,@now));""")
    actor,s=p.query(db,'select AccountId,SessionId from sa02.Parent')[0]
    emp=p.val(db,'select top 1 EmployeeId from clauth.DirectorDesignation')
    student=p.val(db,'select top 1 StudentId from auth.Account where StudentId is not null')
    p.run(db,"EXECUTE AS USER='sa02_host'")
    for op,q in [('overview',''),('accounts',''),('student',student),('directors',''),('detail',emp),('receipts','')]:
        cur=db.execute('exec sa02.Inventory ?,?,?,?,\'\',\'\',0,20',actor,s,op,q)
        print(op,len(cur.fetchall()))
        if op=='detail':print('terms',len(cur.nextset() and cur.fetchall() or []))
    cur=db.execute("exec sa02.Inventory ?,?,'detail','SA00005','','',0,20",actor,s)
    assert len(cur.fetchall())==1 and cur.nextset()
    assert {row.Status for row in cur.fetchall()}=={'Scheduled','Expired','Revoked'}
    print('PASS historical, expired and scheduled technical terms')
finally:
    db.close()
