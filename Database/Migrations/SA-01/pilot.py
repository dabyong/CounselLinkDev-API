"""Local pilot only. Never point this tool at a running service or a user database."""
from pathlib import Path
import json,os,re,sys,hashlib,pyodbc
base=Path(__file__).resolve().parent
baseline=base.parents[4]/'SA-00'/'catalog.json'
pin=json.loads(baseline.read_text())
package=[(base/f).read_bytes() for f in ('foundation.sql','permissions.sql')]
digest=hashlib.sha256(b'\0'.join(b.replace(b'\r\n',b'\n') for b in package)).digest()
def check(condition,why):
    if not condition:raise RuntimeError(why)
def query(db,q,*args):return [list(row) for row in db.execute(q,*args)]
def val(db,q,*args):return query(db,q,*args)[0][0]
def run(db,s,*params):
    cursor=db.execute(s,*params)
    while cursor.nextset():pass
def connection(kind):
    number={'Mutation':79,'Concurrency':80}[kind]
    name='CounselLink_SA00_'+kind
    db=pyodbc.connect('DRIVER={ODBC Driver 18 for SQL Server};SERVER=lpc:'+os.environ['COMPUTERNAME']+
      r'\SQLEXPRESS;DATABASE='+name+';Trusted_Connection=yes;Encrypt=optional;Connection Timeout=5',autocommit=True)
    run(db,'SET NOCOUNT ON;SET XACT_ABORT ON;SET QUOTED_IDENTIFIER ON;SET ANSI_NULLS ON;SET ARITHABORT ON;')
    check(val(db,"""SELECT COUNT(*) FROM sys.extended_properties WHERE class=0 AND name='CounselLink.SA00Disposable'
     AND CONVERT(varchar(64),value)=? AND DB_ID()=? AND DB_NAME()=? AND CONNECTIONPROPERTY('net_transport')='Shared memory'
     AND @@SERVICENAME='SQLEXPRESS' AND SERVERPROPERTY('MachineName')=? AND CONVERT(varchar(30),SERVERPROPERTY('ProductVersion'))='15.0.2000.5'
     AND EXISTS(SELECT 1 FROM sys.databases WHERE database_id=DB_ID() AND compatibility_level=150 AND is_trustworthy_on=0
      AND is_db_chaining_on=0 AND collation_name='SQL_Latin1_General_CP1_CI_AS')""",
     'SA00-'+kind+'-ISOLATED',number,name,os.environ['COMPUTERNAME'])==1,'wrong target')
    return db
def verify(db):
    check(dict(query(db,"select VersionKey,convert(varchar(64),ScriptSha256,2) from clauth.SchemaMigration"))==pin['receipts'],'ledger drift')
    check(dict(query(db,"select schema_name(o.schema_id)+'.'+o.name,convert(varchar(64),hashbytes('SHA2_256',m.definition),2) from sys.objects o join sys.sql_modules m on m.object_id=o.object_id where o.schema_id in (schema_id('clauth'),schema_id('auth'))"))==pin['module_sha256'],'module drift')
    check(query(db,"select schema_name(o.schema_id)+'.'+o.name,c.name,c.pvt_key_encryption_type_desc from sys.crypt_properties p join sys.certificates c on c.thumbprint=p.thumbprint join sys.objects o on p.major_id=o.object_id where p.class=1 and schema_name(o.schema_id)<>'sa01' order by 1,2")==pin['signatures'],'signature drift')
    check(query(db,"select u.name,r.name from sys.database_role_members m join sys.database_principals r on m.role_principal_id=r.principal_id join sys.database_principals u on m.member_principal_id=u.principal_id where u.name in ('cl_r4b_counseling','cl_r4b_erp') order by 1,2")==pin['roles'],'role drift')
def installed(db):
    verify(db)
    check(val(db,'select PackageHash from sa01.Installation where Id=1')==digest,'unknown package')
    check(val(db,"select count(*) from sys.crypt_properties p join sys.certificates c on c.thumbprint=p.thumbprint where p.class=1 and p.major_id=object_id('sa01.Command') and c.name='SA01Read' and c.pvt_key_encryption_type='NA'")==1,'signature')
    expected_columns={(obj.replace('[','').replace(']',''),col) for obj,cols in
        re.findall(r'GRANT SELECT ON ([\w.\[\]]+)\(([^)]+)\) TO SA01Reader',package[1].decode())
        for col in cols.split(',')}
    permissions=query(db,"""select object_schema_name(major_id)+'.'+object_name(major_id),col_name(major_id,minor_id),
        permission_name,state from sys.database_permissions where grantee_principal_id=user_id('SA01Reader')""")
    check(len(expected_columns)==30 and {tuple(p) for p in permissions}==
          {(obj,col,'SELECT','G') for obj,col in expected_columns},'signer permissions')
    check(query(db,"""select user_name(grantee_principal_id),object_name(major_id),permission_name,state
        from sys.database_permissions where class=1 and object_schema_name(major_id)='sa01'""")
        ==[['cl_r4b_erp','Command','EXECUTE','G']],'runtime permissions')
    for part in re.split(r'(?m)^GO\s*$',package[0].decode().replace('\r','')):
        found=re.search(r'(?m)^CREATE (?:FUNCTION|PROCEDURE|TRIGGER) (sa01\.\w+)',part)
        if not found:continue
        obj=found[1]
        expected=part.strip()
        actual=val(db,"select object_definition(object_id(?))",obj)
        check(actual.strip().replace('\r','')==expected.replace('\r',''),'definition '+obj)
def deploy(db,mode):
    verify(db)
    run(db,'BEGIN TRANSACTION')
    try:
        for script in package:
            for batch in re.split(r'(?m)^GO\s*$',script.decode().replace('\r','')):
                run(db,batch)
        run(db,'insert sa01.Installation(Id,PackageHash) values(1,?)',digest)
        installed(db)
        if mode=='dry':run(db,(base/'fixture.sql').read_text())
        run(db,'COMMIT' if mode=='install' else 'ROLLBACK')
    except Exception:
        run(db,'IF @@TRANCOUNT>0 ROLLBACK')
        raise
def rollback(db,mode):
    installed(db)
    run(db,'BEGIN TRANSACTION')
    try:
        run(db,(base/'rollback.sql').read_text())
        check(val(db,"select schema_id('sa01')") is None,'schema retained')
        verify(db)
        run(db,'COMMIT' if mode=='rollback-unused' else 'ROLLBACK')
    except Exception:
        run(db,'IF @@TRANCOUNT>0 ROLLBACK')
        raise
if __name__=='__main__':
    kind,mode=sys.argv[1:]
    check(mode in ('dry','install','verify','rollback-unused','rehearse-rollback'),'mode')
    db=connection(kind)
    try:
        if mode=='verify':installed(db)
        elif mode in ('rollback-unused','rehearse-rollback'):rollback(db,mode)
        else:deploy(db,mode)
        print('PASS',kind,mode,digest.hex())
    finally:db.close()
