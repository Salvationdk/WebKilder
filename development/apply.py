"""Apply development snapshot to a copy of the recovered WebKilder 0.2 Kildekode folder.
Usage: python apply.py /path/to/Kildekode
Original source is required; the script stages every edit in memory before writing.
"""
from pathlib import Path
import sys
if len(sys.argv)!=2:
    raise SystemExit("Usage: python apply.py /path/to/Kildekode")
p=Path(sys.argv[1])
here=Path(__file__).resolve().parent
edits={}
def edit(file,a,b):
    s=edits.get(file)
    if s is None:
        s=(p/file).read_text(encoding="utf-8")
    if s.count(a)!=1:
        raise SystemExit("Unexpected source in "+file+": "+a)
    edits[file]=s.replace(a,b)
edit('WebKilder.csproj','<Version>0.2.0</Version>','<Version>0.3.0</Version>')
edit('Plugin.cs','    public string Filter {get;set;}="";','''    public string Filter {get;set;}="";
    public string MoviesPath {get;set;}="";
    public string ShowsPath {get;set;}="";
    public string OtherPath {get;set;}="";''')
edit('Plugin.cs','    [HttpPost("Probe")]','''    [HttpGet("Dashboard")]
    public IActionResult Dashboard()=>Ok(P.Engine.GetDashboard(P.Configuration));
    [HttpPost("Probe")]''')
edit('Engine.cs','    public Dictionary<string,string> Paths {get;set;}=[];','''    public Dictionary<string,string> Paths {get;set;}=[];
    public Dictionary<string,string> Locations {get;set;}=[];''')
edit('Engine.cs','    public Dictionary<string,long> Checks {get;set;}=[];','''    public Dictionary<string,long> Checks {get;set;}=[];
    public List<SyncReport> History {get;set;}=[];''')
edit('Engine.cs','        message=state.Summary;','''        message=state.Summary;
        UpdateDashboard();''')
edit('Engine.cs','var prefs=Hash($"{cfg.Filter}|{cfg.Danish}|{cfg.External}|{cfg.LocalUrl}");','var prefs=Hash($"{cfg.Filter}|{cfg.Danish}|{cfg.External}|{cfg.LocalUrl}|{cfg.MoviesPath}|{cfg.ShowsPath}|{cfg.OtherPath}");')
edit('Engine.cs','            if(i==0&&state.Catalog.Count<=20)break;','''            UpdateDashboard();
            if(i==0&&state.Catalog.Count<=20)break;''')
edit('Engine.cs','if(File.Exists(Path.Combine(root,path))&&File.ReadAllText(Path.Combine(root,path)).Trim()!=url)','if(File.Exists(ResolvePath(cfg,path))&&File.ReadAllText(ResolvePath(cfg,path)).Trim()!=url)')
edit('Engine.cs','''        var dest=Path.GetFullPath(Path.Combine(root,path));
        if(!dest.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.Ordinal)||!dest.EndsWith(".strm"))throw new InvalidDataException("Ugyldig sti.");''','''        var dest=ResolvePath(cfg,path);
        var prior=state.Locations.GetValueOrDefault(id,Path.GetFullPath(Path.Combine(root,path)));
        if(!string.Equals(prior,dest,PathComparison)&&File.Exists(dest)&&File.ReadAllText(dest).Trim()!=url)
            throw new InvalidDataException("Den nye bibliotekssti indeholder allerede en anden fil.");''')
edit('Engine.cs','        state.Paths[id]=path;','''        state.Paths[id]=path;
        state.Locations[id]=dest;''')
edit('Engine.cs','if(cfg.Danish||!Matches(group,cfg))return;','if(!Matches(group,cfg))return;')
edit('Engine.cs','if(!cfg.Danish||embedded||sub!=""){','{')
edit('Engine.cs','''        added=changed=removed=links=failed=created=0;last="";''','''        added=changed=removed=links=failed=created=0;last="";
        started=DateTimeOffset.UtcNow; percent=0; UpdateDashboard();''')
edit('Engine.cs','''            foreach(var folder in new[]{"Film","Serier","Andet"})Directory.CreateDirectory(Path.Combine(root,folder));''','''            var folders=LibraryFolders(cfg);
            foreach(var folder in folders.Values)Directory.CreateDirectory(folder);''')
edit('Engine.cs','''            await Catalog(cfg,ct);Save();''','''            await Catalog(cfg,ct);Save(); UpdateDashboard();''')
edit('Engine.cs','''                progress?.Report(100d*i/(items.Length+1));''','''                percent=100d*i/(items.Length+1); progress?.Report(percent); UpdateDashboard();''')
edit('Engine.cs','''            progress?.Report(100);''','''            percent=100; progress?.Report(100);''')
edit('Engine.cs','''                Save();
                if(cfg.Scan''','''                state.History.Insert(0,new SyncReport(started,DateTimeOffset.UtcNow,ct.IsCancellationRequested,added,removed,created,changed,failed));
                if(state.History.Count>10)state.History.RemoveRange(10,state.History.Count-10);
                Save();
                if(cfg.Scan''')
edit('Engine.cs','''            lock(gate){active.Dispose();active=null;}''','''            lock(gate){active.Dispose();active=null;UpdateDashboard();}''')
for name in ['Dashboard.cs','web.html','webkilder.js']:
    edits[name]=(here/name).read_text(encoding="utf-8")
for name,source in edits.items():
    (p/name).write_text(source,encoding="utf-8")
print("WebKilder 0.3 development source prepared.")
