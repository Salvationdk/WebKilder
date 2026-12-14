using System.Collections.Concurrent;
using MediaBrowser.Controller.Library;
using static WebKilder.Source;

namespace WebKilder;
internal enum RunMode { Normal, FullCatalog, ContinueCatalog, ImportMissing, RetryFailed, ResetCatalog, SubtitleInventory, PublishCatalog, LibraryAudit }
internal record CatalogTypes(int Films,int Series,int Episodes,int Other);
internal record CatalogRow(string Title,string Source,string Category,string Type,bool Published,string Status);
internal record FeedFetch(List<Entry>? Items,string Error,bool Paused=false,bool RateLimited=false);
internal record DirectCheck(string? Url,string Error,bool Paused=false,bool RateLimited=false);
internal partial class Engine{
    RunMode currentMode;
    int activeCatalogWorkers,activeImportWorkers;
    internal static int WorkerLimit(int requested)=>Math.Clamp(requested,1,4);
    internal static string SectionLabel(int section)=>section switch{0=>"Hovedkatalog",1=>"Film",2=>"Serier",3=>"Anime",4=>"Koreansk",5=>"Vivamax",6=>"Populært",7=>"Topliste",_=>"Katalog"};
    internal static string ModeLabel(RunMode mode)=>mode switch{
        RunMode.FullCatalog=>"Fuld kataloggennemgang",RunMode.ContinueCatalog=>"Fortsæt katalog",RunMode.ImportMissing=>"Importér manglende",RunMode.RetryFailed=>"Genforsøg",RunMode.ResetCatalog=>"Nulstil katalog",RunMode.SubtitleInventory=>"Undertekstoversigt",RunMode.PublishCatalog=>"Skriv katalog til bibliotek",RunMode.LibraryAudit=>"Kontrollér biblioteksmapper",_=>"Automatisk synkronisering"};
    internal static void ResetCursor(State s){s.Section=0;s.Page=1;s.Seen.Clear();s.PagesInPass=0;s.CatalogComplete=false;}
    static string ConfiguredProvider(Settings cfg){
        if(cfg.UseMultipleSources)return "multi-v1";
        var u=Check(cfg.Source.Trim());return Flix(u)?"flix":Hash(u.AbsoluteUri);
    }
    internal static bool Eligible(RunMode mode,long checkedAt,RetryEntry? retry,bool published,long now){
        if(mode==RunMode.RetryFailed)return retry!=null&&retry.NextAttempt<=now;
        if(mode==RunMode.ImportMissing&&published)return false;
        if(retry!=null)return retry.NextAttempt<=now;
        return checkedAt<now-604800;
    }
    internal static string KindOf(Entry e)=>e.Other?"Andet":e.Show?(e.Season>=0?"Afsnit":"Serie"):"Film";
    internal static CatalogTypes CountTypes(IEnumerable<Entry> entries){
        int films=0,series=0,episodes=0,other=0;
        foreach(var e in entries)switch(KindOf(e)){case "Film":films++;break;case "Serie":series++;break;case "Afsnit":episodes++;break;default:other++;break;}
        return new(films,series,episodes,other);
    }
    CatalogRow[] CatalogRows(){
        var published=state.Paths.Keys.Select(k=>k.Split('-',2)[0]).ToHashSet(StringComparer.Ordinal);
        return state.Catalog.Values.OrderBy(e=>e.Title).ThenBy(e=>e.Id).Select(e=>{
            bool p=published.Contains(e.Id);
            var title=e.Title+(e.Season>=0?$" S{e.Season:00}E{e.Episode:00}":e.Year.Length>0?$" ({e.Year})":"");
            var source=state.Owners.TryGetValue(e.Id,out var owner)&&state.FeedStatuses.TryGetValue(owner,out var status)?status.Name:"Enkeltkilde";
            var statusText=state.Retry.TryGetValue(e.Id,out var retry)?"Fejl: "+retry.Reason:p?(state.Unverified.Contains(e.Id)?"STRM skrevet – ikke afspilningstestet":"Publiceret"):e.Id.StartsWith("mp")?"Afventer STRM":"Afventer direkte medieadresse";
            return new CatalogRow(title,source,CategoryOf(e),KindOf(e),p,statusText);
        }).ToArray();
    }
    internal static CatalogRow[] FilterCatalog(CatalogRow[] rows,string? type,string? query){
        var term=(query??"").Trim();if(term.Length>200)term=term[..200];
        return rows.Where(r=>(string.IsNullOrWhiteSpace(type)||string.Equals(type,r.Type,StringComparison.OrdinalIgnoreCase))&&(term.Length==0||r.Title.Contains(term,StringComparison.OrdinalIgnoreCase)||r.Source.Contains(term,StringComparison.OrdinalIgnoreCase))).ToArray();
    }
    public bool RequestRun(Settings cfg,ILibraryManager? library,RunMode mode){
        lock(gate){if(active!=null)return false;_=Run(cfg,library,null,CancellationToken.None,mode);return true;}
    }
    static bool IsRateLimit(string error)=>error is "HTTP 429" or "HTTP 422";
    async Task FetchFeedsWithWorkers(Feed[] feeds,Settings cfg,CancellationToken ct){
        var mergeGate=new object();
        var cooldowns=state.HostPause.ToDictionary(x=>x.Key,x=>x.Value,StringComparer.OrdinalIgnoreCase);
        message="Henter "+feeds.Length+" kataloger · maks. "+WorkerLimit(cfg.CatalogWorkers)+" workers";
        UpdateDashboard();
        await Parallel.ForEachAsync(feeds.GroupBy(x=>Check(x.Url).Host,StringComparer.OrdinalIgnoreCase),
            new ParallelOptions{MaxDegreeOfParallelism=WorkerLimit(cfg.CatalogWorkers),CancellationToken=ct},async(group,token)=>{
                bool blocked=cooldowns.GetValueOrDefault(group.Key)>Now;
                foreach(var feed in group){
                    token.ThrowIfCancellationRequested();
                    FeedFetch result;
                    if(blocked)result=new(null,"Kilde på pause",true);
                    else{
                        Interlocked.Increment(ref activeCatalogWorkers);
                        try{result=new(await FeedCatalog.Read(feed,token),"");}
                        catch(Exception ex) when(!token.IsCancellationRequested){var error=Error(ex);blocked=IsRateLimit(error);result=new(null,error,false,blocked);}
                        finally{Interlocked.Decrement(ref activeCatalogWorkers);}
                    }
                    lock(mergeGate){
                        if(result.RateLimited)state.HostPause[Check(feed.Url).Host]=Now+1800;
                        if(result.Items is {} items){
                            foreach(var item in items){
                                if(state.Catalog.TryGetValue(item.Id,out var old)){item.Checked=old.Url==item.Url?old.Checked:0;if(old.Url!=item.Url)state.Retry.Remove(item.Id);}
                                else added++;
                                state.Catalog[item.Id]=item;state.Owners[item.Id]=feed.Id;
                            }
                            state.FeedStatuses[feed.Id]=new(feed.Id,feed.Name,feed.Format,items.Count,Now,"OK");
                            if(cfg.PublishDuringCatalog&&currentMode==RunMode.Normal)PublishCatalogEntries(cfg,items,token);
                        }else{
                            if(!result.Paused)failed++;
                            last=result.Error;
                            state.FeedStatuses[feed.Id]=new(feed.Id,feed.Name,feed.Format,state.Owners.Values.Count(x=>x==feed.Id),Now,result.Error);
                        }
                        Save();UpdateDashboard();
                    }
                }
            });
    }
    static async Task<DirectCheck> VerifyDirect(Entry entry,CancellationToken ct){
        string error="Ingen gyldig MP4-prøve.";
        foreach(var url in new[]{entry.Url}.Concat(entry.Alternatives)){
            try{
                var bytes=await Get(url,ct,true);
                if(bytes.Length>=100&&bytes.AsSpan(4,4).SequenceEqual("ftyp"u8))return new(url,"");
            }catch(Exception ex) when(!ct.IsCancellationRequested){
                error=Error(ex);if(IsRateLimit(error))return new(null,error,false,true);
            }
        }
        return new(null,error);
    }
    async Task ImportDirectWorkers(Entry[] items,Settings cfg,IProgress<double>? progress,CancellationToken ct){
        var results=new ConcurrentDictionary<string,DirectCheck>();
        var cooldowns=state.HostPause.ToDictionary(x=>x.Key,x=>x.Value,StringComparer.OrdinalIgnoreCase);
        message=$"Kontrollerer {items.Length} titler · maks. {WorkerLimit(cfg.ImportWorkers)} workers";
        UpdateDashboard();
        await Parallel.ForEachAsync(items.GroupBy(e=>Check(e.Url).Host,StringComparer.OrdinalIgnoreCase),
            new ParallelOptions{MaxDegreeOfParallelism=WorkerLimit(cfg.ImportWorkers),CancellationToken=ct},async(group,token)=>{
                bool blocked=cooldowns.GetValueOrDefault(group.Key)>Now;
                foreach(var entry in group){
                    token.ThrowIfCancellationRequested();
                    if(blocked){results[entry.Id]=new(null,"Kilde på pause",true);continue;}
                    Interlocked.Increment(ref activeImportWorkers);
                    try{var check=await VerifyDirect(entry,token);results[entry.Id]=check;blocked=check.RateLimited;}
                    finally{Interlocked.Decrement(ref activeImportWorkers);}
                }
            });
        // Only this loop writes STRM, NFO, retry state or catalog state. No parallel filesystem writes.
        int i=0;
        foreach(var entry in items){
            ct.ThrowIfCancellationRequested();
            var result=results[entry.Id];
            if(result.RateLimited)state.HostPause[Check(entry.Url).Host]=Now+1800;
            if(!result.Paused){
                entry.Checked=Now;
                try{
                    if(result.Url==null)throw new InvalidDataException(result.Error);
                    Publish(cfg,entry,CategoryOf(entry),entry.Season,entry.Episode,result.Url,"");
                    state.Retry.Remove(entry.Id);state.Unverified.Remove(entry.Id);
                }catch(Exception ex) when(!ct.IsCancellationRequested){last=Error(ex);failed++;RememberFailure(entry,last);}
            }else last=result.Error;
            message=$"Registrerer {++i}/{items.Length} · {entry.Title} · {created} nye filer · {failed} fejl";
            percent=100d*i/(items.Length+1);progress?.Report(percent);
            if(i%5==0)Save();
            UpdateDashboard();
        }
    }
}
