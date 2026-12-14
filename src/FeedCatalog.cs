using System.Text.RegularExpressions;
using System.Xml.Linq;
using static WebKilder.Source;

namespace WebKilder;
internal record Feed(string Id,string Name,string Format,string Url);
internal record FeedStatus(string Id,string Name,string Format,int Titles,long LastChecked,string State);
internal record RetryEntry(string Id,string Title,int Attempts,long NextAttempt,string Reason);
internal record SubtitlePending(string Title,long FirstSeen,long LastChecked);
internal record PendingTitle(string Title,string Source,string Category);
internal static class FeedCatalog{
    // One feed per line: label | html or m3u | public HTTPS catalog address.
    // These adapters import direct media explicitly exposed by the authorized catalog owner.
    internal static Feed[] ParseSources(string? text){
        var feeds=new List<Feed>();
        foreach(var line in (text??"").Split('\n',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)){
            var parts=line.Split('|',3,StringSplitOptions.TrimEntries);
            if(parts.Length!=3||parts[0].Length==0||parts[0].Length>100||parts[1] is not ("html" or "m3u" or "json"))
                throw new InvalidDataException("Brug navn | html, m3u eller json | HTTPS-adresse.");
            var url=Check(parts[2]);
            var id=Hash(parts[1]+"|"+url.AbsoluteUri);
            if(feeds.Any(x=>x.Id==id))throw new InvalidDataException("Samme katalog er angivet flere gange.");
            feeds.Add(new(id,parts[0],parts[1],url.AbsoluteUri));
            if(feeds.Count>20)throw new InvalidDataException("Maksimalt 20 kataloger i denne beta.");
        }
        if(feeds.Count==0)throw new InvalidDataException("Tilføj mindst ét katalog.");
        return feeds.ToArray();
    }
    internal static async Task<List<Entry>> Read(Feed feed,CancellationToken ct){
        var root=Check(feed.Url);
        var text=System.Text.Encoding.UTF8.GetString(await Get(feed.Url,ct,authorizedDirect:true)).TrimStart('\ufeff');
        var rows=feed.Format switch{"html"=>Direct(root,text).Items,"json"=>DirectMedia.ParseJson(root,text),_=>ParseM3u(root,text)};
        if(rows.Count==0)throw new InvalidDataException("Ingen direkte medietitler fundet.");
        return rows.Select(e=>e with{Id="mp"+Hash(feed.Id+"|"+e.Id)[..24]}).ToList();
    }
    internal static List<Entry> ParseM3u(Uri root,string text){
        if(!text.TrimStart().StartsWith("#EXTM3U",StringComparison.OrdinalIgnoreCase)||text.Split('\n').Any(l=>l.TrimStart().StartsWith("#EXT-X-",StringComparison.OrdinalIgnoreCase)))throw new InvalidDataException("Forventet et M3U-titelkatalog, ikke en HLS-afspilningsliste.");
        var rows=new Dictionary<string,Entry>();
        string? title=null;string genre="";
        foreach(var raw in text.Split('\n')){
            var line=raw.Trim();
            if(line.StartsWith("#EXTINF:",StringComparison.OrdinalIgnoreCase)){
                var match=Regex.Match(line,",([^\\r\\n]+)$");
                title=match.Success?match.Groups[1].Value.Trim():null;
                genre=Regex.Match(line,"group-title=\"([^\"]*)\"",RegexOptions.IgnoreCase).Groups[1].Value;
                continue;
            }
            if(line.Length==0||line.StartsWith('#'))continue;
            var name=title;title=null;
            if(string.IsNullOrWhiteSpace(name)||!DirectMedia.TryAddress(root,line,out var uri))continue;
            var episode=Regex.Match(name,@"(?i)\bS(\d{1,3})E(\d{1,4})\b");
            var id="mp"+Hash(root.Host+"|"+name.ToUpperInvariant())[..24];
            if(rows.TryGetValue(id,out var previous)){if(!previous.Alternatives.Contains(uri.AbsoluteUri)&&previous.Url!=uri.AbsoluteUri)previous.Alternatives.Add(uri.AbsoluteUri);continue;}
            rows[id]=new(id,episode.Success?name[..episode.Index].TrimEnd(' ','.','-'):name,"",uri.AbsoluteUri,episode.Success,genre,episode.Success?int.Parse(episode.Groups[1].Value):-1,episode.Success?int.Parse(episode.Groups[2].Value):-1);
        }
        return rows.Values.ToList();
    }
}
internal partial class Engine{
    async Task SyncFeeds(Settings cfg,Feed[] feeds,CancellationToken ct){
        var prefs=Hash(System.Text.Json.JsonSerializer.Serialize(new{cfg.CategoryMode,cfg.SelectedCategories,cfg.Movies,cfg.Shows,cfg.Other,cfg.ByGenre,cfg.MoviesPath,cfg.ShowsPath,cfg.OtherPath,cfg.WriteNfo}));
        if(state.Preferences!=prefs){foreach(var item in state.Catalog.Values)item.Checked=0;state.Retry.Clear();state.Preferences=prefs;}
        var enabled=feeds.Select(f=>f.Id).ToHashSet();
        // Removed feeds are no longer in the active catalog, but their published files are untouched.
        foreach(var id in state.Owners.Where(kv=>!enabled.Contains(kv.Value)).Select(kv=>kv.Key).ToArray()){
            state.Catalog.Remove(id);state.Owners.Remove(id);state.Retry.Remove(id);
        }
        foreach(var id in state.FeedStatuses.Keys.Where(id=>!enabled.Contains(id)).ToArray())state.FeedStatuses.Remove(id);
        await FetchFeedsWithWorkers(feeds,cfg,ct);
    }
    internal static long RetryDelay(int attempts)=>Math.Min(86400L,3600L*(1L<<Math.Clamp(attempts-1,0,5)));
    void RememberFailure(Entry e,string reason){
        int attempts=Math.Min(1000,state.Retry.TryGetValue(e.Id,out var old)?old.Attempts+1:1);
        state.Retry[e.Id]=new(e.Id,e.Title,attempts,Now+RetryDelay(attempts),reason);
    }
    public bool RequestRetry(Settings cfg,MediaBrowser.Controller.Library.ILibraryManager? library)=>RequestRun(cfg,library,RunMode.RetryFailed);
    PendingTitle[] UnpublishedTitles(){
        var published=state.Paths.Keys.Select(k=>k.Split('-',2)[0]).ToHashSet(StringComparer.Ordinal);
        return state.Catalog.Values.Where(e=>!published.Contains(e.Id))
            .OrderBy(e=>e.Title).ThenBy(e=>e.Id).Select(e=>new PendingTitle(e.Title,state.Owners.TryGetValue(e.Id,out var owner)&&state.FeedStatuses.TryGetValue(owner,out var status)?status.Name:"Tidligere katalog",CategoryOf(e))).ToArray();
    }
    internal static XElement BuildNfo(Entry e)=>new(e.Show?"tvshow":"movie",new XElement("title",e.Title),Regex.IsMatch(e.Year,@"^\d{4}$")?new XElement("year",e.Year):null);
    void TryWriteNfo(string dest,Entry e,int season,int ep){
        if(e.Other)return;
        try{
            var path=season>=0?Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(dest)!)!,"tvshow.nfo"):Path.ChangeExtension(dest,"nfo");
            if(File.Exists(path))return;
            using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            BuildNfo(e).Save(output);changed++;
        }catch(IOException){}catch(UnauthorizedAccessException){}
    }
}
