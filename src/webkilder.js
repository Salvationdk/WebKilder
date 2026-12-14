(function(){
const p=document.querySelector('#wkPage');
if(!p||p.dataset.bound)return;
p.dataset.bound='yes';
const el=k=>p.querySelector('#wk'+k),id='833e68cc-c10b-402d-9506-e86a55d4db23';
const fields=['Source','Backups','Scan','External','LocalUrl','Movies','Shows','Other','ByGenre','Enabled','MoviesPath','ShowsPath','OtherPath','UseMultipleSources','CatalogSources','WriteNfo'];
let config, selected=new Set(), categoryCounts=[], categoryMode='All';
const normalize=o=>Object.fromEntries(Object.entries(o||{}).map(([k,v])=>[k[0].toLowerCase()+k.slice(1),v]));
function renderCategories(){
 const host=el('Categories');host.replaceChildren();
 const cats=new Map(categoryCounts.map(c=>[c.name,c]));
 for(const name of selected)if(!cats.has(name))cats.set(name,{name,films:0,series:0,other:0});
 for(const [name,c] of [...cats].sort((a,b)=>a[0].localeCompare(b[0],'da'))){
  const label=document.createElement('label'), box=document.createElement('input');box.type='checkbox';box.disabled=categoryMode==='All';box.checked=categoryMode==='All'||selected.has(name);
  box.onchange=()=>{if(box.checked)selected.add(name);else selected.delete(name);summary();};
  label.append(box,document.createTextNode(' '+name+' · '+c.films+' film · '+c.series+' serier'+(c.other?' · '+c.other+' øvrige':'')));host.append(label);
 }
 summary();
}
function summary(){el('CategorySummary').textContent=categoryMode==='All'?'Alle kategorier importeres':selected.size+' kategorier valgt'+(selected.size?'':' · ingen nye titler importeres');}
el('AllCategories').onchange=()=>{if(!el('AllCategories').checked&&categoryMode==='All')selected=new Set(categoryCounts.map(c=>c.name));categoryMode=el('AllCategories').checked?'All':'Selected';renderCategories();};
async function jellyfinTask(method,path){
 const r=await fetch(ApiClient.getUrl(path),{method,headers:{Authorization:'MediaBrowser Token='+ApiClient.accessToken()}});
 if(!r.ok)throw Error(r.status);return method==='GET'?r.json():null;
}
el('SubtitleSearch').onclick=async()=>{
 const button=el('SubtitleSearch');button.disabled=true;
 try{
  const tasks=await jellyfinTask('GET','ScheduledTasks');
  const task=tasks.map(normalize).find(t=>t.key==='DownloadSubtitles');
  if(!task){el('SubtitleTask').textContent='Jellyfins undertekstopgave blev ikke fundet.';return;}
  if(task.state==='Running'||task.state==='Cancelling'){el('SubtitleTask').textContent='Opgaven er allerede aktiv.';return;}
  await jellyfinTask('POST','ScheduledTasks/Running/'+encodeURIComponent(task.id));
  el('SubtitleTask').textContent='Jellyfin har accepteret opgaven. Resultater ses i planlagte opgaver.';
 }catch{el('SubtitleTask').textContent='Kunne ikke starte Jellyfins undertekstopgave.';}finally{button.disabled=false;}
};
el('ApplyInterval').onclick=async()=>{
 try{
  const task=(await jellyfinTask('GET','ScheduledTasks')).map(normalize).find(t=>t.key==='WebKilderSync');
  if(!task)throw Error('Opgaven blev ikke fundet');
  const r=await fetch(ApiClient.getUrl('ScheduledTasks/'+encodeURIComponent(task.id)+'/Triggers'),{method:'POST',headers:{Authorization:'MediaBrowser Token='+ApiClient.accessToken(),'Content-Type':'application/json'},body:JSON.stringify([{Type:'IntervalTrigger',IntervalTicks:Number(el('Interval').value)*600000000}])});
  if(!r.ok)throw Error(r.status);
  el('Schedule').textContent='Interval gemt.';
 }catch{el('Schedule').textContent='Kunne ikke ændre interval.';}
};
el('RetryFailed').onclick=async()=>{try{await request('RetryFailed',{});await status();}catch{el('State').textContent='Kunne ikke starte genforsøg.';}};
function renderRows(key,rows,format){
 const host=el(key);host.replaceChildren();
 for(const item of rows||[]){const line=document.createElement('p');line.textContent=format(normalize(item));host.append(line);}
}
async function request(path,data){
 const r=await fetch(ApiClient.getUrl('WebKilder/'+path),{method:data?'POST':'GET',headers:{Authorization:'MediaBrowser Token='+ApiClient.accessToken(),'Content-Type':'application/json'},body:data?JSON.stringify(data):undefined});
 if(!r.ok)throw Error(r.status);
 return r.text();
}
async function status(){
 try{
 const raw=await request('Dashboard'), d=JSON.parse(raw);
 const data=normalize(d), s=normalize(data.snapshot);
 const next=(s.categories||[]).map(normalize);
 if(JSON.stringify(next)!==JSON.stringify(categoryCounts)){categoryCounts=next;renderCategories();}
 const sub=normalize(s.subtitles);el('SubtitleStatus').textContent=(sub.local??0)+' registrerede filer med lokal dansk tekst · '+(sub.notVerified??0)+' uden verificeret lokal tekst · '+(sub.unavailable??0)+' utilgængelige filer. Indlejrede tekster er ikke medregnet.';
 renderRows('Sources',s.sources,x=>x.name+' · '+x.format+' · '+x.titles+' titler · '+x.state);
 renderRows('Pending',s.unpublished,x=>x.title+' · '+x.source+' · '+x.category);
 renderRows('Missing',s.pendingSubtitles,x=>x.title+' · siden '+new Date(x.firstSeen*1000).toLocaleDateString('da-DK'));
 renderRows('Retry',s.retryQueue,x=>x.title+' · '+x.reason+' · forsøg '+x.attempts+' · næste '+new Date(x.nextAttempt*1000).toLocaleString('da-DK'));
 el('PendingSummary').textContent='Ikke publiceret: '+(s.unpublishedCount??0)+' (viser maks. 100; kan omfatte fravalg)';
 el('MissingSummary').textContent='Dansk sidecar ikke verificeret: '+(s.pendingSubtitleCount??0)+' (maks. 100 vist)';
 el('RetrySummary').textContent='Fejlede importer: '+(s.retryCount??0)+' (maks. 100 vist)';
 el('RetryFailed').disabled=s.running||!s.retryCount;
 const cards=el('Cards');cards.replaceChildren();
 for(const [name,n] of [['Film',s.films],['Serier',s.series],['Andet',s.other],['Registrerede STRM',s.published],['Nye filer',s.created],['Fejl',s.failed]]){
 const card=document.createElement('div');card.style.cssText='padding:1em;border:1px solid currentColor;border-radius:.5em';
 const count=document.createElement('strong');count.style.fontSize='1.8em';count.textContent=n;
 const label=document.createElement('div');label.textContent=name;card.append(count,label);cards.append(card);
 }
 el('Progress').value=s.progress;el('RunState').textContent=s.running?'Synkroniserer …':'Ikke aktiv';
 el('Start').disabled=s.running;el('Stop').disabled=!s.running;
 el('State').textContent=s.message;
 el('Folders').textContent=data.folderError||Object.entries(data.folders).map(([k,v])=>k+': '+v).join('\n');
 const history=el('History');history.replaceChildren();
 for(const entry of s.history){const h=normalize(entry);const row=document.createElement('p');row.textContent=new Date(h.finished).toLocaleString('da-DK')+' · '+(h.cancelled?'Stoppet':'Afsluttet')+' · '+h.created+' nye · '+h.changed+' ændret · '+h.failed+' fejl';history.append(row);}
 }
 catch{el('State').textContent='Kunne ikke hente status.';}
}
async function load(){
 try{config=await ApiClient.getPluginConfiguration(id);
 for(const k of fields){const field=el(k);field[field.type==='checkbox'?'checked':'value']=config[k]??config[k[0].toLowerCase()+k.slice(1)]??'';}
 const c=normalize(config);categoryMode=c.categoryMode==='Selected'?'Selected':c.categoryMode==='Legacy'&&c.filter?.trim()?'Selected':'All';
 selected=new Set(c.categoryMode==='Legacy'?(c.filter||'').split(',').map(x=>x.trim()).filter(Boolean):c.selectedCategories||[]);
 el('AllCategories').checked=categoryMode==='All';renderCategories();
 await status();}catch{el('State').textContent='Kunne ikke hente indstillinger.';}
}
el('Probe').onclick=async()=>{
 el('Info').textContent='Undersøger …';
 try{el('Info').textContent=await request('Probe',{Source:el('Source').value.trim(),UseMultipleSources:el('UseMultipleSources').checked,CatalogSources:el('CatalogSources').value.trim()});}
 catch{el('Info').textContent='Prøven mislykkedes.';}
};
el('Refresh').onclick=status;
for(const action of ['Start','Stop'])el(action).onclick=async()=>{
 try{el('State').textContent=await request(action,{});}catch{el('State').textContent='Kunne ikke udføre handlingen.';}
};
let timer;
function poll(){clearInterval(timer);timer=setInterval(()=>{if(!p.isConnected)clearInterval(timer);else status();},8000);}
p.addEventListener('pagehide',()=>clearInterval(timer));p.addEventListener('pageshow',poll);poll();
el('Form').onsubmit=async e=>{
 e.preventDefault();if(!config)return;
 for(const k of fields){const field=el(k);config[k in config?k:k[0].toLowerCase()+k.slice(1)]=field.type==='checkbox'?field.checked:field.value.trim();}
 for(const [key,value] of Object.entries({CategoryMode:categoryMode,SelectedCategories:[...selected],Filter:''}))config[key in config?key:key[0].toLowerCase()+key.slice(1)]=value;
 try{await ApiClient.updatePluginConfiguration(id,config);el('Info').textContent='Gemt';await status();}
 catch{el('Info').textContent='Kunne ikke gemme.';}
};
p.addEventListener('pageshow',load);load();
})();
