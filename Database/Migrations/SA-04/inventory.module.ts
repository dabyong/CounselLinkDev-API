import { Component, OnDestroy, OnInit, NgModule, Injectable, HostListener } from '@angular/core';
import { CommonModule } from '@angular/common';
import { RouterModule, CanActivate, Router } from '@angular/router';
import { FormsModule } from '@angular/forms';
import { MaterialModule } from './material.module';

async function post(body: any, csrf = '') {
  const response = await fetch('/pilot', { method: 'POST', cache: 'no-store',
    headers: {'Content-Type': 'application/json', 'X-SA02': csrf}, body: JSON.stringify(body) });
  if (!response.ok) { throw new Error('Access unavailable'); }
  return response.json();
}

@Injectable()
export class InventoryGate implements CanActivate {
  csrf = '';
  constructor(private router: Router) {}
  async canActivate() {
    try {
      this.csrf = (await post({op: 'init'})).csrf;
      await post({op: 'inventory', view: 'session'}, this.csrf);
      return true;
    } catch (_) { return this.router.parseUrl('/login'); }
  }
}

@Component({
  selector: 'cl-inventory', templateUrl: './inventory.html', styleUrls: ['./inventory.scss']
})
export class Inventory implements OnInit, OnDestroy {
  links = [
    ['overview','dashboard','Overview'], ['accounts','people','Accounts'],
    ['directors','supervisor_account','Director Access'], ['receipts','history','Audit History']
  ];
  cards = [['Employees','Employee accounts'],['Active','Active'],['Pending','Pending'],
    ['Disabled','Disabled'],['Directors','Effective Directors'],['Departments','Director departments'],
    ['Administrators','Ready administrators'],['Custodians','Recovery custodians']];
  view = 'overview';
  title = 'Overview';
  query = '';
  role = '';
  state = '';
  mode = 'employee';
  page = 0;
  size = 20;
  rows: any[] = [];
  terms: any[] = [];
  history = false;
  stamp = '';
  warning = '';
  error = '';
  busy = true;
  access: any;
  review: any;
  historyRows: any[] = [];
  pending = false;
  reason = 'Security';
  note = '';
  operations = {
    one: 'Revoke selected login', all: 'Revoke all sessions', suspend: 'Suspend CounselLink access',
    emergency: 'Emergency suspension', contain: 'Emergency privileged containment',
    reinstate: 'Reinstate access', refer: 'Refer to ERP support'
  };
  consequences = {
    one: 'Ends only this login and its linked portal access.',
    all: 'Ends all current logins. New eligible logins remain possible.',
    suspend: 'Blocks access until approved reinstatement. Current assignments and ownership remain unchanged.',
    emergency: 'Blocks access immediately. Independent review is due within 24 hours.',
    contain: 'Contains a privileged account immediately and alerts security. Independent review is required.',
    reinstate: 'Removes this hold after eligibility checks. A fresh sign-in is required.',
    refer: 'Sends a local recovery referral. Access and credentials remain unchanged.'
  };
  private expires = 0;
  private sequence = 0;
  private dead = false;
  private timer: any;
  private heartbeat: any;
  private channel = new BroadcastChannel('cl-sa03');
  constructor(private gate: InventoryGate) {}
  ngOnInit() {
    const loader = document.getElementById('loaderinside');
    if (loader) { loader.style.display = 'none'; }
    this.channel.onmessage = () => this.close();
    this.heartbeat = setInterval(() => this.validate(), 30000);
    this.timer = setInterval(() => {
      if (!this.expires || this.dead) { return; }
      const seconds = Math.ceil((this.expires - Date.now()) / 1000);
      if (seconds <= 0) { this.close(); }
      else { this.warning = seconds <= 120 ? 'Access expires in ' + seconds + ' seconds' : ''; }
    }, 500);
    this.read('overview', false);
  }
  ngOnDestroy() {
    this.dead = true;
    this.clear();
    clearInterval(this.timer);
    clearInterval(this.heartbeat);
    this.channel.close();
  }
  clear() {
    this.sequence++;
    this.access = this.review = null;
    this.historyRows = [];
    this.note = '';
    this.pending = false;
    this.rows = []; this.terms = []; this.history = false; this.stamp = ''; this.error = '';
  }
  close() {
    if (this.dead) { return; }
    this.dead = true;
    this.clear();
    this.query = this.state = this.role = '';
    this.gate.csrf = '';
    location.replace('/');
  }
  @HostListener('window:offline') offline() { this.close(); }
  @HostListener('window:pagehide') hide() { this.clear(); }
  @HostListener('window:pageshow', ['$event']) restore(e: PageTransitionEvent) {
    if (e.persisted) { this.close(); }
  }
  @HostListener('document:visibilitychange') visibility() {
    if (document.hidden) { this.clear(); this.query = ''; }
    else { this.open('overview', false); }
  }
  @HostListener('window:focus') async validate() {
    if (!this.dead && !document.hidden) {
      try { await post({op: 'inventory',view: 'session'},this.gate.csrf); }
      catch (_) { this.close(); }
    }
  }
  open(view: string, interaction = true) {
    this.mode = 'employee';
    this.query = this.state = this.role = '';
    this.page = 0;
    this.read(view, interaction);
  }
  search(page = 0) {
    this.page = page;
    this.read(this.mode === 'student' ? 'student' : 'accounts');
  }
  async read(view: string, interaction = true, id = '') {
    if (this.dead) { return; }
    this.clear();
    const seq = this.sequence;
    this.view = view;
    const link = this.links.find(x => x[0] === view);
    this.title = link ? link[2] : (view === 'detail' ? 'Employee access' : 'Student lookup');
    this.busy = false;
    const search = view === 'detail' ? id : this.query.trim();
    if ((view === 'student' && !/^[a-zA-Z0-9]{7}$/.test(search)) ||
        (view === 'accounts' && search && search.length < 3)) {
      this.error = view === 'student' ? 'Enter the exact seven-character student ID.' : 'Type at least three characters.';
      return;
    }
    this.busy = true;
    try {
      const data = await post({op:'inventory',view,search,role:this.role,state:this.state,
        page:this.page,size:this.size,interaction},this.gate.csrf);
      if (seq !== this.sequence || this.dead || document.hidden) { return; }
      this.rows = data.rows;
      this.terms = data.terms;
      this.stamp = data.asOf;
      this.expires = Date.now() + data.seconds * 1000;
      this.busy = false;
      if (view === 'student') { this.query = ''; }
    } catch (_) { if (seq === this.sequence) { this.close(); } }
  }
  async manage(view: string, extra: any = {}) {
    const seq = this.sequence;
    const response = await post({op:'manage', view, ...extra}, this.gate.csrf);
    if (this.dead || seq !== this.sequence || document.hidden) { throw new Error('Expired'); }
    return response;
  }
  async inspect() {
    this.review = null; this.access = null; this.note = '';
    try { this.access = await this.manage('inspect', {alias:this.rows[0].EmployeeId}); }
    catch (_) { this.note = 'Access controls are unavailable for this account.'; }
  }
  async preview(action: string, selection?: string) {
    this.note = ''; this.review = null;
    const id = (window.crypto as any).randomUUID();
    try {
      this.review = await this.manage('prepare', {action, selection, id, alias:this.rows[0].EmployeeId,reason:this.reason});
      this.review.logins = selection && this.access ? this.access.logins : [];
      this.access = null;
    } catch (_) { this.note = 'Preview refused. Verify eligibility, reason and current sessions.'; }
  }
  async receipts() {
    try { this.historyRows = (await this.manage('inbox')).rows; }
    catch (_) { this.note = 'Unable to verify receipts.'; }
  }
  async confirm(password: HTMLInputElement) {
    if (this.pending || !password.value) { return; }
    this.pending = true;
    const r = this.review;
    const seq = this.sequence;
    const payload = {id:r.id,alias:r.employee,action:r.operation,selection:r.selected || undefined,reason:r.reason,
      step:r.status==='Preview' && ['suspend','reinstate'].includes(r.operation) ? 'submit' : 'commit'};
    try {
      const challenge = this.manage('challenge',{...payload,password:password.value});
      password.value = '';
      const publicKey = (window as any).PublicKeyCredential.parseRequestOptionsFromJSON(await challenge);
      const key: any = await (navigator as any).credentials.get({publicKey} as any);
      if (seq !== this.sequence || this.dead) { return; }
      const result = await this.manage('execute',{...payload,credential:JSON.stringify(key.toJSON())});
      this.review = null;
      this.note = result.status + ' · ' + result.id;
      await this.receipts();
    } catch (_) {
      if (seq === this.sequence) {
        this.note = 'Confirmation unavailable. Check the receipt before trying again. Request ' + r.id;
        this.review = null;
        await this.receipts();
      }
    } finally { this.pending = false; }
  }
  date(d: string) {
    return d ? new Date(d.endsWith('Z') ? d : d + 'Z').toLocaleString('en-PH', { timeZone:'Asia/Manila' }) : 'Unavailable';
  }
  roles(r: any) {
    return [r.Duty, r.Director ? 'Director' : '', r.Counselor ? 'Counselor' : ''].filter(Boolean).join(', ') || 'No verified scope';
  }
  get grouped() {
    return ['Current','Scheduled','Expired','Revoked'].map(status => ({
      status, items: this.terms.filter(t => t.Status === status)
    })).filter(g => g.items.length && (this.history || g.status === 'Current'));
  }
  async leave(op: string) {
    this.clear();
    try {
      await post({op},this.gate.csrf);
      this.channel.postMessage(op);
      location.replace(op === 'exit' ? '/erp#/main' : '/erp#/login');
    } catch (_) { this.close(); }
  }
}

@NgModule({
  declarations: [Inventory], providers: [InventoryGate],
  imports: [CommonModule, FormsModule, MaterialModule,
    RouterModule.forChild([{path:'',component:Inventory,canActivate:[InventoryGate]}])]
})
export class InventoryModule {}
