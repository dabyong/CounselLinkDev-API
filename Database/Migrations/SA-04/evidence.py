"""Read-only retention gate. There is deliberately no drop/overwrite operation."""
from install import p,verify
def retention():
    for side in ('Portal','Login'):
        db=p.connection(side)
        try:
            verify(db,side=='Login')
            switch='sa01.Installation' if side=='Portal' else 'sa03.Switch'
            p.check(p.val(db,'select Enabled from '+switch)==0,'enabled')
            tables=['sa04.Applied']+(['sa02.Alert','sa02.AccessEvent','sa02.LoginLink','sa02.ReadAudit']
                                   if side=='Portal' else ['sa03.Parent'])
            counts={table:p.val(db,'select count_big(*) from '+table) for table in tables}
            print(side,'disabled',counts)
            if any(counts.values()):print('REFUSE rollback of used copy. Preserve evidence.')
            if side=='Portal':
                for row in p.query(db,"select ActionCode,Outcome,count(*) from sa02.AccessEvent group by ActionCode,Outcome order by ActionCode,Outcome"):
                    print(*row)
                p.check(not p.val(db,"""select count(*) from (select RequestId from sa02.AccessEvent
                    where Outcome='Completed' group by RequestId having count(*)>1) x"""),'duplicate completions')
            receipts={str(r[0]) for r in p.query(db,"select RequestId from sa04.Applied")}
            if side=='Portal':
                completed={str(r[0]) for r in p.query(db,"select RequestId from sa02.AccessEvent where Outcome='Completed'")}
                p.check(completed and completed<=receipts,'local confirmation')
                p.check(not p.val(db,"""select count(*) from sa02.AccessEvent where Outcome='Review requested'
                         and (DueUtc is null or abs(datediff(second,AtUtc,DueUtc)-86400)>30)"""),'review deadlines')
                p.check(not p.val(db,"select count(*) from sa01.AccessState where Held=1"),'unresolved hold')
                p.check(p.val(db,"select count(*) from sa02.AccessEvent where Outcome='Referred' and Recipient='ERP support'")==1,'referral queue')
            else:
                p.check(receipts==completed,'paired confirmations')
                print('PASS matching completed requests across both stores',len(completed))
        finally:db.close()
if __name__=='__main__':retention()
