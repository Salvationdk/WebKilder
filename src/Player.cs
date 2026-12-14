using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Collections.Concurrent;
using static WebKilder.Source;
namespace WebKilder;

internal record Track(int Season,int Ep,string Url,int Original,string Subtitle);
internal record Route(string Url,string Prefix);
internal partial class Engine {
    readonly ConcurrentDictionary<string,Route> routes=new();
    readonly ConcurrentQueue<string> queue=new();
    static string Media(string url){
        if(!Check(url).Host.EndsWith(".interkh.com",StringComparison.Ordinal))throw new InvalidDataException("Ukendt mediedomæne.");
        return url;
    }
    static JsonElement Field(string raw,string field){
        var m=Regex.Match(raw,@"\b"+field+@"\s*:\s*(?=[\[{])");
        if(!m.Success)return default;
        var reader=new Utf8JsonReader(Encoding.UTF8.GetBytes(raw[(m.Index+m.Length)..]));
        using var doc=JsonDocument.ParseValue(ref reader);
        return doc.RootElement.Clone();
    }
    static int Original(JsonElement audio){
        if(audio.ValueKind==JsonValueKind.Object&&audio.TryGetProperty("names",out var a)){
            int i=0;foreach(var n in a.EnumerateArray()){
                if(Regex.IsMatch(n.ToString(),"original|оригинал|оригінал",RegexOptions.IgnoreCase))return i;
                i++;
            }
        }
        return -1;
    }
    static string Danish(JsonElement cc){
        if(cc.ValueKind==JsonValueKind.Array)foreach(var row in cc.EnumerateArray())
            if(row.TryGetProperty("name",out var n)&&Regex.IsMatch(n.ToString(),@"^(da|dk|dan|danish|dansk|дат\w*|данськ\w*)\b",RegexOptions.IgnoreCase)&&row.TryGetProperty("url",out var u))return u.ToString();
        return "";
    }
    internal static List<Track> ParsePlayer(string raw,bool series){
        List<Track> result=[];
        if(series){
            var seasons=Field(raw,"seasons");
            if(seasons.ValueKind==JsonValueKind.Array)foreach(var s in seasons.EnumerateArray()){
                if(s.TryGetProperty("blocked",out var blocked)&&blocked.ValueKind==JsonValueKind.True)continue;
                if(!int.TryParse(s.GetProperty("season").ToString(),out var sn)||!s.TryGetProperty("episodes",out var eps))continue;
                foreach(var ep in eps.EnumerateArray()){
                    if(!ep.TryGetProperty("hls",out var hls)||!int.TryParse(ep.GetProperty("episode").ToString(),out var en))continue;
                    ep.TryGetProperty("audio",out var audio);ep.TryGetProperty("cc",out var cc);
                    if(hls.ToString().StartsWith("https://",StringComparison.Ordinal))result.Add(new(sn,en,hls.ToString(),Original(audio),Danish(cc)));
                }
            }
        }else{
            foreach(Match m in Regex.Matches(raw,"""https://[\w.-]+\.interkh\.com/[^"'\s]+?/master\.m3u8(?:\?[\w=&.%-]+)?"""))
                result.Add(new(-1,-1,m.Value,Original(Field(raw,"audio")),Danish(Field(raw,"cc"))));
        }
        if(result.Count==0)throw new InvalidDataException("Ingen genkendelige videolinks.");
        return result.DistinctBy(x=>x.Url).ToList();
    }
    static async Task<List<Track>> Player(string imdb,bool series,CancellationToken ct){
        if(!Regex.IsMatch(imdb,@"^tt\d+$"))throw new InvalidDataException("IMDb-id mangler.");
        return ParsePlayer(await Text("https://api.insertunit.ws/embed/imdb/"+imdb,ct),series);
    }
    static string Resolve(string url,string link)=>Media(new Uri(new Uri(url),link.Trim()).AbsoluteUri);
    static string[] Lines(string s)=>s.Replace("\r","").Split('\n');
    static IEnumerable<string> Links(string s)=>Lines(s).Where(x=>x.Length>0&&x[0]!='#');
    static bool Video(byte[] b){
        if(b.Length<752)return false;
        for(int i=0;i+188<=b.Length;i+=188){
            if(b[i]!=71)return false;
            if((b[i+1]&64)==0||(b[i+3]&16)==0||(b[i+3]&192)!=0)continue;
            int pos=(b[i+3]&32)==0?4:5+b[i+4];
            if(pos<184&&b[i+pos]==0&&b[i+pos+1]==0&&b[i+pos+2]==1&&b[i+pos+3] is >=224 and <240)return true;
        }
        return false;
    }
    internal static async Task<string> Verify(Track t,CancellationToken ct){
        var master=await Text(Media(t.Url),ct);
        if(!master.StartsWith("#EXTM3U"))throw new InvalidDataException("Ugyldig HLS.");
        IEnumerable<string> variants=master.Contains("#EXTINF:")?[t.Url]:Links(master).Select(x=>Resolve(t.Url,x)).Take(3);
        foreach(var url in variants){
            try{
                var list=url==t.Url?master:await Text(url,ct);
                if(!list.StartsWith("#EXTM3U")||!list.Contains("#EXTINF:")||list.Contains("#EXT-X-KEY:METHOD=AES"))continue;
                if(Video(await Get(Resolve(url,Links(list).First()),ct,true)))return master;
            }catch when(!ct.IsCancellationRequested){}
        }
        throw new InvalidDataException("Ingen bekræftet TS-video.");
    }
    static bool DanishLine(string l)=>l.StartsWith("#EXT-X-MEDIA:TYPE=SUBTITLES")&&Regex.IsMatch(l,"LANGUAGE=\"(da|dan|da-DK)\"",RegexOptions.IgnoreCase);
    static async Task<string> Subtitles(string imdb,Track t,bool external,CancellationToken ct){
        async Task<string> Download(string u){
            var s=Encoding.UTF8.GetString(await Get(u,ct,false,3000000)).TrimStart('\ufeff').Replace("\r","");
            if(!Regex.IsMatch(s,@"\d\d:\d\d:\d\d[.,]\d{3}\s+-->"))return "";
            return s.StartsWith("WEBVTT")?s:"WEBVTT\n\n"+Regex.Replace(s,@"(\d\d:\d\d:\d\d),(\d{3})","$1.$2");
        }
        if(t.Subtitle!="")try{var s=await Download(Media(t.Subtitle));if(s!="")return s;}catch when(!ct.IsCancellationRequested){}
        if(!external)return "";
        var id=t.Season<0?"movie/"+imdb:$"series/{imdb}:{t.Season}:{t.Ep}";
        using var json=JsonDocument.Parse(await Text("https://opensubtitles-v3.strem.io/subtitles/"+id+".json",ct));
        int tries=0;
        foreach(var row in json.RootElement.GetProperty("subtitles").EnumerateArray()){
            if(row.GetProperty("lang").ToString() is not ("da" or "dan"))continue;
            if(t.Season>=0&&(!row.TryGetProperty("season",out var sn)||sn.ToString()!=t.Season.ToString()||!row.TryGetProperty("episode",out var en)||en.ToString()!=t.Ep.ToString()))continue;
            var url=row.GetProperty("url").ToString();
            if(!Regex.IsMatch(url,@"^https://subs\d*\.strem\.io/en/download/subencoding-stremio-utf8/src-api/file/\d+$"))continue;
            if(++tries>3)break;
            try{var s=await Download(url);if(s!="")return s;}catch when(!ct.IsCancellationRequested){}
        }
        return "";
    }
    string Register(string url,string prefix){
        var key=Hash(prefix+url)+(new Uri(url).AbsolutePath.EndsWith(".m3u8")?".m3u8":".ts");
        if(routes.TryAdd(key,new(url,prefix)))queue.Enqueue(key);
        while(routes.Count>90000&&queue.TryDequeue(out var first))routes.TryRemove(first,out _);
        return prefix+key;
    }
    internal string Rewrite(string raw,string url,string prefix,int original=-1){
        if(!raw.StartsWith("#EXTM3U"))throw new InvalidDataException("Ugyldig videoliste.");
        var lines=Lines(raw);
        var audio=lines.Where(l=>l.StartsWith("#EXT-X-MEDIA:TYPE=AUDIO")).GroupBy(l=>Regex.Match(l,"GROUP-ID=\"[^\"]+\"").Value).ToDictionary(g=>g.Key,g=>g.ToList());
        bool da=lines.Any(DanishLine);
        for(int i=0;i<lines.Length;i++){
            string l=lines[i];
            bool? pref=null;
            if(l.StartsWith("#EXT-X-MEDIA:TYPE=AUDIO")&&original>=0){
                var group=audio[Regex.Match(l,"GROUP-ID=\"[^\"]+\"").Value];
                if(group.Count>original)pref=group.IndexOf(l)==original;
            }
            if(da&&l.StartsWith("#EXT-X-MEDIA:TYPE=SUBTITLES"))pref=DanishLine(l);
            if(pref.HasValue)l=Regex.Replace(l,@",DEFAULT=(YES|NO)","")+(pref.Value?",DEFAULT=YES":",DEFAULT=NO");
            if(l.StartsWith('#'))l=Regex.Replace(l,"URI=\"([^\"]+)\"",m=>"URI=\""+Register(Resolve(url,m.Groups[1].Value),prefix)+"\"");
            else if(l.Trim().Length>0)l=Register(Resolve(url,l),prefix);
            lines[i]=l;
        }
        return string.Join('\n',lines);
    }
    public async Task<(byte[],string)> Stream(string key,CancellationToken ct){
        const string mime="application/vnd.apple.mpegurl";
        if(routes.TryGetValue(key,out var r)){
            if(key.EndsWith(".ts"))return(await Get(r.Url,ct,false,32000000),"video/mp2t");
            return(Encoding.UTF8.GetBytes(Rewrite(await Text(r.Url,ct),r.Url,r.Prefix)),mime);
        }
        if(!state.Play.TryGetValue(key,out var p))throw new InvalidDataException();
        foreach(var t in (await Player(p.Imdb,p.Season>=0,ct)).Where(x=>x.Season==p.Season&&x.Ep==p.Ep)){
            try{return(Encoding.UTF8.GetBytes(Rewrite(await Text(Media(t.Url),ct),t.Url,p.Prefix,t.Original)),mime);}
            catch when(!ct.IsCancellationRequested){}
        }
        throw new InvalidDataException("Ingen aktiv video.");
    }
}
