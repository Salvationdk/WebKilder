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
