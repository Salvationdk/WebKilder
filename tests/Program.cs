using WebKilder;
static void Check(bool condition,string name){if(!condition)throw new Exception(name);Console.WriteLine("PASS: "+name);}
Check(Engine.Matches("Drama",new Settings()),"Legacy default imports all");
Check(Engine.Matches("Drama",new Settings{CategoryMode="All",SelectedCategories=[]}),"All overrides selected");
Check(!Engine.Matches("Drama",new Settings{CategoryMode="Selected",SelectedCategories=[]}),"Empty selection imports none");
Check(Engine.Matches("Drama",new Settings{CategoryMode="Selected",SelectedCategories=["drama"]}),"Case-insensitive selection");
Check(!Engine.Matches("Drama",new Settings{Filter="Komedie"}),"Legacy genre exclusion");
Check(Engine.IsDanishSidecar("da.srt"),"Danish ISO 639-1");
Check(Engine.IsDanishSidecar("dan.SDH.vtt"),"Danish ISO 639-2 with flag");
Check(Engine.IsDanishSidecar("da-DK.forced.ass"),"Danish regional language with flag");
Check(!Engine.IsDanishSidecar("en.srt"),"English not Danish");
Check(!Engine.IsDanishSidecar("another.da.srt"),"Other media stem excluded");
Check(!Engine.IsDanishSidecar("da.mp4"),"Video is not subtitle");

var feeds=FeedCatalog.ParseSources("A | html | https://example.org/a\nB | m3u | https://example.org/b");
Check(feeds.Length==2&&feeds[0].Id!=feeds[1].Id,"Multiple independent sources");
var rows=FeedCatalog.ParseM3u(new Uri("https://example.org/catalog"),"#EXTM3U\n#EXTINF:-1 group-title=\"Drama\",Film\nhttps://example.org/movie.mp4\n#EXTINF:-1,Series S01E02\n/episode.mp4\n#EXTINF:-1,Rejected\nhttps://elsewhere.org/x.mp4");
Check(rows.Count==2&&rows[1].Show&&rows[1].Season==1&&rows[1].Episode==2,"M3U catalog and same-host restriction");
Check(Engine.RetryDelay(1)==3600&&Engine.RetryDelay(100)==86400,"Bounded retry backoff");
Check(Engine.BuildNfo(new Entry("mp123","A & B","2024","https://example.org/x.mp4")).Element("title")?.Value=="A & B","NFO uses known metadata and escapes XML");

Check(Engine.WorkerLimit(-1)==1&&Engine.WorkerLimit(10)==4,"Worker bounds");
var cursor=new State{Section=3,Page=51,PagesInPass=80,CatalogComplete=true};cursor.Seen.Add("x");cursor.Paths["x"]="Film/x.strm";
Engine.ResetCursor(cursor);
Check(cursor.Section==0&&cursor.Page==1&&cursor.Seen.Count==0&&!cursor.CatalogComplete&&cursor.Paths.Count==1,"Reset cursor preserves published paths");
var counts=Engine.CountTypes(new[]{new Entry("1","Film","","https://example.org/a"),new Entry("2","Series","","https://example.org/b",true),new Entry("3","Episode","","https://example.org/c",true,Season:1,Episode:2),new Entry("4","Other","","https://example.org/d",Other:true)});
Check(counts.Films==1&&counts.Series==1&&counts.Episodes==1&&counts.Other==1,"Catalog type breakdown");
var fail=new RetryEntry("1","Film",1,100,"HTTP 429");
Check(!Engine.Eligible(RunMode.RetryFailed,0,fail,false,99)&&Engine.Eligible(RunMode.RetryFailed,0,fail,false,100),"Retry respects next attempt");
Check(!Engine.Eligible(RunMode.ImportMissing,0,null,true,1000000)&&Engine.Eligible(RunMode.ImportMissing,0,null,false,1000000),"Missing import excludes published entries");
var filtered=Engine.FilterCatalog(new[]{new CatalogRow("Test Film","Kilde","Drama","Film",false,"Ikke publiceret"),new CatalogRow("Test Serie","Kilde","Drama","Serie",false,"Ikke publiceret")},"Film","test");
Check(filtered.Length==1&&filtered[0].Type=="Film","Catalog filters");
var assembly=typeof(Plugin).Assembly;
Check(assembly.GetName().Version?.ToString()=="0.6.0.0","Published DLL assembly version");
using(var resource=assembly.GetManifestResourceStream("WebKilder.web.html"))
using(var reader=new StreamReader(resource??throw new Exception("Missing embedded web UI")))
    Check(reader.ReadToEnd().Contains("WebKilder · 0.6 beta"),"Embedded dashboard version");

var direct=new Entry("mp123","Eksempel","2024","https://example.org/film.mp4");
Check(Engine.IsDirectCatalogEntry(direct),"Direct catalog publication");
Check(!Engine.IsDirectCatalogEntry(direct with{Url="https://example.org/title"}),"Web page not a direct media address");
Check(!Engine.IsDirectCatalogEntry(direct with{Show=true}),"Series without episode stays in catalog");
var fixture=Path.Combine(Path.GetTempPath(),"wk-"+Guid.NewGuid().ToString("N"));
try{
    var engine=new Engine(fixture);
    var settings=new Settings{WriteNfo=true,Movies=true,Shows=true};
    engine.PublishCatalogEntries(settings,new[]{direct,new Entry("mp456","Eksempelserie","","https://example.org/episode.mp4",true,Season:1,Episode:2)},CancellationToken.None);
    Check(Directory.GetFiles(Path.Combine(fixture,"Bibliotek","Film"),"*.strm",SearchOption.AllDirectories).Length==1,"Actual movie STRM written");
    Check(Directory.GetFiles(Path.Combine(fixture,"Bibliotek","Serier"),"*.strm",SearchOption.AllDirectories).Length==1,"Actual episode STRM written");
    Check(File.ReadAllText(Directory.GetFiles(Path.Combine(fixture,"Bibliotek","Film"),"*.strm",SearchOption.AllDirectories)[0]).Trim()==direct.Url,"STRM contains supplied direct URL");
    engine.PublishCatalogEntries(settings,new[]{direct},CancellationToken.None);
    Check(Directory.GetFiles(Path.Combine(fixture,"Bibliotek","Film"),"*.strm",SearchOption.AllDirectories).Length==1,"Repeated catalog publication is idempotent");
}finally{if(Directory.Exists(fixture))Directory.Delete(fixture,true);}
