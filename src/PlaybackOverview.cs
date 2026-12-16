using System.Collections.Concurrent;
using System.Text.Json;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace WebKilder;

public sealed class PlaybackServiceRegistrator:IPluginServiceRegistrator{
    public void RegisterServices(IServiceCollection services,IServerApplicationHost host)=>services.AddHostedService<PlaybackObserver>();
}
public sealed class PlaybackObserver(ISessionManager sessions):IHostedService{
    public Task StartAsync(CancellationToken ct){sessions.PlaybackStart+=Started;sessions.PlaybackProgress+=Progress;sessions.PlaybackStopped+=Stopped;return Task.CompletedTask;}
    public Task StopAsync(CancellationToken ct){sessions.PlaybackStart-=Started;sessions.PlaybackProgress-=Progress;sessions.PlaybackStopped-=Stopped;return Task.CompletedTask;}
    void Started(object? sender,PlaybackProgressEventArgs e){try{Plugin.Current?.Engine.ObserveStart(e.PlaySessionId,e.Item?.Path,e.PlaybackPositionTicks??0);}catch{}}
    void Progress(object? sender,PlaybackProgressEventArgs e){try{if(!e.IsAutomated&&!e.IsPaused)Plugin.Current?.Engine.ObserveProgress(e.PlaySessionId,e.Item?.Path,e.PlaybackPositionTicks??0);}catch{}}
    void Stopped(object? sender,PlaybackStopEventArgs e){try{Plugin.Current?.Engine.ForgetStart(e.PlaySessionId);}catch{}}
}
internal record PublishedMedia(string Id,string Relative,string Kind,string Group);
internal record PlaybackEvidence(string Fingerprint,long At);
internal record PlaybackStartMark(string Path,string Fingerprint,long Position,long At);
internal record PlaybackOverview(int Films,int Series,int Episodes,int ImportedFilms,int ImportedSeries,int ImportedEpisodes,int Missing,int Unconfirmed,int TestStage,string TestDetail);
internal partial class Engine{
    const string TestId="mp-webkilder-playback-test";
    const string TestTitle="WebKilder test - Lokal video";
    internal static readonly Lazy<byte[]> TestMedia=new(()=>{
        using var stream=typeof(Engine).Assembly.GetManifestResourceStream("WebKilder.test-media.b64")??throw new InvalidDataException("Testmediet mangler.");
        using var reader=new StreamReader(stream);
        var bytes=Convert.FromBase64String(reader.ReadToEnd());
        if(bytes.Length<12||!bytes.AsSpan(4,4).SequenceEqual("ftyp"u8))throw new InvalidDataException("Testmediet er ugyldigt.");
        return bytes;
    });
    readonly object evidenceGate=new();
    readonly ConcurrentDictionary<string,PlaybackStartMark> starts=new();
    Dictionary<string,PlaybackEvidence> evidence=new(StringComparer.Ordinal);
    volatile PublishedMedia[] publishedInventory=[];
    volatile string testDetail="Opret testfil for at kontrollere NAS, Jellyfin-indeksering og afspilning.";
    string EvidencePath=>Path.Combine(Path.GetDirectoryName(db)!,"playback-evidence.json");
    void LoadPlaybackEvidence(){
        try{if(File.Exists(EvidencePath))evidence=JsonSerializer.Deserialize<Dictionary<string,PlaybackEvidence>>(File.ReadAllText(EvidencePath))??new();}catch{evidence=new();}
    }
    void UpdatePublishedInventory(){
        publishedInventory=state.Paths.Select(kv=>{
            var parts=kv.Value.Split(new[]{Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar},StringSplitOptions.RemoveEmptyEntries);
            var kind=state.PublishedKinds.GetValueOrDefault(kv.Key,parts.FirstOrDefault() switch{"Film"=>"Film","Serier"=>"Afsnit",_=>"Andet"});
            var group=state.PublishedGroups.GetValueOrDefault(kv.Key,kv.Key.Split('-',2)[0]);
            return new PublishedMedia(kv.Key,kv.Value,kind,group);
        }).ToArray();
    }
    static string? Fingerprint(string path){
        try{var info=new FileInfo(path);if(!info.Exists||info.Length>65536)return null;return Source.Hash(File.ReadAllText(path).Trim());}catch{return null;}
    }
    PublishedMedia? FindPublished(string path){
        var cfg=Plugin.Current.Configuration;
        foreach(var m in publishedInventory)try{if(string.Equals(ResolvePath(cfg,m.Relative),path,PathComparison))return m;}catch{}
        return null;
    }
    internal void ObserveStart(string? session,string? path,long position){
        if(string.IsNullOrEmpty(session)||string.IsNullOrEmpty(path)||!path.EndsWith(".strm",StringComparison.OrdinalIgnoreCase)||FindPublished(path)==null)return;
        var hash=Fingerprint(path);if(hash==null)return;
        if(starts.Count>=1000)foreach(var x in starts.Where(kv=>Now-kv.Value.At>86400).ToArray())starts.TryRemove(x.Key,out _);
        if(starts.Count<1000)starts[session]=new(path,hash,position,Now);
    }
    internal static bool EnoughProgress(long initial,long current,long seconds)=>seconds>=10&&current-initial>=TimeSpan.FromSeconds(10).Ticks;
    internal void ObserveProgress(string? session,string? path,long position){
        if(string.IsNullOrEmpty(session)||string.IsNullOrEmpty(path)||!starts.TryGetValue(session,out var start)||!string.Equals(start.Path,path,PathComparison)||!EnoughProgress(start.Position,position,Now-start.At))return;
        if(Fingerprint(path)!=start.Fingerprint)return;
        var item=FindPublished(path);if(item==null)return;
        lock(evidenceGate){evidence[item.Id]=new(start.Fingerprint,Now);Write(EvidencePath,JsonSerializer.Serialize(evidence));}
        starts.TryRemove(session,out _);
    }
    internal void ForgetStart(string? session){if(!string.IsNullOrEmpty(session))starts.TryRemove(session,out _);}
    // Group physical destinations, not catalog IDs. Different providers can register the same STRM.
    internal static IEnumerable<PublishedMedia[]> GroupPublishedByPath(IEnumerable<PublishedMedia> inventory,Func<string,string> resolve){
        var comparer=OperatingSystem.IsWindows()?StringComparer.OrdinalIgnoreCase:StringComparer.Ordinal;
        var groups=new Dictionary<string,List<PublishedMedia>>(comparer);
        foreach(var item in inventory){
            string? path;
            try{path=resolve(item.Relative);}catch{path=null;}
            if(path==null){yield return new[]{item};continue;}
            if(!groups.TryGetValue(path,out var group))groups[path]=group=new();
            group.Add(item);
        }
        foreach(var group in groups.Values)yield return group.OrderBy(m=>m.Id,StringComparer.Ordinal).ToArray();
    }
    internal PlaybackOverview GetPlaybackOverview(Settings cfg){
        Dictionary<string,PlaybackEvidence> marks;lock(evidenceGate)marks=new(evidence);
        int films=0,episodes=0,importedFilms=0,importedEpisodes=0,missing=0,unconfirmed=0,testStage=0;
        var series=new HashSet<string>();var importedSeries=new HashSet<string>();
        foreach(var aliases in GroupPublishedByPath(publishedInventory,r=>ResolvePath(cfg,r))){
            var m=aliases[0];
            string? hash=null;try{hash=Fingerprint(ResolvePath(cfg,m.Relative));}catch{}
            bool verified=hash!=null&&aliases.Any(a=>marks.TryGetValue(a.Id,out var mark)&&mark.Fingerprint==hash);
            if(aliases.Any(a=>a.Id==TestId)){testStage=verified?2:hash!=null?1:0;continue;}
            if(hash==null){missing++;continue;}
            if(m.Kind=="Film"){importedFilms++;if(verified)films++;}
            if(m.Kind=="Afsnit"){importedEpisodes++;importedSeries.Add(m.Group);if(verified){episodes++;series.Add(m.Group);}}
            if(!verified)unconfirmed++;
        }
        return new(films,series.Count,episodes,importedFilms,importedSeries.Count,importedEpisodes,missing,unconfirmed,testStage,testStage==2?"Jellyfin har rapporteret mindst 10 sekunders afspilningsfremdrift.":testStage==1?"Testfil findes. Åbn testfilmen fra indekset i Jellyfin og afspil i mindst 20 sekunder.":testDetail);
    }
    Task CreatePlaybackTest(Settings cfg,ILibraryManager? library,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        // This fixture never uses a remote media provider or an additional service.
        // Keep the existing test ID, so upgrading does not register duplicate test films.
        testDetail="Kontrollerer indbygget testmedie …";
        try{
            _=TestMedia.Value;
            if(!Uri.TryCreate(cfg.LocalUrl,UriKind.Absolute,out var local)||local.Scheme!="http"||local.Host!="127.0.0.1"||local.UserInfo!=""||local.Query!=""||local.Fragment!="")
                throw new InvalidDataException("Angiv Jellyfins lokale HTTP-adresse med 127.0.0.1.");
            var url=local.AbsoluteUri.TrimEnd('/')+"/WebKilder/TestMedia.mp4";
            var entry=new Entry(TestId,TestTitle,"",url);
            Publish(cfg,entry,"Test",-1,-1,url,"");
            Save();UpdatePublishedInventory();
            library?.QueueLibraryScan();
            testDetail="Indbygget testfilm skrevet. Find den i Jellyfin efter scanning.";
            last=testDetail;
        }catch(Exception ex) when(!ct.IsCancellationRequested){
            testDetail="Testfilen kunne ikke oprettes: "+Source.Error(ex);last=testDetail;failed++;
        }
        return Task.CompletedTask;
    }
}
