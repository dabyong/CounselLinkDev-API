"""Rebind the accepted SA-01 checks only to these two new, marked local copies."""
from pathlib import Path
import hashlib, re, sys, types
here=Path(__file__).resolve().parent
old=here.parent/'SA-01'
p=types.ModuleType('foundation')
p.__file__=str(old/'pilot.py')
source=(old/'pilot.py').read_text().replace('SA00','SA02').replace("'Mutation':79,'Concurrency':80","'Mutation':81,'Concurrency':82")
source=source.replace("schema_name(o.schema_id)<>'sa01'","schema_name(o.schema_id) not in ('sa01','sa02')")
acceptance=sys.argv[1:2]==['Acceptance']
if acceptance:source=source.replace("'Mutation':81,'Concurrency':82","'Acceptance':83")
exec(compile(source,p.__file__,'exec'),vars(p))
p.check(p.digest.hex()=='dd8224ba2646c7612d33d4025852c1c8d562ef030ac28490596f5e3275a772a4','foundation mismatch')
def bind(s):
    s=s.replace('SA00','SA02').replace('DB_ID()=79','DB_ID()=81').replace('DB_ID()=80','DB_ID()=82')
    if acceptance:
        s=s.replace('Mutation','Acceptance').replace('DB_ID()=81','DB_ID()=83')
        s=s.replace('Concurrency','Acceptance').replace('DB_ID()=82','DB_ID()=83')
    return s
p.package[0]=bind(p.package[0].decode()).encode()
p.digest=hashlib.sha256(b'\0'.join(b.replace(b'\r\n',b'\n') for b in p.package)).digest()
columns='\n'.join(line.replace('SA01Reader','SA02Reader') for line in p.package[1].decode().splitlines() if line.startswith('GRANT SELECT'))
sql=(here/'pilot.sql').read_text().replace('-- READ_COLUMNS',columns)
if acceptance:sql=bind(sql)
fixture=bind((old/'fixture.sql').read_text().split(' INSERT auth.Session')[0]).replace('WHILE @i<13','WHILE @i<7')+"""
 INSERT sa01.AccessState(AccountId) VALUES(@account);
 IF @i<=4 INSERT sa02.Binding VALUES(@account,@id,@duty);
 SET @i+=1;
END;"""
digest=hashlib.sha256(p.digest+sql.encode()+fixture.encode()).digest()
def verify(db):
    p.installed(db)
    p.check(p.val(db,'select Digest from sa02.Registry')==digest,'package')
    for part in re.split(r'(?m)^GO\s*$',sql):
        obj=re.search(r'^CREATE (?:PROCEDURE|VIEW) (sa02\.\w+)',part.strip())
        if obj:
            p.check(p.val(db,'select object_definition(object_id(?))',obj[1]).strip().replace('\r','')==part.strip(),obj[1])
    p.check({r[0] for r in p.query(db,"""select object_name(major_id) from sys.crypt_properties p join sys.certificates c
      on p.thumbprint=c.thumbprint where p.class=1 and c.name='SA02Local' and c.pvt_key_encryption_type='NA'""")}
      =={'ReadPilot','OpenParent','CloseParent'},'signature')
    p.check(p.val(db,'select count(*) from sa02.Binding')==5,'binding')
def install(db,dry):
    p.verify(db)
    p.run(db,'BEGIN TRANSACTION')
    try:
        for script in [b.decode().replace('\r','') for b in p.package]+[sql]:
            for batch in re.split(r'(?m)^GO\s*$',script):
                if batch.strip():p.run(db,batch)
        p.run(db,'insert sa01.Installation(Id,PackageHash) values(1,?)',p.digest)
        p.run(db,fixture)
        p.run(db,"insert sa02.Registry values(1,'{}',?)",digest)
        verify(db)
        p.run(db,'ROLLBACK' if dry else 'COMMIT')
    except Exception:
        p.run(db,'IF @@TRANCOUNT>0 ROLLBACK')
        raise
if __name__=='__main__':
    for kind in (('Acceptance',) if acceptance else ('Mutation','Concurrency')):
        db=p.connection(kind)
        try:
            if sys.argv[-1]=='install':
                install(db,True)
                install(db,False)
            verify(db)
            print('PASS',kind,digest.hex(),p.val(db,'select Enabled from sa01.Installation'))
        finally:db.close()
