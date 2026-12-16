(function(){
const p=document.querySelector('#wkPage');
if(!p||p.dataset.bound)return;
p.dataset.bound='yes';
const el=k=>p.querySelector('#wk'+k),id='833e68cc-c10b-402d-9506-e86a55d4db23';
const fields=['Source','Backups','Scan','External','LocalUrl','Movies','Shows','Other','ByGenre','Enabled','MoviesPath','ShowsPath','OtherPath','UseMultipleSources','CatalogSources','WriteNfo','CatalogWorkers','ImportWorkers','PublishDuringCatalog','AutoScaleWorkers','FilmWorkersPerProvider','SeriesWorkersPerProvider','OtherWorkersPerProvider','WorkersPerHost','GlobalWorkerCap','BatchPerProvider'];
let config, selected=new Set(), categoryCounts=[], categoryMode='All', sourceRows=[];
function readSourceRows(){
 sourceRows=el('CatalogSources').value.split(/\r?\n/).filter(Boolean).map(line=>{const [name,format,...rest]=line.split('|');return {name:(name||'').trim(),format:(format||'html').trim(),url:rest.join('|').trim()};});
 renderSourceRows();
}
function saveSourceRows(){el('CatalogSources').value=sourceRows.filter(x=>x.name||x.url).map(x=>[x.name.trim(),x.format,x.url.trim()].join(' | ')).join('\n');}
function renderSourceRows(){
 const host=el('SourceEditor');host.replaceChildren();
 sourceRows.forEach((source,index)=>{
  const row=document.createElement('div');row.style.cssText='display:grid;gap:.45em;border:1px solid currentColor;padding:.75em;border-radius:.5em';
  const name=document.createElement('input');name.type='text';name.placeholder='Kildens navn';name.setAttribute('aria-label','Kildens navn');name.value=source.name;
  const format=document.createElement('select');format.setAttribute('aria-label','Katalogformat');
  for(const [value,label] of [['html','HTML – MP4/HLS'],['m3u','M3U – MP4/HLS'],['json','JSON – WebKilder-format']]){const opt=document.createElement('option');opt.value=value;opt.textContent=label;format.append(opt);}
  format.value=source.format;
  const url=document.createElement('input');url.type='url';url.placeholder='https://example.org/catalog';url.setAttribute('aria-label','Katalogadresse');url.value=source.url;
  name.oninput=()=>{source.name=name.value;saveSourceRows();};format.onchange=()=>{source.format=format.value;saveSourceRows();};url.oninput=()=>{source.url=url.value;saveSourceRows();};
  const remove=document.createElement('button');remove.type='button';remove.textContent='Fjern katalog';remove.onclick=()=>{sourceRows.splice(index,1);saveSourceRows();renderSourceRows();};
  row.append(name,format,url,remove);host.append(row);
 });
 el('AddSource').disabled=sourceRows.length>=20;
}
el('AddSource').onclick=()=>{if(sourceRows.length<20){sourceRows.push({name:'',format:'html',url:''});renderSourceRows();}};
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
const issues={
 Catalog:{kind:'catalog',page:1,total:0,format:x=>x.type+' · '+x.title+' · '+x.source+' · '+x.category+' · '+x.status+' · '+(x.mediaLinks??0)+' links'+(x.formats?' ('+x.formats+')':'')+' · '+(x.checkedLinks??0)+' formatkontrolleret'},
 Pending:{kind:'pending',page:1,total:0,format:x=>x.title+' · '+x.source+' · '+x.category},
 Missing:{kind:'subtitles',page:1,total:0,format:x=>x.title+' · siden '+new Date(x.firstSeen*1000).toLocaleDateString('da-DK')},
 Retry:{kind:'retry',page:1,total:0,format:x=>x.title+' · '+x.reason+' · forsøg '+x.attempts+' · næste '+new Date(x.nextAttempt*1000).toLocaleString('da-DK')}
};
function showPage(key,rows,page,pages,total){
 const q=issues[key];q.page=page;q.total=total;
 renderRows(key,rows,q.format);
 el(key+'Page').textContent=page+' / '+pages;
 el(key+'Prev').disabled=page<=1;el(key+'Next').disabled=page>=pages;
}
async function loadIssue(key,page){
 try{
  const filter=key==='Catalog'?'&type='+encodeURIComponent(el('CatalogFilter').value)+'&query='+encodeURIComponent(el('CatalogQuery').value):'';
  const result=normalize(JSON.parse(await request('Issues?kind='+issues[key].kind+'&page='+page+filter)));
  showPage(key,result.items,result.page,result.pages,result.total);
 }catch{el(key+'Page').textContent='Kunne ikke hente siden';}
}
for(const key of Object.keys(issues)){
 el(key+'Prev').onclick=()=>loadIssue(key,issues[key].page-1);
 el(key+'Next').onclick=()=>loadIssue(key,issues[key].page+1);
}
el('CatalogSearch').onclick=()=>loadIssue('Catalog',1);
el('CatalogFilter').onchange=()=>loadIssue('Catalog',1);
el('CatalogQuery').onkeydown=e=>{if(e.key==='Enter'){e.preventDefault();loadIssue('Catalog',1);}};
let ik='',it=0,ib=false,ix=[null,null,null],sb=false,pb={},rs={};
async function indexRead(d){
const f=normalize(d.folders),k=JSON.stringify([f.film,f.serier]),status=el('IndexState'),link=el('TestLink');
if(k!==ik){ik=k;it=0;ix=[null,null,null];link.hidden=true;}
if(!f.film||!f.serier){status.textContent='Indeks: mapper mangler';return;}
if(ib||Date.now()-it<300000)return;
ib=true;it=Date.now();ix=[null,null,null];cards();link.hidden=true;el('IndexRefresh').disabled=true;
status.textContent='Indeks: henter…';
const norm=x=>/^[A-Za-z]:|^\\\\/.test(x)?x.replace(/\\/g,'/').toLowerCase():x;
const roots=[f.film,f.serier].map(x=>norm(x).replace(/\/+$/,'')+'/');
try{
let start=0,total=null,unknown=false,test='',bad=[false,false];
const seen=new Set(),m=new Set(),e=new Set(),s=new Set();
for(let i=0;i<400;i++){
if(!p.isConnected)throw Error();
const u=new URLSearchParams({Recursive:'true',IncludeItemTypes:'Movie,Episode',Fields:'Path',StartIndex:start,Limit:250,SortBy:'SortName',EnableTotalRecordCount:'true',CollapseBoxSetItems:'false',EnableImages:'false'});
const uid=ApiClient.getCurrentUserId?.();if(uid)u.set('UserId',uid);
const r=normalize(await jellyfinTask('GET','Items?'+u));
if(!Array.isArray(r.items)||!Number.isInteger(r.totalRecordCount)||r.totalRecordCount<0||total!==null&&total!==r.totalRecordCount)throw Error();
total=r.totalRecordCount;
for(const item of r.items){
const x=normalize(item);if(!x.id||seen.has(x.id))throw Error();seen.add(x.id);if(!x.path){if(x.type==='Movie')bad[0]=true;else bad[1]=true;continue;}
const y=norm(x.path);if(!y.toLowerCase().endsWith('.strm'))continue;
if(x.type==='Movie'&&y.startsWith(roots[0])){if(/\/(?:webkilder test - big buck bunny(?: \(2008\))?|webkilder test - lokal video)\.strm$/i.test(y))test=x.id;else m.add(y);}
if(x.type==='Episode'&&y.startsWith(roots[1])){e.add(y);if(x.seriesId)s.add(x.seriesId);else unknown=true;}
}
start+=r.items.length;
if(k===ik)status.textContent='Indeks: '+start+'/'+total;
if(start===total){
if(k===ik){ix=[bad[0]?null:m.size,bad[1]||unknown?null:s.size,bad[1]?null:e.size];if(test){link.href='#/details?id='+encodeURIComponent(test);link.hidden=false;}status.textContent='Indeks: '+new Date().toLocaleTimeString('da-DK')+(test?' · testfilm fundet':' · ingen testfilm fundet')+(bad.some(Boolean)?' · stier mangler':'');}return;
}
if(!r.items.length||start>total)throw Error();
}
throw Error();
}catch(err){if(k===ik){ix=[null,null,null];status.textContent='Indeks ukendt'+(/^\d{3}$/.test(err.message)?' · HTTP '+err.message:' · ufuldstændigt svar');}}finally{ib=false;el('IndexRefresh').disabled=false;cards();}
}
function cards(){const cards=el('Cards'),playback=pb,s=rs;cards.replaceChildren();
for(const [name,n] of [['Afspilningsbekræftede film',playback.films],['Afspilningsbekræftede serier',playback.series],['Afspilningsbekræftede afsnit',playback.episodes],['Eksporterede film',playback.importedFilms],['Eksporterede serier',playback.importedSeries],['Eksporterede afsnit',playback.importedEpisodes],['Indekserede film',ix[0]],['Indekserede serier',ix[1]],['Indekserede afsnit',ix[2]],['Ikke afspilningsbekræftet',playback.unconfirmed],['Manglende STRM-filer',playback.missing],['Importfejl',s.retryCount]]){
const card=document.createElement('div');card.style.cssText='padding:1em;border:1px solid currentColor;border-radius:.5em';
const count=document.createElement('strong');count.style.fontSize='1.8em';count.textContent=Number.isInteger(n)&&n>=0?n:'—';
const label=document.createElement('div');label.textContent=name;card.append(count,label);cards.append(card);
}
}
async function status(){
 if(sb)return;sb=true;try{
 const raw=await request('Dashboard'), d=JSON.parse(raw);
 const data=normalize(d), s=normalize(data.snapshot), types=normalize(s.types), workers=normalize(data.workers);
 renderRows('Audit',data.audit,x=>x.kind+' · '+x.path+' · '+(x.strmFiles??'?')+' STRM-filer · '+(x.writable===true?'Skrivbar':x.writable===false?'Ikke skrivbar':'Skriverettigheder ikke testet')+(x.error?' · '+x.error:''));
 el('Version').textContent='0.8.1 kildekandidat · indlæst DLL '+(data.version||'ukendt');
 const media=normalize(s.media);el('Media').textContent=(media.mp4Titles??0)+' MP4-titler · '+(media.hlsTitles??0)+' HLS-titler · '+(media.addresses??0)+' direkte adresser · '+(media.formatChecked??0)+' formatkontrolleret · '+(media.failedChecks??0)+' afviste/fejlede kontroller';
 el('Publication').textContent=(s.directCatalogCount??0)+' katalogposter med direkte medieadresse · '+(s.awaitingAddressCount??0)+' afventer direkte medieadresse · '+(s.created??0)+' nye STRM-filer i denne kørsel';
 el('Cursor').textContent='Næste katalogside: '+s.section+' / '+s.nextPage+' · '+s.pagesInPass+' sider hentet i gennemgangen'+(s.catalogComplete?' · gennemgang afsluttet':'');
 el('Workers').textContent='Katalogworkers '+(workers.catalogActive??0)+' / '+(workers.catalogMax??1)+' · importworkers '+(workers.importActive??0)+' / '+(workers.importMax??1)+' · globalt loft '+(workers.globalCap??24)+' · pr. domæne '+(workers.perHost??2);
 renderRows('Lanes',workers.lanes,x=>x.provider+' · '+x.lane+' · '+x.pending+' venter · '+x.active+' aktive · '+x.completed+' færdige · '+x.failed+' fejl · '+x.paused+' på pause');
 const total=(types.films||0)+(types.series||0)+(types.episodes||0)+(types.other||0);
 el('CatalogSummary').textContent='Alle katalogposter ('+total+')';
 if(!el('CatalogFilter').value&&!el('CatalogQuery').value.trim()&&issues.Catalog.page===1)showPage('Catalog',s.catalog,1,Math.max(1,Math.ceil(total/25)),total);
 else if(!el('CatalogFilter').value&&!el('CatalogQuery').value.trim()&&total!==issues.Catalog.total)await loadIssue('Catalog',issues.Catalog.page);
 const next=(s.categories||[]).map(normalize);
 if(JSON.stringify(next)!==JSON.stringify(categoryCounts)){categoryCounts=next;renderCategories();}
 const sub=normalize(s.subtitles);el('SubtitleStatus').textContent=(sub.local??0)+' registrerede filer med lokal dansk tekst · '+(sub.notVerified??0)+' uden verificeret lokal tekst · '+(sub.unavailable??0)+' utilgængelige filer. Indlejrede tekster er ikke medregnet.';
 renderRows('Sources',s.sources,x=>x.name+' · '+x.format+' · '+x.titles+' titler · '+x.state);
 for(const [key,rows,total] of [['Pending',s.unpublished,s.unpublishedCount],['Missing',s.pendingSubtitles,s.pendingSubtitleCount],['Retry',s.retryQueue,s.retryCount]]){
  if(issues[key].page===1)showPage(key,rows,1,Math.max(1,Math.ceil((total||0)/25)),total||0);
  else if(total!==issues[key].total)await loadIssue(key,issues[key].page);
 }
 el('PendingSummary').textContent='Ikke publiceret: '+(s.unpublishedCount??0)+' (kan omfatte fravalg)';
 el('MissingSummary').textContent='Dansk sidecar ikke verificeret: '+(s.pendingSubtitleCount??0);
 el('RetrySummary').textContent='Fejlede importer: '+(s.retryCount??0);
 el('RetryFailed').disabled=s.running||!s.retryCount;
 pb=normalize(data.playback);rs=s;el('PlaybackDetail').textContent=(['Test ikke oprettet','STRM oprettet','Afspilning bekræftet'][pb.testStage]||'Teststatus ukendt')+' · '+(pb.testDetail||'');void indexRead(data);cards();
 el('Progress').value=s.progress;el('RunState').textContent=s.running?s.mode+' …':'Ikke aktiv · seneste: '+s.mode;
 for(const action of ['Start','FullCatalog','ContinueCatalog','ImportMissing','SubtitleInventory','ResetCatalog','PublishCatalog','LibraryAudit','PlaybackTest'])el(action).disabled=s.running;
 el('Stop').disabled=!s.running;
 el('State').textContent=s.message;
 el('Folders').textContent=data.folderError||Object.entries(data.folders).map(([k,v])=>k+': '+v).join('\n');
 const history=el('History');history.replaceChildren();
 for(const entry of s.history){const h=normalize(entry);const row=document.createElement('p');row.textContent=new Date(h.finished).toLocaleString('da-DK')+' · '+(h.cancelled?'Stoppet':'Afsluttet')+' · '+h.created+' nye · '+h.changed+' ændret · '+h.failed+' fejl';history.append(row);}
 }
 catch{el('State').textContent='Kunne ikke hente status.';}finally{sb=false;}
}
async function load(){
 try{config=await ApiClient.getPluginConfiguration(id);
 for(const k of fields){const field=el(k);field[field.type==='checkbox'?'checked':'value']=config[k]??config[k[0].toLowerCase()+k.slice(1)]??'';}
 readSourceRows();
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
el('IndexRefresh').onclick=()=>{if(!ib){it=0;void status();}};
for(const action of ['Start','Stop'])el(action).onclick=async()=>{
 try{el('State').textContent=await request(action,{});await status();}catch{el('State').textContent='Kunne ikke udføre handlingen.';}
};
for(const action of ['FullCatalog','ContinueCatalog','ImportMissing','SubtitleInventory','ResetCatalog','PublishCatalog','LibraryAudit','PlaybackTest'])el(action).onclick=async()=>{
 if(action==='ResetCatalog'&&!window.confirm('Nulstil katalogdatabasen? Der tages backup. Eksisterende mediefiler og afspilningsregistreringer bevares.'))return;
 try{await request('Run/'+action,{});await status();}catch{el('State').textContent='Handlingen kunne ikke startes. Gem indstillinger og kontrollér om en opgave allerede kører.';}
};
let timer;
function poll(){clearInterval(timer);timer=setInterval(()=>{if(!p.isConnected)clearInterval(timer);else status();},8000);}
p.addEventListener('pagehide',()=>clearInterval(timer));p.addEventListener('pageshow',poll);poll();
el('Form').onsubmit=async e=>{
 e.preventDefault();if(!config)return;saveSourceRows();
 for(const k of fields){const field=el(k);config[k in config?k:k[0].toLowerCase()+k.slice(1)]=field.type==='checkbox'?field.checked:field.type==='number'?Number(field.value):field.value.trim();}
 for(const [key,value] of Object.entries({CategoryMode:categoryMode,SelectedCategories:[...selected],Filter:''}))config[key in config?key:key[0].toLowerCase()+key.slice(1)]=value;
 try{await ApiClient.updatePluginConfiguration(id,config);el('Info').textContent='Gemt';await status();}
 catch{el('Info').textContent='Kunne ikke gemme.';}
};
p.addEventListener('pageshow',load);load();
})();
