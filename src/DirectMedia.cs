using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
namespace WebKilder;

internal record MediaAttempt(string Id,string Format,string State,string Detail,long Checked);
internal record MediaValidation(bool Valid,string Detail);
internal record MediaSummary(int Mp4Titles,int HlsTitles,int Addresses,int FormatChecked,int FailedChecks);

internal static class DirectMedia{
    internal static string Format(Uri uri)=>Path.GetExtension(uri.AbsolutePath).ToLowerInvariant() switch{".mp4"=>"MP4",".m3u8"=>"HLS",_=>"Ukendt"};
    internal static bool TryAddress(Uri origin,string raw,out Uri uri){
        uri=null!;
        if(!Uri.TryCreate(origin,raw,out var candidate)||candidate.Host!=origin.Host||candidate.Scheme!="https"||!candidate.IsDefaultPort||candidate.UserInfo!=""||candidate.Fragment!=""||Format(candidate)=="Ukendt")return false;
        try{uri=Source.Check(candidate.AbsoluteUri);return true;}catch(InvalidDataException){return false;}
    }
    internal static Uri[] Candidates(Entry e){
        if(!e.Id.StartsWith("mp",StringComparison.Ordinal)||!Uri.TryCreate(e.Url,UriKind.Absolute,out var root))return [];
        return new[]{e.Url}.Concat(e.Alternatives).Distinct(StringComparer.Ordinal).Select(u=>TryAddress(root,u,out var address)?address:null).OfType<Uri>().ToArray();
    }
    internal static MediaValidation InspectHls(string text){
        var lines=text.TrimStart('\ufeff').Split('\n').Select(l=>l.Trim()).Where(l=>l.Length>0).ToArray();
        if(lines.Length==0||lines[0]!="#EXTM3U")return new(false,"Ugyldigt HLS-manifest.");
        if(lines.Any(l=>l.StartsWith("#EXT-X-KEY:",StringComparison.OrdinalIgnoreCase)&&!l.Contains("METHOD=NONE",StringComparison.OrdinalIgnoreCase))
            ||lines.Any(l=>l.StartsWith("#EXT-X-SESSION-KEY:",StringComparison.OrdinalIgnoreCase)))return new(false,"Beskyttet HLS er ikke understøttet.");
        if(lines.Any(l=>l.StartsWith("#EXT-X-STREAM-INF:",StringComparison.OrdinalIgnoreCase)))return new(true,"HLS-mastermanifest; afspilning ikke testet.");
        if(lines.Any(l=>l.StartsWith("#EXTINF:",StringComparison.OrdinalIgnoreCase))&&lines.Contains("#EXT-X-ENDLIST")&&lines.Any(l=>!l.StartsWith('#')))return new(true,"Afsluttet HLS-medieplayliste; segmenter ikke testet.");
        return new(false,"HLS uden afsluttet VOD-playliste eller medieindhold.");
    }
    internal static bool IsMp4Sample(byte[] bytes)=>bytes.Length>=12&&bytes.AsSpan(4,4).SequenceEqual("ftyp"u8);
    internal static async Task<MediaValidation> Validate(Uri uri,CancellationToken ct){
        if(Format(uri)=="MP4")return IsMp4Sample(await Source.Get(uri.AbsoluteUri,ct,true,authorizedDirect:true))?new(true,"MP4-header bekræftet; afspilning ikke testet."):new(false,"MP4-header mangler.");
        if(Format(uri)!="HLS")return new(false,"Ukendt medieformat.");
        var text=Encoding.UTF8.GetString(await Source.Get(uri.AbsoluteUri,ct,limit:1000000,authorizedDirect:true));
        // Preserve the master URL. Do not select or proxy variants, segments, keys, audio or subtitles.
        return InspectHls(text);
    }
    // Documented generic JSON contract, not an adapter for an undocumented proprietary service.
    internal static List<Entry> ParseJson(Uri root,string text){
        using var doc=JsonDocument.Parse(text);
        if(doc.RootElement.ValueKind!=JsonValueKind.Object||!doc.RootElement.TryGetProperty("items",out var items)||items.ValueKind!=JsonValueKind.Array)throw new InvalidDataException("JSON kræver et items-array.");
        var result=new Dictionary<string,Entry>();
        foreach(var item in items.EnumerateArray()){
            if(item.ValueKind!=JsonValueKind.Object)continue;
            string Str(string key)=>item.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString()??"":"";
            int Num(string key)=>item.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.Number&&v.TryGetInt32(out int n)?n:-1;
            var title=Str("title").Trim();var externalId=Str("id").Trim();var type=Str("type").ToLowerInvariant();var season=Num("season");var ep=Num("episode");
            if(title.Length==0||title.Length>500||externalId.Length==0||externalId.Length>200||type is not ("movie" or "episode" or "other")||type=="episode"&&(season<0||ep<0))continue;
            if(!item.TryGetProperty("mediaUrls",out var urls)||urls.ValueKind!=JsonValueKind.Array)continue;
            var valid=urls.EnumerateArray().Where(v=>v.ValueKind==JsonValueKind.String).Take(20).Select(v=>TryAddress(root,v.GetString()??"",out var u)?u.AbsoluteUri:null).OfType<string>().Distinct().ToArray();
            if(valid.Length==0)continue;
            var id="mp"+Source.Hash(root.Host+"|"+type+"|"+externalId+"|"+season+"|"+ep)[..24];
            if(result.TryGetValue(id,out var prior)){foreach(var url in valid)if(prior.Url!=url&&!prior.Alternatives.Contains(url))prior.Alternatives.Add(url);continue;}
            var year=Str("year");if(year.Length!=4||!year.All(char.IsDigit))year="";
            result[id]=new Entry(id,title,year,valid[0],type=="episode",Str("genre"),type=="episode"?season:-1,type=="episode"?ep:-1,type=="other"){Alternatives=valid.Skip(1).ToList()};
        }
        return result.Values.ToList();
    }
}
internal partial class Engine{
    MediaSummary MediaOverview(){
        int mp4=0,hls=0,addresses=0,checkedCount=0,errors=0;
        foreach(var e in state.Catalog.Values){
            var urls=DirectMedia.Candidates(e);
            if(urls.Any(u=>DirectMedia.Format(u)=="MP4"))mp4++;
            if(urls.Any(u=>DirectMedia.Format(u)=="HLS"))hls++;
            addresses+=urls.Length;
            var hashes=urls.Select(u=>Source.Hash(u.AbsoluteUri)).ToHashSet();
            foreach(var attempt in state.MediaAttempts.GetValueOrDefault(e.Id,[]).Where(a=>hashes.Contains(a.Id))){
                if(attempt.State=="Kontrolleret format")checkedCount++;else errors++;
            }
        }
        return new(mp4,hls,addresses,checkedCount,errors);
    }
}
