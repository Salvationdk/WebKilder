using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using MediaBrowser.Controller.Library;
using static WebKilder.Source;
namespace WebKilder;
internal record Playback(string Imdb,int Season,int Ep,string Prefix);
internal class State {
    public Dictionary<string,Entry> Catalog {get;set;}=[];
    public ConcurrentDictionary<string,Playback> Play {get;set;}=new();
    public Dictionary<string,string> Paths {get;set;}=[];
    public Dictionary<string,string> Locations {get;set;}=[];
    public Dictionary<string,string> PublishedKinds {get;set;}=[];
    public Dictionary<string,string> PublishedGroups {get;set;}=[];
    public HashSet<string> Unverified {get;set;}=[];
    public Dictionary<string,MediaAttempt[]> MediaAttempts {get;set;}=[];
    public HashSet<string> Seen {get;set;}=[];
    public int Section {get;set;}
    public int Page {get;set;}=1;
    public bool CatalogComplete {get;set;}
    public int PagesInPass {get;set;}
    public Dictionary<string,long> HostPause {get;set;}=new(StringComparer.OrdinalIgnoreCase);
    public string Preferences {get;set;}="";
    public string Provider {get;set;}="";
    public string Summary {get;set;}="Klar. Vælg en kilde og gem.";
    public long Pause {get;set;}
    public Dictionary<string,long> Checks {get;set;}=[];
    public List<SyncReport> History {get;set;}=[];
    public Dictionary<string,FeedStatus> FeedStatuses {get;set;}=[];
    public Dictionary<string,string> Owners {get;set;}=[];
    public Dictionary<string,RetryEntry> Retry {get;set;}=[];
    public Dictionary<string,SubtitlePending> SubtitlePending {get;set;}=[];
}
internal partial class Engine {
    readonly string root,db;
    readonly State state;
    readonly object gate=new();
    CancellationTokenSource? active;
    volatile string message;
    readonly Dictionary<string,string[]> genres;
    public Engine(string data){
        root=Path.Combine(data,"Bibliotek");
        db=Path.Combine(data,"webkilder-v2.json");
        state=File.Exists(db)?JsonSerializer.Deserialize<State>(File.ReadAllText(db))??new():new();
        using var g=typeof(Engine).Assembly.GetManifestResourceStream("WebKilder.kategorier.json")!;
        genres=JsonSerializer.Deserialize<Dictionary<string,string[]>>(g)!;
        message=state.Summary;
        LoadPlaybackEvidence();
        RefreshSubtitleOverview();
        UpdateDashboard();
    }
    public void Stop(){lock(gate)active?.Cancel();}
    public string Status(){
        var s=dashboard;
        return message+(s==null?"":$"\nKatalogtyper: {s.Types.Films} film · {s.Types.Series} serieposter · {s.Types.Episodes} afsnit · {s.Types.Other} andet · Live TV ikke understøttet")
            +"\nBiblioteksrod\n"+root;
    }
    static long Now=>DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    static void Write(string file,string text){
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file+".tmp",text);
        File.Move(file+".tmp",file,true);
    }
    void Save()=>Write(db,JsonSerializer.Serialize(state));
    static string Safe(string name){
        var s=Regex.Replace(name,@"[\x00-\x1f<>:""/\\|?*]"," ").Trim(' ','.');
        return s.Length==0?"Ukendt":s[..Math.Min(95,s.Length)].TrimEnd(' ','.');
    }
    static string Category(string genre)=>genre.Trim().ToLowerInvariant() switch{
        "comedy"=>"Komedie","crime"=>"Krimi","adventure"=>"Eventyr","family"=>"Familie","horror"=>"Gyser","science fiction"=>"Sci-fi","romance"=>"Romantik","documentary"=>"Dokumentar",""=>"Øvrige",_=>genre.Trim()};
    int added,changed,removed,links,failed,created;
    string last="";
    async Task Catalog(Settings cfg,CancellationToken ct,bool full=false){
        var primary=Check(cfg.Source.Trim());
        var flix=Flix(primary);
        var provider=flix?"flix":Hash(primary.AbsoluteUri);
        if(provider!=state.Provider){
            ResetCursor(state);state.Provider=provider;
            state.Catalog.Clear();state.Checks.Clear();state.Retry.Clear();state.Owners.Clear();state.FeedStatuses.Clear();state.Pause=0;
        }
        var prefs=Hash(JsonSerializer.Serialize(new{cfg.Filter,cfg.CategoryMode,cfg.SelectedCategories,cfg.External,cfg.LocalUrl,cfg.MoviesPath,cfg.ShowsPath,cfg.OtherPath,cfg.Movies,cfg.Shows,cfg.Other,cfg.ByGenre}));
        if(state.Preferences!=prefs){
            foreach(var item in state.Catalog.Values)item.Checked=0;
            state.Checks.Clear();state.Preferences=prefs;
        }
        var mirrors=new[]{cfg.Source}.Concat((cfg.Backups??"").Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries).Where(b=>flix&&Flix(Check(b)))).Distinct().Take(5).ToList();
        if(state.Section==0&&state.Page==1&&state.Seen.Count==0){state.CatalogComplete=false;state.PagesInPass=0;}
        for(int i=0;i<(full?12000:24);i++){
            ct.ThrowIfCancellationRequested();
            int section=state.Section,number=state.Page;
            message=$"Henter katalog · {SectionLabel(section)} · side {number} · {state.Catalog.Count} titler";UpdateDashboard();
            PageData? result=null;
            foreach(var site in mirrors){
                Interlocked.Increment(ref activeCatalogWorkers);
                try{result=await Page(site,section,number,ct);break;}
                catch(Exception e) when(!ct.IsCancellationRequested){last=Error(e);}
                finally{Interlocked.Decrement(ref activeCatalogWorkers);}
            }
            if(result==null){failed++;break;}
            foreach(var item in result.Items){
                state.Seen.Add(item.Id);
                if(state.Catalog.TryGetValue(item.Id,out var old)){
                    item.Checked=old.Checked;item.Imdb=old.Imdb;item.ResolvedGenre=old.ResolvedGenre;item.Miss=old.Miss;
                    if(old.Url!=item.Url){links++;item.Checked=0;}
                    if(item.Genre=="")state.Catalog[item.Id]=item with{Genre=old.Genre};
                    else state.Catalog[item.Id]=item;
                }else{state.Catalog[item.Id]=item;added++;}
            }
            if(ShouldPublishDuringCatalog(cfg,currentMode))PublishCatalogEntries(cfg,result.Items.Select(x=>state.Catalog[x.Id]),ct);
            state.PagesInPass++;
            if(number<result.Total)state.Page++;
            else{
                state.Page=1;
                if(!flix||++state.Section==Sections.Length){
                    var absent=state.Catalog.Values.Count(x=>!state.Seen.Contains(x.Id));
                    if(absent>state.Catalog.Count*0.2){
                        last="Sikkerhed: kataloget er reduceret med mere end 20 %; gamle poster bevares.";
                        foreach(var item in state.Catalog.Values)item.Miss=0;
                    }else foreach(var kv in state.Catalog.ToArray()){
                        if(state.Seen.Contains(kv.Key)){kv.Value.Miss=0;continue;}
                        if(++kv.Value.Miss>=2){state.Catalog.Remove(kv.Key);removed++;}
                    }
                    state.Seen.Clear();state.Section=0;state.CatalogComplete=true;Save();QueuePublicationScan(cfg);break;
                }
            }
            Save();QueuePublicationScan(cfg);UpdateDashboard();
            if(!full&&i==0&&state.Catalog.Count<=20)break;
            await Task.Delay(1000,ct);
        }
    }
    internal static bool Matches(string group,Settings cfg)=>cfg.CategoryMode switch{
        "All"=>true,
        "Selected"=>(cfg.SelectedCategories??[]).Contains(group,StringComparer.OrdinalIgnoreCase),
        _=>string.IsNullOrWhiteSpace(cfg.Filter)||cfg.Filter.Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries).Contains(group,StringComparer.OrdinalIgnoreCase)};
    internal void Publish(Settings cfg,Entry e,string group,int season,int ep,string url,string sub){
        var id=e.Id+(season>=0?$"-{season}-{ep}":"");
        if(!state.Paths.TryGetValue(id,out var path)){
            var folder=e.Show?"Serier":e.Other?"Andet":"Film";
            if(cfg.ByGenre)folder=Path.Combine(folder,Safe(group));
            var title=Safe(e.Title)+(e.Year==""?"":" ("+e.Year+")")+(e.Id.StartsWith("mp")?"":$" [tmdbid-{e.Id.TrimStart('s')}]");
            path=season<0?Path.Combine(folder,title,title+".strm"):Path.Combine(folder,title,$"Season {season:00}",$"{title} S{season:00}E{ep:00}.strm");
            if(File.Exists(ResolvePath(cfg,path))&&File.ReadAllText(ResolvePath(cfg,path)).Trim()!=url)throw new InvalidDataException("Stien bruges allerede.");
        }
        var dest=ResolvePath(cfg,path);
        var prior=state.Locations.GetValueOrDefault(id,Path.GetFullPath(Path.Combine(root,path)));
        if(!string.Equals(prior,dest,PathComparison)&&File.Exists(dest)&&File.ReadAllText(dest).Trim()!=url)
            throw new InvalidDataException("Den nye bibliotekssti indeholder allerede en anden fil.");
        if(!File.Exists(dest)){Write(dest,url+"\n");created++;}
        else if(File.ReadAllText(dest).Trim()!=url){Write(dest,url+"\n");changed++;}
        state.Paths[id]=path;
        state.Locations[id]=dest;
        state.PublishedKinds[id]=e.Other?"Andet":e.Show?"Afsnit":"Film";
        state.PublishedGroups[id]=e.Title+"|"+e.Year;
        if(cfg.WriteNfo&&e.Id.StartsWith("mp"))TryWriteNfo(dest,e,season,ep);
        if(sub!=""&&!File.Exists(Path.ChangeExtension(dest,"da.vtt"))){Write(Path.ChangeExtension(dest,"da.vtt"),sub);changed++;}
    }
    async Task Import(Entry e,Settings cfg,string prefix,CancellationToken ct){
        var group=CategoryOf(e);
        if(e.Id.StartsWith("mp")){
            if(!Matches(group,cfg))return;
            foreach(var url in new[]{e.Url}.Concat(e.Alternatives)){
                try{
                    if(!DirectMedia.TryAddress(Check(e.Url),url,out var direct))continue;
                    var result=await DirectMedia.Validate(direct,ct);
                    if(!result.Valid)continue;
                    Publish(cfg,e,group,e.Season,e.Episode,direct.AbsoluteUri,"");state.Unverified.Remove(e.Id);return;
                }catch(HttpRequestException){}
            }
            throw new InvalidDataException("Ingen gyldig direkte medieadresse.");
        }
        if(e.Imdb==""||group=="Øvrige"&&!genres.ContainsKey(e.Id)){
            var html=await Text(e.Url,ct);
            e.Imdb=Regex.Match(html,"data-id=\""+e.Id.TrimStart('s')+"\"[^>]*data-imdb=\"(tt\\d+)\"").Groups[1].Value;
            if(group=="Øvrige")group=Category(Regex.Match(html,"<td>Genre</td>\\s*<td>([^<,]+)").Groups[1].Value);
        }
        e.ResolvedGenre=group;
        if(!Matches(group,cfg))return;
        var tracks=await Player(e.Imdb,e.Show,ct);
        int batch=0;
        foreach(var options in tracks.GroupBy(t=>(t.Season,t.Ep))){
            string id=e.Id+"-"+options.Key.Season+"-"+options.Key.Ep;
            if(state.Checks.GetValueOrDefault(id)>Now)continue;
            if(batch++>=5){e.Checked=Now-604000;break;}
            string cause="Ingen brugbare alternativer";
            bool ok=false;
            foreach(var t in options){
                try{
                    var master=await Verify(t,ct);
                    string sub="";
                    bool embedded=Lines(master).Any(DanishLine);
                    if(!embedded)try{sub=await Subtitles(e.Imdb,t,cfg.External,ct);}catch when(!ct.IsCancellationRequested){}
                    {
                        string key=Hash(id)+".m3u8";
                        state.Play[key]=new(e.Imdb,t.Season,t.Ep,prefix);
                        Publish(cfg,e,group,t.Season,t.Ep,prefix+key,sub);
                    }
                    state.Checks[id]=Now+604800;ok=true;break;
                }catch(Exception ex) when(!ct.IsCancellationRequested){cause=Error(ex);}
            }
            if(!ok){last=cause;failed++;state.Checks[id]=Now+3600;e.Checked=Now-601200;}
            if(e.Show)await Task.Delay(1000,ct);
        }
    }
    public async Task Run(Settings cfg,ILibraryManager? library,IProgress<double>? progress,CancellationToken token,RunMode mode=RunMode.Normal){
        if(!cfg.Enabled&&mode is not (RunMode.ResetCatalog or RunMode.SubtitleInventory or RunMode.LibraryAudit or RunMode.PlaybackTest)){message="Import er slået fra.";return;}
        lock(gate){if(active!=null)return;active=CancellationTokenSource.CreateLinkedTokenSource(token);}
        var ct=active.Token;
        added=changed=removed=links=failed=created=0;last="";
        currentMode=mode;laneStatus=[];catalogCapacity=1;importCapacity=1;publicationLibrary=library;queuedFileChanges=0;lastPublicationScan=0;started=DateTimeOffset.UtcNow; percent=0; UpdateDashboard();
        try{
            if(mode==RunMode.ResetCatalog){
                Save();File.Copy(db,db+".catalog-backup-"+DateTime.UtcNow.ToString("yyyyMMddHHmmssfff"),false);
                ResetCursor(state);state.Catalog.Clear();state.Owners.Clear();state.FeedStatuses.Clear();state.Retry.Clear();state.Checks.Clear();state.MediaAttempts.Clear();
                last="Katalog nulstillet. Biblioteksfiler og afspilningsregistreringer bevaret.";return;
            }
            if(mode==RunMode.SubtitleInventory){last="Undertekstoversigt opdateret.";return;}
            if(mode==RunMode.LibraryAudit){AuditLibraries(cfg,true);last="Biblioteksmapper kontrolleret.";return;}
            if(mode==RunMode.PlaybackTest){await CreatePlaybackTest(cfg,library,ct);return;}
            if(mode==RunMode.PublishCatalog){
                if(state.Provider!=ConfiguredProvider(cfg)){last="Synkronisér de gemte kataloger først.";return;}
                var allowedFeeds=cfg.UseMultipleSources?FeedCatalog.ParseSources(cfg.CatalogSources).Select(x=>x.Id).ToHashSet():null;
                PublishCatalogEntries(cfg,state.Catalog.Values.Where(e=>allowedFeeds==null||state.Owners.TryGetValue(e.Id,out var owner)&&allowedFeeds.Contains(owner)),ct);return;
            }
            var catalogOnly=mode is RunMode.FullCatalog or RunMode.ContinueCatalog;
            var fetchCatalog=mode==RunMode.Normal||catalogOnly;
            if(mode==RunMode.FullCatalog)ResetCursor(state);
            if(fetchCatalog&&cfg.UseMultipleSources){
                var feeds=FeedCatalog.ParseSources(cfg.CatalogSources);
                if(state.Provider!="multi-v1"){
                    state.Provider="multi-v1";state.Catalog.Clear();state.Owners.Clear();state.Retry.Clear();
                    state.Checks.Clear();ResetCursor(state);state.Pause=0;
                }
                await SyncFeeds(cfg,feeds,ct);
                state.CatalogComplete=state.FeedStatuses.Count==feeds.Length&&state.FeedStatuses.Values.All(x=>x.State=="OK");
            }else if(fetchCatalog)await Catalog(cfg,ct,mode==RunMode.FullCatalog);
            Save();UpdateDashboard();
            if(catalogOnly){
                if(last=="")last=(state.CatalogComplete?"Kataloggennemgang afsluttet.":"Katalog gemt. Fortsæt fra næste side.")+(cfg.PublishDuringCatalog?$" · {created} nye STRM-filer.":" · Kun katalog. Ingen STRM-publicering.");
                return;
            }
            if(state.Provider!=ConfiguredProvider(cfg)){last="Kør katalogsynkronisering for de gemte kilder først.";return;}
            if(!Uri.TryCreate(cfg.LocalUrl,UriKind.Absolute,out var local)||local.Scheme!="http"||local.Host!="127.0.0.1"||local.UserInfo!=""||local.Query!=""||local.Fragment!="")throw new InvalidDataException("Angiv Jellyfins lokale HTTP-adresse med 127.0.0.1.");
            var prefix=local.AbsoluteUri.TrimEnd('/')+"/WebKilder/Play/";
            foreach(var folder in LibraryFolders(cfg).Values)Directory.CreateDirectory(folder);
            var allowed=cfg.UseMultipleSources?FeedCatalog.ParseSources(cfg.CatalogSources).Select(x=>x.Id).ToHashSet():null;
            var published=state.Paths.Keys.Select(k=>k.Split('-',2)[0]).ToHashSet(StringComparer.Ordinal);
            var items=state.Catalog.Values.Where(e=>(e.Show?cfg.Shows:e.Other?cfg.Other:cfg.Movies)
                &&(!cfg.UseMultipleSources||state.Owners.TryGetValue(e.Id,out var owner)&&allowed!.Contains(owner)&&Matches(CategoryOf(e),cfg))
                &&Eligible(mode,e.Checked,state.Retry.GetValueOrDefault(e.Id),published.Contains(e.Id)&&!state.Unverified.Contains(e.Id),Now))
                .OrderBy(e=>state.Retry.TryGetValue(e.Id,out var retry)?retry.NextAttempt:e.Checked).ThenBy(e=>e.Id).ToArray();
            var directOnly=cfg.UseMultipleSources||(items.Length>0&&items.All(IsDirectCatalogEntry));
            if(directOnly){
                items=SelectFairBatch(items.Where(IsDirectCatalogEntry).ToArray(),cfg,e=>state.Owners.GetValueOrDefault(e.Id,"Enkeltkilde"));
            }else items=items.Take(25).ToArray();
            if(items.Length==0){last="Ingen titler klar til denne handling.";return;}
            if(directOnly){
                await ImportDirectWorkers(items,cfg,progress,ct);
                return;
            }
            int i=0,rejections=0;
            foreach(var e in items){
                ct.ThrowIfCancellationRequested();
                if(state.Pause>Now&&!e.Id.StartsWith("mp")){last="Afspilleren er på pause efter HTTP 422.";break;}
                message=$"Tester {++i}/{items.Length} · {e.Title}\n{state.Catalog.Count} i kataloget · {created} nye filer · {failed} fejl";
                percent=100d*i/(items.Length+1); progress?.Report(percent); UpdateDashboard();
                e.Checked=Now;
                Interlocked.Increment(ref activeImportWorkers);
                try{
                    int priorFailed=failed;
                    await Import(e,cfg,prefix,ct);rejections=0;
                    if(failed>priorFailed)RememberFailure(e,last);else state.Retry.Remove(e.Id);
                }
                catch(OperationCanceledException) when(ct.IsCancellationRequested){e.Checked=0;throw;}
                catch(Exception ex) when(!ct.IsCancellationRequested){
                    last=Error(ex);failed++;e.Checked=Now-601200;RememberFailure(e,last);
                    if(last=="HTTP 422"&&++rejections>=2){state.Pause=Now+1800;last="HTTP 422 · pause i 30 minutter";break;}
                }
                finally{Interlocked.Decrement(ref activeImportWorkers);}
                if(i%5==0)Save();
                await Task.Delay(1500,ct);
            }
            percent=100; progress?.Report(100);
        }catch(OperationCanceledException) when(ct.IsCancellationRequested){last="Stoppet efter ønske.";}
        catch(Exception e){last=Error(e);failed++;}
        finally{
            try{
                message=state.Summary=$"{DateTime.Now:g} · {ModeLabel(mode)} · {(ct.IsCancellationRequested?"Stoppet":failed>0?"Afsluttet med fejl":"Afsluttet")}\nKatalog {state.Catalog.Count} · tilføjet {added} · fjernet {removed} · nye links {links}\nBibliotek {state.Paths.Count} · nye filer {created} · opdateret {changed} · fejl {failed}\n{last}";
                state.History.Insert(0,new SyncReport(started,DateTimeOffset.UtcNow,ct.IsCancellationRequested,added,removed,created,changed,failed));
                if(state.History.Count>10)state.History.RemoveRange(10,state.History.Count-10);
                RefreshSubtitleOverview();
                if(mode!=RunMode.LibraryAudit)AuditLibraries(cfg,false);
                Save();
                QueuePublicationScan(cfg,true);
            }catch(Exception ex){message+="\n"+Error(ex);}
            lock(gate){active.Dispose();active=null;publicationLibrary=null;ClearActiveLanes();UpdateDashboard();}
        }
    }
}
