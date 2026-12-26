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
