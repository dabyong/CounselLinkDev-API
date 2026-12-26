"""Build only the reconciled protected ERP sources plus the SA01 authority contract."""
from pathlib import Path
import hashlib,json,subprocess,tempfile,shutil,os
m=Path(__file__).resolve().parent
local=m.parents[4]
source=local/'DirectorPhase2/Dashboard4900/DirectorPassword/authority'
inputs=json.loads((local/'SA-00/build-inputs.json').read_text())['authority']['inputs']
with tempfile.TemporaryDirectory(prefix='SA01-Authority-') as temp:
    folder=Path(temp)
    for file,fingerprint in inputs.items():
        path=source/file
        if hashlib.sha256(path.read_bytes()).hexdigest().upper()!=fingerprint:raise ValueError('baseline mismatch')
        (folder/file).parent.mkdir(parents=True,exist_ok=True)
        shutil.copyfile(path,folder/file)
    shutil.copyfile(m.parents[2]/'implementation/CL-ERP-API/Auth/SuperadminFoundation.cs',
                    folder/'CL-ERP-API/Auth/SuperadminFoundation.cs')
    subprocess.run(['dotnet','build','-m:1','CL-ERP-API/CounselLink.ERP.API.csproj','-c','Release','--nologo',
        '-p:NuGetAudit=false','--source',str(Path.home()/'.nuget/packages')],cwd=folder,check=True)
    print('PASS reconciled authority inputs',len(inputs))
