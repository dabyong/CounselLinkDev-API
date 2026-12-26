'use strict';
const el=id=>document.getElementById(id);
let csrf='', state, reviewed, timer;
const labels={register:'Register supervised key',test:'Test registered key',enter:'Enter with passkey',
  confirm:'Verify recovered account before independent approval',
  replace:'Keep this backup and withdraw the other key',bootstrap:'Authorize first administrator',
  successor:'Authorize second administrator',permit:'Approve replacement',recover:'Confirm identity and contain account for recovery',
  restore:'Confirm recovery and restore access'};
async function send(op,fields={}){
  const response=await fetch('/pilot',{method:'POST',headers:{'Content-Type':'application/json','X-SA02':csrf},
    body:JSON.stringify({op,...fields})});
  if(!response.ok)throw Error('Denied');
  return response.json();
}
async function init(){csrf=(await send('init')).csrf;}
function reset(){
  clearInterval(timer);
  state=reviewed=null;
  el('tasks').hidden=el('confirm').hidden=true;
  el('start').hidden=false;
  el('status').textContent='Use a fresh ERP sign-in.';
  for(const id of ['warning','summary','message'])el(id).textContent='';
  for(const id of ['again','password','target','alias'])el(id).value='';
}
async function refresh(){
  reset();
  await init();
  try{state=await send('status');}catch{return;}
  el('start').hidden=true;
  el('tasks').hidden=false;
  const actions=state.active ? ({OFFICIAL:['bootstrap','successor','permit','restore'],CUSTODIAN:['recover']}[state.duty]||[])
    :state.mode==='Ready'?['enter','replace']:state.mode==='Confirm'?['confirm']:
      ['Setup','Replace','Recover'].includes(state.mode)?['register','test']:[];
  el('action').replaceChildren(...actions.map(a=>new Option(labels[a],a)));
  el('review').hidden=el('action').hidden=!actions.length;
  el('subject').hidden=!state.active||!actions.length;
  el('status').textContent=state.active?(state.admin?'Superadmin active':state.duty+' · restricted access'):
    state.mode==='Ready'?'Verify your passkey.':state.mode+' · Supervision reference '+state.session;
  if(state.active){
    const expires=Date.now()+state.seconds*1000;
    timer=setInterval(()=>{
      const left=Math.ceil((expires-Date.now())/1000);
      if(left<=0)reset();
      else if(left<=120)el('warning').textContent='Access expires in '+left+' seconds.';
    },500);
  }
}
async function perform(intent,password){
  const id=intent.id, create=intent.action==='register';
  const raw=await send('begin',{id,password});
  const publicKey=create?PublicKeyCredential.parseCreationOptionsFromJSON(raw):PublicKeyCredential.parseRequestOptionsFromJSON(raw);
  const key=await navigator.credentials[create?'create':'get']({publicKey});
  return send('finish',{id,credential:JSON.stringify(key.toJSON())});
}
function bind(id,fn){
  el(id).onclick=async()=>{
    el(id).disabled=true;
    try{await fn();}
    catch(e){
      await refresh().catch(reset);
      el('message').textContent=e.name==='NotAllowedError'?'Verification cancelled.':'Unable to complete request. Check access or try later.';
    }
    finally{el(id).disabled=false;}
  };
}
bind('login',async()=>{
  const password=el('password').value;
  el('password').value='';
  await send('login',{alias:el('alias').value.trim(),password});
  await refresh();
});
bind('review',async()=>{
  const action=el('action').value,alias=state.active?el('target').value.trim():state.alias;
  reviewed=await send('review',{action,alias,id:crypto.randomUUID()});
  el('summary').textContent=[labels[action],alias,reviewed.scope,'Revision '+reviewed.version,'Request '+reviewed.id,
    ...(action==='recover'||action==='restore'?['Case '+reviewed.case]:[])].join(' · ');
  el('extra').hidden=['enter','register','test'].includes(action);
  el('confirm').hidden=false;
});
for(const id of ['action','target'])el(id).oninput=()=>{reviewed=null;el('confirm').hidden=true;el('summary').textContent='';};
bind('verify',async()=>{
  const password=el('again').value;
  el('again').value='';
  const result=await perform(reviewed,password);
  await refresh();
  el('message').textContent='Recorded '+result.id;
});
for(const id of ['exit','logout'])bind(id,async()=>{await send(id);await refresh();});
window.onpagehide=reset;
window.onpageshow=()=>refresh().catch(reset);
