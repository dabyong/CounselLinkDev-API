async function loadQueue(){
  const box=el('queue'), owner=state;
  box.replaceChildren();
  box.hidden=!owner || !owner.active || !['GUIDANCE','OFFICIAL'].includes(owner.duty);
  if(box.hidden)return;
  const add=(tag,text)=>{const n=document.createElement(tag);n.textContent=text;box.append(n);return n;};
  add('h2','Access reviews');
  add('button','Refresh reviews').onclick=loadQueue;
  try{
    const {rows}=await send('manage',{view:'inbox'});
    if(owner!==state)return;
    if(!rows.length)add('p','No outstanding reviews.');
    for(const r of rows){
      add('p',[r.employee,r.operation,r.reason,r.id,'Affected logins '+(r.unmatched?'Unknown':r.count),'Outstanding work '+r.work,
        r.director?'Director':'',r.acknowledged?'Continuity verified':'',r.status,r.reviewDue?'Review required':'Expires '+r.until].join(' · '));
      const pin=add('input','');pin.type='password';pin.autocomplete='off';pin.placeholder='Confirm password';
      const actions=owner.duty==='GUIDANCE'?['ack']:r.reviewDue?['review']:r.care&&!r.acknowledged?['reject']:['approve','reject'];
      for(const step of actions){
        add('button',step==='ack'?'I verified continuity and the Director plan if applicable':step).onclick=async()=>{
          const data={id:r.id,alias:r.employee,action:r.operation,reason:r.reason,selection:r.selected||undefined,step};
          const password=pin.value;pin.value='';
          try{
            const raw=await send('manage',{...data,password,view:'challenge'});
            const key=await navigator.credentials.get({publicKey:PublicKeyCredential.parseRequestOptionsFromJSON(raw)});
            if(owner!==state)return;
            await send('manage',{...data,view:'execute',credential:JSON.stringify(key.toJSON())});
            el('message').textContent='Recorded '+r.id;
            await loadQueue();
          }catch{el('message').textContent='Unable to confirm. Refresh reviews and verify access.';}
        };
      }
    }
  }catch{box.replaceChildren();box.hidden=true;}
}
window.addEventListener('offline',reset);
