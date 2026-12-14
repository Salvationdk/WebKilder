using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Security.Cryptography;
namespace WebKilder;
internal record Entry(string Id,string Title,string Year,string Url,bool Show=false,string Genre="",int Season=-1,int Episode=-1,bool Other=false){
    public string Imdb {get;set;}="";
    public string ResolvedGenre {get;set;}="";
    public List<string> Alternatives {get;set;}=[];
    public long Checked {get;set;}
    public int Miss {get;set;}
}
internal record PageData(List<Entry> Items,int Total);
internal static partial class Source {
    public static string Hash(string s)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();
    public static string Error(Exception e)=>e switch{HttpRequestException h=>"HTTP "+(h.StatusCode is {} c?((int)c).ToString():"forbindelsesfejl"),OperationCanceledException=>"Afbrudt eller timeout",InvalidDataException=>e.Message,_=>e.GetType().Name};
    public static bool Flix(Uri u)=>u.Host is "daddylive.day" or "daddylive.li" or "daddylive.at" or "warflix.cv" or "warflix.im";
    public static Uri Check(string raw){
        if(!Uri.TryCreate(raw,UriKind.Absolute,out var u)||u.Scheme!="https"||!u.IsDefaultPort||u.UserInfo!=""||u.HostNameType!=UriHostNameType.Dns||!u.Host.Contains('.')||u.IsLoopback)throw new InvalidDataException("Brug en offentlig HTTPS-adresse.");
        return u;
    }
    static bool Public(IPAddress ip){
        var b=ip.GetAddressBytes();
        return b.Length==4&&b[0] is not (0 or 10 or 127)&&b[0]<224&&!(b[0]==169&&b[1]==254)&&!(b[0]==172&&b[1]>=16&&b[1]<=31)&&!(b[0]==192&&b[1] is 0 or 168)&&!(b[0]==100&&b[1]>=64&&b[1]<128)&&!(b[0]==198&&b[1] is 18 or 19);
    }
    static readonly HttpClient Guarded=new(new SocketsHttpHandler{UseProxy=false,AllowAutoRedirect=false,PooledConnectionLifetime=TimeSpan.FromMinutes(3),ConnectCallback=async(c,ct)=>{
        var ip=(await Dns.GetHostAddressesAsync(c.DnsEndPoint.Host,ct)).FirstOrDefault(Public)??throw new InvalidDataException("Ingen offentlig IPv4-adresse.");
        var sock=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
        try{await sock.ConnectAsync(ip,443,ct);return new NetworkStream(sock,true);}catch{sock.Dispose();throw;}
    }});
    static readonly HttpClient Known=new(new SocketsHttpHandler{AllowAutoRedirect=false,PooledConnectionLifetime=TimeSpan.FromMinutes(5)});
    public static async Task<byte[]> Get(string url,CancellationToken ct,bool sample=false,int limit=8000000,bool authorizedDirect=false){
        var u=Check(url);
        var client=!authorizedDirect&&(Flix(u)||u.Host.EndsWith(".interkh.com",StringComparison.Ordinal)||u.Host=="api.insertunit.ws"||u.Host.EndsWith(".strem.io",StringComparison.Ordinal))?Known:Guarded;
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(22));
        using var req=new HttpRequestMessage(HttpMethod.Get,u);
        req.Headers.UserAgent.ParseAdd(authorizedDirect?"WebKilder/0.8":Flix(u)?"WebKilder/0.2":"VLC/3.0.24 LibVLC/3.0.24");
        if(sample){limit=65536;req.Headers.Range=new(0,limit-1);}
        using var res=await client.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,timeout.Token);
        res.EnsureSuccessStatusCode();
        using var stream=await res.Content.ReadAsStreamAsync(timeout.Token);
        using var buf=new MemoryStream();
        var part=new byte[32768];
        while(buf.Length<limit){
            var n=await stream.ReadAsync(part.AsMemory(0,Math.Min(part.Length,limit-(int)buf.Length)),timeout.Token);
            if(n==0)break;
            buf.Write(part,0,n);
        }
        if(!sample&&buf.Length==limit)throw new InvalidDataException("For stor fil.");
        return buf.ToArray();
    }
    public static async Task<string> Text(string url,CancellationToken ct)=>Encoding.UTF8.GetString(await Get(url,ct)).TrimStart('\ufeff');
    public static readonly string[] Sections=["","type=movie","type=tv","cat=anime","cat=korean","cat=vivamax","cat=trending","cat=top"];
    public static async Task<PageData> Page(string source,int section,int number,CancellationToken ct){
        var u=Check(source.Trim());
        if(!Flix(u))return Direct(u,await Text(u.AbsoluteUri,ct));
        var cat=Sections[section];
        var path="/flix"+(cat==""?"":"/"+cat)+(number==1?"":(cat==""?"/":"&")+"page="+number);
        return Parse(u,await Text(new Uri(u,path).AbsoluteUri,ct),number,section);
    }
    static string Attr(string tag,string key)=>WebUtility.HtmlDecode(Regex.Match(tag,@"(?:^|\s)"+key+"""\s*=\s*["']([^"']*)["']""",RegexOptions.IgnoreCase).Groups[1].Value);
    public static PageData Parse(Uri root,string html,int n,int section){
        var page=Regex.Match(html,@"Page\s+(\d+)\s*/\s*(\d+)",RegexOptions.IgnoreCase);
        if(!page.Success||page.Groups[1].Value!=n.ToString()||!int.TryParse(page.Groups[2].Value,out int total)||total<n||total>1500)throw new InvalidDataException("Katalogformat eller sidetal afviger.");
        List<Entry> rows=[];
        foreach(Match a in Regex.Matches(html,@"<a\s+([^>]{1,2048})>(.{0,4000}?)</a>",RegexOptions.Singleline,TimeSpan.FromSeconds(2))){
            var tag=a.Groups[1].Value;
            var path=Attr(tag,"href");var m=Regex.Match(path,@"^/flix/(film|series)=(\d+)(-[a-zA-Z0-9]+)?$");
            if(!m.Success)continue;
            bool show=m.Groups[1].Value=="series";
            string title=Attr(tag,"title");
            if(title.Length==0)continue;
            rows.Add(new((show?"s":"")+m.Groups[2].Value,title,Regex.Match(a.Groups[2].Value,@"(\d{4})\s*</span>").Groups[1].Value,new Uri(root,path).AbsoluteUri,show,section switch{3=>"Anime",4=>"Koreansk",5=>"Vivamax",_=>""}));
        }
        if(rows.Count==0)throw new InvalidDataException("Ingen filmkort. Tidligere katalog bevares.");
        return new(rows,total);
    }
    public static PageData Direct(Uri u,string html){
        Dictionary<string,Entry> rows=[];
        foreach(Match a in Regex.Matches(html,@"<a\s+([^>]{1,4096})>",RegexOptions.IgnoreCase)){
            var tag=a.Groups[1].Value;
            if(!DirectMedia.TryAddress(u,Attr(tag,"href"),out var link))continue;
            string name=Attr(tag,"data-title");
            if(name=="")name=Uri.UnescapeDataString(Path.GetFileNameWithoutExtension(link.Segments.Last())).Replace('_',' ');
            var episode=Regex.Match(name,@"(?i)\bS(\d{1,3})E(\d{1,4})\b");
            var id="mp"+Hash(u.Host+name.ToUpperInvariant())[..20];
            if(rows.TryGetValue(id,out var old)){if(old.Url!=link.AbsoluteUri&&!old.Alternatives.Contains(link.AbsoluteUri))old.Alternatives.Add(link.AbsoluteUri);continue;}
            rows[id]=new(id,episode.Success?name[..episode.Index].TrimEnd(' ','.','-'):name,"",link.AbsoluteUri,episode.Success,Attr(tag,"data-genre"),episode.Success?int.Parse(episode.Groups[1].Value):-1,episode.Success?int.Parse(episode.Groups[2].Value):-1,Attr(tag,"data-type")=="andet");
        }
        if(rows.Count==0)throw new InvalidDataException("Ingen direkte MP4- eller HLS-links på samme domæne.");
        return new(rows.Values.ToList(),1);
    }
}
