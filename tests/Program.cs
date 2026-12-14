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
