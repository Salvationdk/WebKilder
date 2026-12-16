const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path'),vm=require('node:vm');
const root=__dirname,js=fs.readFileSync(path.join(root,'../../src/webkilder.js'),'utf8'),html=fs.readFileSync(path.join(root,'../../src/web.html'),'utf8');
const ids=[...html.matchAll(/\bid="([^"]+)"/g)].map(m=>m[1]);assert.equal(ids.length,new Set(ids).size);
class N{constructor(){this.children=[];this.value='';this.textContent='';this.type='';this.style={};this.dataset={};this.isConnected=true;}append(...n){this.children.push(...n)}replaceChildren(...n){this.children=n}addEventListener(){}setAttribute(){}}
const rows=[
 {Id:'1',Type:'Movie',Path:'/wk/film/A.strm'},
 {Id:'2',Type:'Movie',Path:'/wk/film/A.strm'},
 {Id:'3',Type:'Movie',Path:'/wk/film/B.strm'},
 {Id:'4',Type:'Movie',Path:'/wk/film-extra/X.strm'},
 {Id:'5',Type:'Episode',Path:'/wk/serier/S/01.strm',SeriesId:'s1'},
 {Id:'6',Type:'Episode',Path:'/wk/serier/S/02.strm',SeriesId:'s1'},
 {Id:'7',Type:'Movie',Path:'/wk/film/WebKilder test - Big Buck Bunny (2008)/WebKilder test - Big Buck Bunny (2008).strm'},
];
async function run(mode){
 const known=new Map(ids.map(id=>[id,new N()]));const p=known.get('wkPage');
 for(const m of html.matchAll(/<input\b[^>]*>/g)){const id=m[0].match(/\bid="([^"]+)"/)?.[1];const type=m[0].match(/\btype="([^"]+)"/)?.[1];if(id)known.get(id).type=type||'text';}
 p.querySelector=s=>{const e=known.get(s.slice(1));assert(e,'missing '+s);return e;};
 const dashboard={version:'0.8.4.0',snapshot:{running:true,progress:33,mode:'Test',message:'OK',history:[],types:{films:999,series:999},retryCount:3},workers:{},folders:{Film:'/wk/film',Serier:'/wk/serier'},playback:{films:1,series:1,episodes:1,importedFilms:3,importedSeries:1,importedEpisodes:2,testStage:2,testDetail:'OK'}};
 const requested=[];
 const ctx={URLSearchParams,document:{querySelector:s=>known.get(s.slice(1)),createElement:()=>new N(),createTextNode:t=>t},ApiClient:{getPluginConfiguration:async()=>({}),getCurrentUserId:()=> 'local-user',getUrl:p=>p,accessToken:()=> 'fake-session'},fetch:async(url,options)=>{
 requested.push(url);assert.equal(options.method,'GET');assert.equal(options.headers.Authorization,'MediaBrowser Token=fake-session');
 if(url==='WebKilder/Dashboard')return{ok:true,text:async()=>JSON.stringify(dashboard)};
 const q=new URLSearchParams(url.split('?')[1]);assert.equal(q.get('UserId'),'local-user');assert.equal(q.get('Fields'),'Path');assert.equal(q.get('IncludeItemTypes'),'Movie,Episode');
 if(mode==='denied')return{ok:false,status:403};
 const start=Number(q.get('StartIndex'));let data=rows;
 if(mode==='unknown')data=[...rows,{Id:'8',Type:'Episode',Path:'/wk/serier/T/01.strm'}];
 if(mode==='no-path')data=[...rows,{Id:'9',Type:'Movie'}];
 if(mode==='no-episode-path')data=[...rows,{Id:'9',Type:'Episode'}];
 if(mode==='similar-name')data=[...rows,{Id:'10',Type:'Movie',Path:'/wk/film/WebKilder test - Big Buck Bunny sequel.strm'}];
 let items=data.slice(start,start+3);if(mode==='repeat'&&start>0)items=data.slice(0,3);
 return {ok:true,json:async()=>({Items:items,TotalRecordCount:data.length})};
 },setInterval:()=>1,clearInterval:()=>{},window:{confirm:()=>false}};
 vm.runInNewContext(js,ctx);for(let i=0;i<5;i++)await new Promise(r=>setImmediate(r));
 assert.equal(known.get('wkState').textContent,'OK');
 const cards=Object.fromEntries(known.get('wkCards').children.map(c=>[c.children[1].textContent,c.children[0].textContent]));
 return {cards,requested,known};
}
(async()=>{
 let r=await run('normal');assert.equal(r.cards['Indekserede film'],2);assert.equal(r.cards['Indekserede serier'],1);assert.equal(r.cards['Indekserede afsnit'],2);assert.equal(r.cards['Eksporterede film'],3);assert.equal(r.cards['Afspilningsbekræftede film'],1);assert.equal(r.known.get('wkStop').disabled,false);assert.equal(r.known.get('wkStart').disabled,true);
 assert.deepEqual(r.requested.filter(s=>s.startsWith('Items?')).map(s=>new URLSearchParams(s.split('?')[1]).get('StartIndex')),['0','3','6']);
 assert.equal(r.known.get('wkTestLink').hidden,false);assert.equal(r.known.get('wkTestLink').href,'#/details?id=7');assert.match(r.known.get('wkIndexState').textContent,/testfilm fundet/);
 assert.equal(r.known.get('wkIndexRefresh').disabled,false);assert.match(r.known.get('wkPlaybackDetail').textContent,/Afspilning bekræftet/);
 r.known.get('wkIndexRefresh').onclick();
 for(let i=0;i<5;i++)await new Promise(resolve=>setImmediate(resolve));
 assert.deepEqual(r.requested.filter(s=>s.startsWith('Items?')).map(s=>new URLSearchParams(s.split('?')[1]).get('StartIndex')),['0','3','6','0','3','6']);
 assert.equal(r.known.get('wkTestLink').hidden,false);
 console.log('PASS: manual refresh ignores time cache; indexed test film opens native details route');

 assert(!Object.values(r.cards).includes(999));
 console.log('PASS: native Jellyfin API, three pages, primary paths deduplicated and test title excluded, catalog/export/history/index separate, authenticated GET');
 r=await run('unknown');assert.equal(r.cards['Indekserede afsnit'],3);assert.equal(r.cards['Indekserede serier'],'—');console.log('PASS: absent SeriesId yields unknown series count');
 for(const mode of ['denied','repeat']){r=await run(mode);assert.equal(r.cards['Indekserede film'],'—');assert.equal(r.cards['Indekserede afsnit'],'—');assert.equal(r.cards['Eksporterede film'],3);assert.equal(r.known.get('wkTestLink').hidden,true);assert.match(r.known.get('wkIndexState').textContent,/Indeks ukendt/);if(mode==='denied')assert.match(r.known.get('wkIndexState').textContent,/HTTP 403/);console.log('PASS: '+mode+' retains original UI and marks index unknown');}
 r=await run('no-path');assert.equal(r.cards['Indekserede film'],'—');assert.equal(r.cards['Indekserede afsnit'],2);assert.match(r.known.get('wkIndexState').textContent,/stier mangler/);console.log('PASS: missing movie path leaves episode counts intact');
 r=await run('no-episode-path');assert.equal(r.cards['Indekserede film'],2);assert.equal(r.cards['Indekserede afsnit'],'—');assert.equal(r.cards['Indekserede serier'],'—');console.log('PASS: missing episode path leaves movie counts intact');
 r=await run('similar-name');assert.equal(r.cards['Indekserede film'],3);console.log('PASS: similarly named movie not excluded as test fixture');
})().catch(e=>{console.error(e);process.exitCode=1;});
