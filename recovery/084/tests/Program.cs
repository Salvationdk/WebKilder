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

Check(Engine.WorkerLimit(-1)==1&&Engine.WorkerLimit(99)==16,"Worker bounds");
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
Check(assembly.GetName().Version?.ToString()=="0.8.4.0","Published DLL assembly version");
using(var resource=assembly.GetManifestResourceStream("WebKilder.web.html"))
using(var reader=new StreamReader(resource??throw new Exception("Missing embedded web UI")))
    Check(reader.ReadToEnd().Contains("WebKilder · 0.8.4 kildegendannelse"),"Embedded dashboard version");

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

var workerCfg=new Settings{AutoScaleWorkers=true,GlobalWorkerCap=24,WorkersPerHost=2,FilmWorkersPerProvider=2,SeriesWorkersPerProvider=2,BatchPerProvider=10};
var workerJobs=Enumerable.Range(0,3).SelectMany(p=>new[]{"Film","Serier"}.SelectMany(lane=>Enumerable.Range(0,3).Select(n=>new ImportJob(new Entry("mp"+p+lane+n,"Titel","","https://example.org/a.mp4",lane=="Serier",Season:lane=="Serier"?1:-1,Episode:lane=="Serier"?n+1:-1),"Provider"+p,"host"+p+".example.org",lane)))).ToArray();
var cap=Engine.ImportConcurrency(workerCfg,workerJobs);
Check(cap==6,"Autoscaling across three provider hosts");
var interleaved=Engine.SelectFairBatch(workerJobs.Select(j=>j.Entry).ToArray(),workerCfg,e=>workerJobs.First(j=>j.Entry.Id==e.Id).Provider);
var byId=workerJobs.ToDictionary(j=>j.Entry.Id);
var wave=Engine.PlanWave(interleaved.Select(e=>byId[e.Id]),workerCfg,new HashSet<string>(),cap);
Check(wave.Length==6&&wave.Select(j=>j.Provider).Distinct().Count()==3&&wave.Any(j=>j.Lane=="Film")&&wave.Any(j=>j.Lane=="Serier"),"Film and series lanes scheduled across providers");
Check(wave.GroupBy(j=>j.Host).All(g=>g.Count()<=2),"Shared domain limit");
var pausedWave=Engine.PlanWave(workerJobs,workerCfg,new HashSet<string>(StringComparer.OrdinalIgnoreCase){"host0.example.org"},cap);
Check(pausedWave.All(j=>j.Host!="host0.example.org")&&pausedWave.Length==4,"Paused host isolated");
var shared=workerJobs.Select(j=>j with{Host="same.example.org"}).ToArray();
Check(Engine.ImportConcurrency(workerCfg,shared)==2&&Engine.PlanWave(shared,workerCfg,new HashSet<string>(),24).Length==2,"Multiple providers sharing a domain obey shared limit");
workerCfg.AutoScaleWorkers=false;workerCfg.ImportWorkers=3;
Check(Engine.ImportConcurrency(workerCfg,workerJobs)==3,"Manual worker ceiling");
var big=Enumerable.Range(0,25).Select(n=>new Entry("mpF"+n,"Film","","https://example.org/a.mp4")).Concat(Enumerable.Range(0,25).Select(n=>new Entry("mpS"+n,"Serie","","https://example.org/b.mp4",true,Season:1,Episode:n+1))).ToArray();
var fair=Engine.SelectFairBatch(big,workerCfg,_=>"One");
Check(fair.Length==10&&fair.Count(e=>e.Show)==5,"Fair media-type batch");

var publishCfg=new Settings{PublishDuringCatalog=true};
Check(Engine.ShouldPublishDuringCatalog(publishCfg,RunMode.Normal)&&Engine.ShouldPublishDuringCatalog(publishCfg,RunMode.FullCatalog)&&Engine.ShouldPublishDuringCatalog(publishCfg,RunMode.ContinueCatalog),"Immediate publication on all catalog modes");
publishCfg.PublishDuringCatalog=false;
Check(!Engine.ShouldPublishDuringCatalog(publishCfg,RunMode.FullCatalog)&&!Engine.ShouldPublishDuringCatalog(publishCfg,RunMode.Normal),"Catalog-only opt-out");
Check(!Engine.ShouldPublishDuringCatalog(new Settings{PublishDuringCatalog=true},RunMode.ResetCatalog),"Reset does not publish");

