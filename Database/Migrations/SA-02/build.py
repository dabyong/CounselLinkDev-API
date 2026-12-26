"""Reconstruct the pinned authority with only the isolated pilot entry point."""
from pathlib import Path
import hashlib,json,subprocess,shutil
m=Path(__file__).resolve().parent
local=m.parents[4]
source=local/'DirectorPhase2/Dashboard4900/DirectorPassword/authority'
inputs=json.loads((local/'SA-00/build-inputs.json').read_text())['authority']['inputs']
def build(folder):
    api=folder/'CL-ERP-API'
    for file,fingerprint in inputs.items():
        path=source/file
        if hashlib.sha256(path.read_bytes()).hexdigest().upper()!=fingerprint:raise ValueError('baseline mismatch')
        (folder/file).parent.mkdir(parents=True,exist_ok=True)
        shutil.copyfile(path,folder/file)
    shutil.copyfile(m.parents[2]/'implementation/CL-ERP-API/Auth/SuperadminFoundation.cs',api/'Auth/SuperadminFoundation.cs')
    for f in m.glob('*.cs'):shutil.copyfile(f,api/f.name)
    subprocess.run(['dotnet','build','-m:1','CL-ERP-API/CounselLink.ERP.API.csproj','-c','Release','--nologo',
        '-p:NuGetAudit=false','--source',str(Path.home()/'.nuget/packages')],cwd=folder,check=True)
    print('PASS reconciled authority inputs',len(inputs))
    return api/'bin/Release/net10.0/CounselLink.ERP.API.dll'
if __name__=='__main__':build(local/'SA-02/build')
