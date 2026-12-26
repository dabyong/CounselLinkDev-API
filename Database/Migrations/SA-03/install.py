"""Pinned local SQL Express pair. No arbitrary targets."""
import re,sys,types,hashlib
from pathlib import Path
here=Path(__file__).resolve().parent
old=here.parent/'SA-01'
auth=here.parent/'SA-02'
p=types.ModuleType('foundation')
p.__file__=str(old/'pilot.py')
src=(old/'pilot.py').read_text().replace('SA00','SA03').replace("'Mutation':79,'Concurrency':80","'Portal':90,'Login':91")
src=src.replace("schema_name(o.schema_id)<>'sa01'","schema_name(o.schema_id) not in ('sa01','sa02')")
exec(compile(src,p.__file__,'exec'),vars(p))
p.check(p.digest.hex()=='dd8224ba2646c7612d33d4025852c1c8d562ef030ac28490596f5e3275a772a4','foundation')
def bind(script):
    script=script.replace('SA00','SA03').replace('SA02Disposable','SA03Disposable').replace('SA02_','SA03_').replace('SA02-','SA03-')
    for kind in ('Mutation','Concurrency'):script=script.replace(kind,'Portal')
    return re.sub(r'DB_ID\(\)=(79|80|81|82)','DB_ID()=90',script)
p.package[0]=bind(p.package[0].decode()).encode()
p.digest=hashlib.sha256(b'\0'.join(b.replace(b'\r\n',b'\n') for b in p.package)).digest()
columns='\n'.join(line for line in p.package[1].decode().splitlines() if line.startswith('GRANT SELECT'))
sql=bind((auth/'pilot.sql').read_text()).replace('-- READ_COLUMNS',columns.replace('SA01Reader','SA02Reader'))
inventory=(here/'inventory.sql').read_text().replace('-- READ_COLUMNS',columns.replace('SA01Reader','SA03Reader'))
legacy=(here/'legacy.sql').read_text()
fixture=bind((old/'fixture.sql').read_text().split(' INSERT auth.Session')[0]).replace('WHILE @i<13','WHILE @i<7')+"""
 INSERT sa01.AccessState(AccountId) VALUES(@account);
 IF @i<=4 INSERT sa02.Binding VALUES(@account,@id,@duty);
 SET @i+=1;
END;"""
digest=hashlib.sha256(p.digest+''.join((sql,inventory,legacy,fixture)).encode()).digest()
def batches(s):return [x.strip() for x in re.split(r'(?m)^GO\s*$',s.replace('\r','')) if x.strip()]
def verify(db,side=False):
    if side:
        p.check(p.val(db,'select Package from sa03.Switch')==digest,'legacy package')
    else:
        p.installed(db)
        p.check(p.val(db,'select Digest from sa02.Registry')==digest,'package')
        p.check(p.val(db,'select count(*) from sa02.Binding')==5,'binding')
        sig=p.query(db,"""select object_name(major_id),c.name from sys.crypt_properties p join sys.certificates c
             on p.thumbprint=c.thumbprint where p.class=1 and object_schema_name(major_id)='sa02' and c.pvt_key_encryption_type='NA'""")
        p.check(sorted(sig)==sorted([[k,'SA02Local'] for k in ('ReadPilot','OpenParent','CloseParent')]+[['Inventory','SA03Read']]),'signatures')
    for script in ([legacy] if side else [sql,inventory]):
        for part in batches(script):
            obj=re.match(r'CREATE (?:PROCEDURE|VIEW) (sa0[23]\.\w+)',part)
            if obj:p.check(p.val(db,'select object_definition(object_id(?))',obj[1]).strip().replace('\r','')==part,obj[1])
def deploy(db,side,dry):
    if not side:p.verify(db)
    else:
        p.check(p.val(db,'select count(*) from clauth.SchemaMigration')==9,'legacy ledger')
        p.run(db,"""DECLARE @digest binary(32),@rows bigint;
             EXEC ops.GetFixtureDigest @digest OUTPUT,@rows OUTPUT;
             IF @rows<>647 OR @digest IS NULL OR @digest<>0x95EB2B2A261CCD9A2CD50884929DD532AA2FB6EC9E42A26040801EA3D70CE927
             THROW 58305,'Legacy fixture',1;""")
    p.run(db,'BEGIN TRANSACTION')
    try:
        for script in ([legacy] if side else [b.decode() for b in p.package]+[sql,inventory]):
            for part in batches(script):p.run(db,part)
        if side:p.run(db,'insert sa03.Switch values(1,0,?)',digest)
        else:
            p.run(db,'insert sa01.Installation(Id,PackageHash) values(1,?)',p.digest)
            p.run(db,fixture)
            p.run(db,"insert sa02.Registry values(1,'{}',?)",digest)
        verify(db,side)
        p.run(db,'ROLLBACK' if dry else 'COMMIT')
    except Exception:
        p.run(db,'IF @@TRANCOUNT>0 ROLLBACK')
        raise
if __name__=='__main__':
    for name in ['Portal','Login']:
        side=name=='Login'
        db=p.connection(name)
        try:
            if sys.argv[1]=='install':deploy(db,side,True)
            if sys.argv[1]=='verify':verify(db,side)
        finally:db.close()
    if sys.argv[1]=='install':
        for name in ['Portal','Login']:
            db=p.connection(name)
            try:deploy(db,name=='Login',False)
            finally:db.close()
    print('PASS',digest.hex())