var hlsRoot=new Uri("https://example.org/catalog");
Check(DirectMedia.TryAddress(hlsRoot,"/film.m3u8",out var hlsUri)&&DirectMedia.Format(hlsUri)=="HLS","HLS same-origin address");
Check(!DirectMedia.TryAddress(hlsRoot,"https://other.example/film.m3u8",out _),"Reject external hosts");
Check(DirectMedia.InspectHls("#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=2000000\nvideo.m3u8").Valid,"Recognize HLS master");
Check(DirectMedia.InspectHls("#EXTM3U\n#EXTINF:4,\nclip.ts\n#EXT-X-ENDLIST").Valid,"Recognize completed VOD media playlist");
Check(!DirectMedia.InspectHls("#EXTM3U\n#EXTINF:4,\nclip.ts").Valid,"Reject unfinished media playlist");
Check(!DirectMedia.InspectHls("#EXTM3U\n#EXT-X-KEY:METHOD=AES-128,URI=\"key\"\n#EXTINF:4,\nclip.ts\n#EXT-X-ENDLIST").Valid,"Reject encrypted playlist");
Check(!DirectMedia.InspectHls("<html>login</html>").Valid,"Reject HTML response");
var hlsRows=FeedCatalog.ParseM3u(hlsRoot,"#EXTM3U\n#EXTINF:-1,Demo\n/demo.m3u8\n#EXTINF:-1,Demo\n/demo.mp4");
Check(hlsRows.Count==1&&hlsRows[0].Alternatives.Count==1,"Preserve alternative formats");
var jsonRows=DirectMedia.ParseJson(hlsRoot,"{\"items\":[{\"id\":\"demo\",\"title\":\"Demo\",\"type\":\"movie\",\"year\":\"2024\",\"mediaUrls\":[\"/demo.m3u8\",\"/demo.mp4\"]},{\"id\":\"series\",\"title\":\"Series\",\"type\":\"episode\",\"season\":1,\"episode\":2,\"mediaUrls\":[\"/episode.m3u8\"]}]}");
Check(jsonRows.Count==2&&jsonRows[0].Alternatives.Count==1&&jsonRows[1].Episode==2,"JSON catalog movie and episode");
var hlsFixture=Path.Combine(Path.GetTempPath(),"wk-hls-"+Guid.NewGuid().ToString("N"));
try{
    var engine=new Engine(hlsFixture);
    engine.PublishCatalogEntries(new Settings(),hlsRows,CancellationToken.None);
    var file=Directory.GetFiles(Path.Combine(hlsFixture,"Bibliotek","Film"),"*.strm",SearchOption.AllDirectories).Single();
    Check(File.ReadAllText(file).Trim()=="https://example.org/demo.m3u8","HLS STRM preserves original master URL");
}finally{if(Directory.Exists(hlsFixture))Directory.Delete(hlsFixture,true);}

Check(!Engine.EnoughProgress(0,TimeSpan.FromSeconds(20).Ticks,1),"Seek alone does not confirm playback");
Check(Engine.EnoughProgress(0,TimeSpan.FromSeconds(12).Ticks,12),"Playback progress threshold");

// Duplicate catalog IDs must not inflate counts for one physical STRM.
var aliasGroups=Engine.GroupPublishedByPath(new[]{
    new PublishedMedia("mp2","Film/example.strm","Film","Example"),
    new PublishedMedia("mp1","Film/example.strm","Film","Example"),
    new PublishedMedia("mp3","Serier/example.strm","Afsnit","Example"),
    new PublishedMedia("mp4","bad","Film","Bad")
},r=>r=="bad"?throw new InvalidDataException():Path.GetFullPath(r)).ToArray();
Check(aliasGroups.Length==3&&aliasGroups.Single(g=>g.Length==2)[0].Id=="mp1","Physical paths deduplicated; invalid path kept for missing count");

Check(Engine.IsRateLimit("HTTP 429")&&!Engine.IsRateLimit("HTTP 422")&&!Engine.IsRateLimit("HTTP 403"),"Direct worker host rate limit classification");

Check(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Engine.TestMedia.Value)).Equals("fcbc288ecd886f5df0fea1f56cebca0913fe4b030588360e2f0eff66fc913295",StringComparison.OrdinalIgnoreCase),"Embedded synthetic fixture SHA-256");
