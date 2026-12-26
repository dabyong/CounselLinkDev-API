$ErrorActionPreference='Stop'
$local=(Resolve-Path "$PSScriptRoot\..\..\..\..\..").Path
$source="$HOME\.codex\worktrees\director-phase29j\Counselor_side"
$dest="$local\SA-02\ERP"
$tools="$local\Phase-2.6B.1\toolchain\node-v14.20.0-win-x64"
$env:PATH="$tools;$env:PATH"
$env:NODE_OPTIONS=$null
$env:BROWSERSLIST=$null
$env:BROWSERSLIST_ENV=$null
if ((& "$tools\node.exe" --version) -ne 'v14.20.0' -or (& "$tools\node.exe" "$tools\node_modules\npm\bin\npm-cli.js" --version) -ne '6.14.17'){throw 'Toolchain'}
if ((git -C $source rev-parse HEAD) -ne '241d202f2a99fba3784b5651005fd812c1a23431' -or (Test-Path $dest)){throw 'Use fresh ERP output'}
foreach($entry in (Import-Csv "$local\SA-00\erp-inputs.csv")){
    if ((Get-FileHash "$source\$($entry.path)").Hash -ne $entry.sha256){throw 'Input drift'}
    $target=Join-Path $dest $entry.path
    New-Item -ItemType Directory -Force (Split-Path $target) | Out-Null
    Copy-Item -LiteralPath "$source\$($entry.path)" -Destination $target
}
foreach($file in 'angular.json','tsconfig.json','tslint.json','package.json','package-lock.json','browserslist'){
    Copy-Item -LiteralPath "$source\$file" -Destination $dest
}
robocopy "$source\node_modules" "$dest\node_modules" /E /XJ /XD .cache /NFL /NDL /NJH /NJS /NP
if($LASTEXITCODE -ge 8){throw 'Dependency copy'}
Push-Location $dest
try {
    $template='src/app/login/login.component.html'
    $html=Get-Content $template -Raw
    $mark="<button  type='submit'"
    if($html.Split($mark).Count -ne 2){throw 'Template drift'}
    $html.Replace($mark,'<a mat-button href="https://localhost:56914/" rel="noreferrer">Superadmin sign-in</a>'+$mark) | Set-Content $template -Encoding utf8NoBOM
    & "$tools\node.exe" node_modules/typescript/bin/tsc --noEmit -p src/tsconfig.app.json
    if($LASTEXITCODE){throw 'TypeScript'}
    & "$tools\node.exe" node_modules/@angular/cli/bin/ng build --progress=false
    if($LASTEXITCODE){throw 'Angular'}
} finally {Pop-Location}
