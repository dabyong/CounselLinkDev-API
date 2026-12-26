$ErrorActionPreference='Stop'
$local=(Resolve-Path "$PSScriptRoot\..\..\..\..\..").Path
$source="$HOME\.codex\worktrees\director-phase29j\Counselor_side"
$dest="$local\SA-04\ERP"
$tools="$local\Phase-2.6B.1\toolchain\node-v14.20.0-win-x64"
$env:PATH="$tools;$env:PATH"
$env:NODE_OPTIONS=$null
$env:BROWSERSLIST=$null
$env:BROWSERSLIST_ENV=$null
if ((& "$tools\node.exe" --version) -ne 'v14.20.0' -or (& "$tools\node.exe" "$tools\node_modules\npm\bin\npm-cli.js" --version) -ne '6.14.17'){throw 'Toolchain'}
function Set-PilotOverlay($file,$mark,$replacement) {
    $inputPath=Join-Path $source "src\app\$file"
    $html=Get-Content $inputPath -Raw
    if($html.Split($mark).Count -ne 2){throw "Drift in $file"}
    $html.Replace($mark,$replacement) | Set-Content "$dest\src\app\$file" -Encoding utf8NoBOM
}
Set-PilotOverlay 'login\login.component.html' "<button  type='submit'" '<a mat-button href="/" rel="noreferrer">Superadmin setup and recovery</a><button  type="submit"'
Set-PilotOverlay 'app-routing.module.ts' 'const routes: Routes = [' @'
const routes: Routes = [
  { path: 'superadmin', loadChildren: () => import('./inventory.module').then(m => m.InventoryModule) },
'@
Set-PilotOverlay 'main\main.component.ts' '  ngOnInit() {' @'
  superadminCandidate = false;
  private accessTimer: any;
  private checkAccess = () => {
    if (document.hidden || !this.global.getSession()) { return; }
    const version = this.global.sessionVersion;
    const refuse = () => {
      if (version === this.global.sessionVersion) {
        this.global.clearSyntheticSession();
        location.replace('/erp#/login');
      }
    };
    if (!navigator.onLine) { refuse(); return; }
    fetch('/api/Auth/UserInfo', {cache:'no-store',headers:{Authorization:'Bearer '+this.global.getSession()}})
      .then(r => { if (!r.ok) { refuse(); } }).catch(refuse);
  }
  ngOnInit() {
    this.accessTimer = setInterval(this.checkAccess, 30000);
    window.addEventListener('focus',this.checkAccess);
    window.addEventListener('pageshow',this.checkAccess);
    window.addEventListener('offline',this.checkAccess);
    window.addEventListener('hashchange',this.checkAccess);
    window.addEventListener('popstate',this.checkAccess);
    const version = this.global.sessionVersion;
    fetch('/api/superadmin/v1/discovery', {headers:{Authorization: 'Bearer ' + this.global.getSession()}})
      .then(r => r.ok ? r.json() : null)
      .then(r => { this.superadminCandidate = !!r && r.candidate && version === this.global.sessionVersion; })
      .catch(() => { this.superadminCandidate = false; });
'@
$mainFile="$dest\src\app\main\main.component.ts"
$main=Get-Content $mainFile -Raw
$main.Replace('  ngOnDestroy(): void {',@'
  ngOnDestroy(): void {
    clearInterval(this.accessTimer);
    window.removeEventListener('focus',this.checkAccess);
    window.removeEventListener('pageshow',this.checkAccess);
    window.removeEventListener('offline',this.checkAccess);
    window.removeEventListener('hashchange',this.checkAccess);
    window.removeEventListener('popstate',this.checkAccess);
'@) | Set-Content $mainFile -Encoding utf8NoBOM
Set-PilotOverlay 'main\main.component.html' '</mat-accordion>' @'
      <mat-expansion-panel *ngIf="superadminCandidate">
        <mat-expansion-panel-header><mat-panel-title><mat-icon>security</mat-icon> Superadmin</mat-panel-title></mat-expansion-panel-header>
        <a mat-button href="/" rel="noreferrer">Enter admin mode</a>
      </mat-expansion-panel>
    </mat-accordion>
'@
Set-PilotOverlay 'global.service.ts' '  logout() {' @'
  logout() {
    const channel = new BroadcastChannel('cl-sa03');
    channel.postMessage('logout');
    channel.close();
'@
Set-PilotOverlay 'app.component.ts' '  ngOnInit() {' @'
  ngOnInit() {
    const channel = new BroadcastChannel('cl-sa03');
    channel.onmessage = e => {
      if (e.data === 'logout') {
        this.global.clearSyntheticSession();
        location.replace('/erp#/login');
      }
    };
'@
foreach($file in 'inventory.module.ts','inventory.html','inventory.scss'){
    Copy-Item "$PSScriptRoot\$file" "$dest\src\app\$file"
}
Push-Location $dest
try {
    & "$tools\node.exe" node_modules/typescript/bin/tsc --noEmit -p src/tsconfig.app.json
    if($LASTEXITCODE){throw 'TypeScript'}
    & "$tools\node.exe" node_modules/@angular/cli/bin/ng build --aot --progress=false
    if($LASTEXITCODE){throw 'Angular'}
} finally {Pop-Location}
