using System.Collections.Concurrent;
using MediaBrowser.Controller.Library;
using static WebKilder.Source;

namespace WebKilder;
internal enum RunMode { Normal, FullCatalog, ContinueCatalog, ImportMissing, RetryFailed, ResetCatalog, SubtitleInventory, PublishCatalog, LibraryAudit, PlaybackTest }
internal record CatalogTypes(int Films,int Series,int Episodes,int Other);
internal record CatalogRow(string Title,string Source,string Category,string Type,bool Published,string Status,int MediaLinks=0,int CheckedLinks=0,string Formats="");
internal record FeedFetch(List<Entry>? Items,string Error,bool Paused=false,bool RateLimited=false);
internal record DirectCheck(string? Url,string Error,bool Paused=false,bool RateLimited=false,MediaAttempt[]? Attempts=null);
internal partial class Engine{
    RunMode currentMode;
    int activeCatalogWorkers,activeImportWorkers;
    internal static int WorkerLimit(int requested)=>Math.Clamp(requested,1,16);
    internal static string SectionLabel(int section)=>section switch{0=>"Hovedkatalog",1=>"Film",2=>"Serier",3=>"Anime",4=>"Koreansk",5=>"Vivamax",6=>"Populært",7=>"Topliste",_=>"Katalog"};
    internal static string ModeLabel(RunMode mode)=>mode switch{
        RunMode.FullCatalog=>"Fuld kataloggennemgang",RunMode.ContinueCatalog=>"Fortsæt katalog",RunMode.ImportMissing=>"Importér manglende",RunMode.RetryFailed=>"Genforsøg",RunMode.ResetCatalog=>"Nulstil katalog",RunMode.SubtitleInventory=>"Undertekstoversigt",RunMode.PublishCatalog=>"Skriv katalog til bibliotek",RunMode.LibraryAudit=>"Kontrollér biblioteksmapper",RunMode.PlaybackTest=>"Test Jellyfin-afspilningskæden",_=>"Automatisk synkronisering"};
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
            var urls=DirectMedia.Candidates(e);var checkedLinks=state.MediaAttempts.GetValueOrDefault(e.Id,[]).Count(a=>a.State=="Kontrolleret format"&&urls.Any(u=>Hash(u.AbsoluteUri)==a.Id));
            return new CatalogRow(title,source,CategoryOf(e),KindOf(e),p,statusText,urls.Length,checkedLinks,string.Join(" / ",urls.Select(DirectMedia.Format).Distinct()));
        }).ToArray();
    }
    internal static CatalogRow[] FilterCatalog(CatalogRow[] rows,string? type,string? query){
        var term=(query??"").Trim();if(term.Length>200)term=term[..200];
        return rows.Where(r=>(string.IsNullOrWhiteSpace(type)||string.Equals(type,r.Type,StringComparison.OrdinalIgnoreCase))&&(term.Length==0||r.Title.Contains(term,StringComparison.OrdinalIgnoreCase)||r.Source.Contains(term,StringComparison.OrdinalIgnoreCase))).ToArray();
    }
    public bool RequestRun(Settings cfg,ILibraryManager? library,RunMode mode){
        lock(gate){if(active!=null)return false;_=Run(cfg,library,null,CancellationToken.None,mode);return true;}
    }
    internal static bool IsRateLimit(string error)=>error=="HTTP 429";
    async Task FetchFeedsWithWorkers(Feed[] feeds,Settings cfg,CancellationToken ct){
        var mergeGate=new object();
        var cooldowns=state.HostPause.ToDictionary(x=>x.Key,x=>x.Value,StringComparer.OrdinalIgnoreCase);
        catalogCapacity=CatalogConcurrency(cfg,feeds);
        message="Henter "+feeds.Length+" kataloger · maks. "+catalogCapacity+" workers";
        UpdateDashboard();
        await Parallel.ForEachAsync(feeds.GroupBy(x=>Check(x.Url).Host,StringComparer.OrdinalIgnoreCase),
            new ParallelOptions{MaxDegreeOfParallelism=catalogCapacity,CancellationToken=ct},async(group,token)=>{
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
                            if(ShouldPublishDuringCatalog(cfg,currentMode))PublishCatalogEntries(cfg,items,token);
                        }else{
                            if(!result.Paused)failed++;
                            last=result.Error;
                            state.FeedStatuses[feed.Id]=new(feed.Id,feed.Name,feed.Format,state.Owners.Values.Count(x=>x==feed.Id),Now,result.Error);
                        }
                        Save();QueuePublicationScan(cfg);UpdateDashboard();
                    }
                }
            });
    }
    static async Task<DirectCheck> VerifyDirect(Entry entry,CancellationToken ct){
        var attempts=new List<MediaAttempt>();
        string error="Ingen gyldig direkte medieadresse.";
        var origin=Check(entry.Url);
        foreach(var url in new[]{entry.Url}.Concat(entry.Alternatives).Distinct(StringComparer.Ordinal).Take(20)){
            if(!DirectMedia.TryAddress(origin,url,out var uri))continue;
            var format=DirectMedia.Format(uri);
            try{
                var result=await DirectMedia.Validate(uri,ct);
                attempts.Add(new(Hash(uri.AbsoluteUri),format,result.Valid?"Kontrolleret format":"Afvist",result.Detail,Now));
                if(result.Valid)return new(uri.AbsoluteUri,"",Attempts:attempts.ToArray());
                error=result.Detail;
            }catch(Exception ex) when(!ct.IsCancellationRequested){
                error=Error(ex);attempts.Add(new(Hash(uri.AbsoluteUri),format,"Fejl",error,Now));
                if(IsRateLimit(error)||error is "HTTP 401" or "HTTP 403")return new(null,error,false,IsRateLimit(error),attempts.ToArray());
            }
        }
        return new(null,error,Attempts:attempts.ToArray());
    }
    async Task ImportDirectWorkers(Entry[] items,Settings cfg,IProgress<double>? progress,CancellationToken ct){
        var jobs=items.Select(e=>new ImportJob(e,state.Owners.GetValueOrDefault(e.Id,"Enkeltkilde"),Check(e.Url).Host,LaneOf(e))).ToArray();
        var remaining=jobs.ToList();
        var done=new Dictionary<(string,string),int>();
        var errors=new Dictionary<(string,string),int>();
        var blocked=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var host in jobs.Select(j=>j.Host).Distinct(StringComparer.OrdinalIgnoreCase))
            if(state.HostPause.GetValueOrDefault(host)>Now)blocked.Add(host);
        int processed=0;
        importCapacity=ImportConcurrency(cfg,jobs);
        while(remaining.Count>0){
            ct.ThrowIfCancellationRequested();
            var wave=PlanWave(remaining,cfg,blocked,importCapacity);
            if(wave.Length==0){last="Resterende titler afventer kildepause.";break;}
            SetLaneStatus(jobs,remaining,wave,done,errors,blocked);
            message=$"Validerer film og serier · {processed}/{jobs.Length} · {wave.Length} workers";
            UpdateDashboard();
            var results=await Task.WhenAll(wave.Select(async job=>{
                Interlocked.Increment(ref activeImportWorkers);
                try{return (Job:job,Result:await VerifyDirect(job.Entry,ct));}
                finally{Interlocked.Decrement(ref activeImportWorkers);}
            }));
            foreach(var (job,result) in results){
                var entry=job.Entry;
                var key=(job.Provider,job.Lane);
                remaining.Remove(job);
                entry.Checked=Now;
                if(result.Attempts!=null)state.MediaAttempts[entry.Id]=result.Attempts;
                if(result.RateLimited){
                    blocked.Add(job.Host);
                    state.HostPause[job.Host]=Now+1800;
                }
                try{
                    if(result.Url==null)throw new InvalidDataException(result.Error);
                    Publish(cfg,entry,CategoryOf(entry),entry.Season,entry.Episode,result.Url,"");
                    state.Retry.Remove(entry.Id);state.Unverified.Remove(entry.Id);
                    done[key]=done.GetValueOrDefault(key)+1;
                }catch(Exception ex) when(!ct.IsCancellationRequested){
                    last=Error(ex);failed++;RememberFailure(entry,last);
                    errors[key]=errors.GetValueOrDefault(key)+1;
                }
                processed++;
            }
            percent=100d*processed/jobs.Length;progress?.Report(percent);
            Save();QueuePublicationScan(cfg);
            SetLaneStatus(jobs,remaining,[],done,errors,blocked);
            UpdateDashboard();
        }
        SetLaneStatus(jobs,remaining,[],done,errors,blocked);
    }
}
