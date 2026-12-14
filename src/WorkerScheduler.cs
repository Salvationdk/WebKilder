namespace WebKilder;

internal record ImportJob(Entry Entry,string Provider,string Host,string Lane);
internal record LaneProgress(string Provider,string Lane,int Pending,int Active,int Completed,int Failed,int Paused);

internal partial class Engine{
    int catalogCapacity=1,importCapacity=1;
    volatile LaneProgress[] laneStatus=[];
    internal static int GlobalLimit(Settings cfg)=>Math.Clamp(cfg.GlobalWorkerCap,1,32);
    internal static int HostLimit(Settings cfg)=>Math.Clamp(cfg.WorkersPerHost,1,4);
    internal static int BatchLimit(Settings cfg)=>Math.Clamp(cfg.BatchPerProvider,10,250);
    internal static string LaneOf(Entry e)=>e.Other?"Andet":e.Show?"Serier":"Film";
    internal static int LaneLimit(Settings cfg,string lane)=>Math.Clamp(lane switch{
        "Film"=>cfg.FilmWorkersPerProvider,"Serier"=>cfg.SeriesWorkersPerProvider,_=>cfg.OtherWorkersPerProvider},1,8);
    internal static int CatalogConcurrency(Settings cfg,IEnumerable<Feed> feeds){
        int hosts=feeds.Select(f=>Source.Check(f.Url).Host).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        return Math.Max(1,Math.Min(hosts,Math.Min(GlobalLimit(cfg),cfg.AutoScaleWorkers?32:WorkerLimit(cfg.CatalogWorkers))));
    }
    internal static int ImportConcurrency(Settings cfg,IEnumerable<ImportJob> input){
        var jobs=input.ToArray();
        var laneDemand=jobs.GroupBy(j=>(j.Provider,j.Lane)).Sum(g=>Math.Min(g.Count(),LaneLimit(cfg,g.Key.Lane)));
        var hostDemand=jobs.GroupBy(j=>j.Host,StringComparer.OrdinalIgnoreCase).Sum(g=>Math.Min(g.Count(),HostLimit(cfg)));
        return Math.Max(1,Math.Min(Math.Min(laneDemand,hostDemand),Math.Min(GlobalLimit(cfg),cfg.AutoScaleWorkers?32:WorkerLimit(cfg.ImportWorkers))));
    }
    // Round-robin across providers and media types; a large film catalog cannot consume the whole batch.
    internal static Entry[] SelectFairBatch(Entry[] sorted,Settings cfg,Func<Entry,string> provider){
        var queues=sorted.GroupBy(e=>(Provider:provider(e),Lane:LaneOf(e)))
            .Select(g=>(Provider:g.Key.Provider,Queue:new Queue<Entry>(g))).ToArray();
        var counts=new Dictionary<string,int>();
        var result=new List<Entry>();
        bool advanced=true;
        while(advanced&&result.Count<1000){
            advanced=false;
            foreach(var q in queues){
                if(q.Queue.Count==0||counts.GetValueOrDefault(q.Provider)>=BatchLimit(cfg))continue;
                result.Add(q.Queue.Dequeue());counts[q.Provider]=counts.GetValueOrDefault(q.Provider)+1;advanced=true;
                if(result.Count>=1000)break;
            }
        }
        return result.ToArray();
    }
    // Shared host limits apply even when several provider configurations point at the same host.
    internal static ImportJob[] PlanWave(IEnumerable<ImportJob> remaining,Settings cfg,ISet<string> blocked,int capacity){
        var result=new List<ImportJob>();
        var lanes=new Dictionary<(string,string),int>();
        var hosts=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
        foreach(var job in remaining){
            if(blocked.Contains(job.Host))continue;
            var key=(job.Provider,job.Lane);
            if(lanes.GetValueOrDefault(key)>=LaneLimit(cfg,job.Lane)||hosts.GetValueOrDefault(job.Host)>=HostLimit(cfg))continue;
            result.Add(job);
            lanes[key]=lanes.GetValueOrDefault(key)+1;hosts[job.Host]=hosts.GetValueOrDefault(job.Host)+1;
            if(result.Count>=Math.Clamp(capacity,1,GlobalLimit(cfg)))break;
        }
        return result.ToArray();
    }
    void SetLaneStatus(ImportJob[] all,List<ImportJob> remaining,ImportJob[] activeJobs,Dictionary<(string,string),int> done,Dictionary<(string,string),int> errors,HashSet<string> blocked){
        var waiting=remaining.GroupBy(j=>(j.Provider,j.Lane)).ToDictionary(g=>g.Key,g=>g.Count(j=>!blocked.Contains(j.Host)));
        var paused=remaining.Where(j=>blocked.Contains(j.Host)).GroupBy(j=>(j.Provider,j.Lane)).ToDictionary(g=>g.Key,g=>g.Count());
        var running=activeJobs.GroupBy(j=>(j.Provider,j.Lane)).ToDictionary(g=>g.Key,g=>g.Count());
        laneStatus=all.Select(j=>(j.Provider,j.Lane)).Distinct().Select(k=>new LaneProgress(
            state.FeedStatuses.TryGetValue(k.Provider,out var s)?s.Name:k.Provider,k.Lane,
            Math.Max(0,waiting.GetValueOrDefault(k)-running.GetValueOrDefault(k)),running.GetValueOrDefault(k),
            done.GetValueOrDefault(k),errors.GetValueOrDefault(k),paused.GetValueOrDefault(k))).OrderBy(x=>x.Provider).ThenBy(x=>x.Lane).ToArray();
    }
    void ClearActiveLanes()=>laneStatus=laneStatus.Select(x=>x with{Pending=x.Pending+x.Active,Active=0}).ToArray();
}
