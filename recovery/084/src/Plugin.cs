using MediaBrowser.Model.Tasks;
using MediaBrowser.Controller.Library;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Collections.Concurrent;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Diagnostics;
using System.Text.Json;

namespace WebKilder;
public class Settings : BasePluginConfiguration {
    public bool PythonEnabled {get;set;}
    public string PythonExecutable {get;set;}="python3";
    public string PythonHosts {get;set;}="";
    public string Source {get;set;}="https://daddylive.day/";
    public string LocalUrl {get;set;}="http://127.0.0.1:8096";
    public bool Scan {get;set;}=true;
    public bool External {get;set;}=true;
    public string Backups {get;set;}="";
    public bool Enabled {get;set;}
    public bool Movies {get;set;}=true;
    public bool Shows {get;set;}=true;
    public bool Other {get;set;}
    public bool Danish {get;set;}
    public bool ByGenre {get;set;}
    public string Filter {get;set;}="";
    public string CategoryMode {get;set;}="Legacy";
    public string[] SelectedCategories {get;set;}=[];
    public bool UseMultipleSources {get;set;}
    public string CatalogSources {get;set;}="";
    public bool WriteNfo {get;set;}=true;
    public bool PublishDuringCatalog {get;set;}=true;
    public int CatalogWorkers {get;set;}=2;
    public int ImportWorkers {get;set;}=3;
    public bool AutoScaleWorkers {get;set;}=true;
    public int FilmWorkersPerProvider {get;set;}=2;
    public int SeriesWorkersPerProvider {get;set;}=2;
    public int OtherWorkersPerProvider {get;set;}=1;
    public int WorkersPerHost {get;set;}=2;
    public int GlobalWorkerCap {get;set;}=24;
    public int BatchPerProvider {get;set;}=100;
    public string MoviesPath {get;set;}="";
    public string ShowsPath {get;set;}="";
    public string OtherPath {get;set;}="";
}
public sealed class Plugin : BasePlugin<Settings>, IHasWebPages, IDisposable {
    internal static Plugin Current=null!;
    public override string Name=>"WebKilder";
    public override Guid Id=>new("833e68cc-c10b-402d-9506-e86a55d4db23");
    public IEnumerable<PluginPageInfo> GetPages()=>new[]{new PluginPageInfo{Name=Name,EmbeddedResourcePath="WebKilder.web.html",EnableInMainMenu=true},new PluginPageInfo{Name="webkilder.js",EmbeddedResourcePath="WebKilder.webkilder.js"},new PluginPageInfo{Name="webkilder-081.js",EmbeddedResourcePath="WebKilder.webkilder.js"},new PluginPageInfo{Name="webkilder-083.js",EmbeddedResourcePath="WebKilder.webkilder.js"},new PluginPageInfo{Name="webkilder-084.js",EmbeddedResourcePath="WebKilder.webkilder.js"},new PluginPageInfo{Name="webkilder-085.js",EmbeddedResourcePath="WebKilder.webkilder.js"},new PluginPageInfo{Name="WebKilder081",EmbeddedResourcePath="WebKilder.web.html"}};
    internal string Root {get;}
    internal Engine Engine {get;}
    public Plugin(IApplicationPaths paths,IXmlSerializer xml):base(paths,xml){
        Current=this;
        Root=Path.Combine(paths.DataPath,"WebKilderData");
        Engine=new Engine(Root);
    }
    public void Dispose()=>Engine.Stop();
}
public class SyncTask(ILibraryManager library):IScheduledTask {
    public string Name=>"Synkronisér WebKilder";
    public string Key=>"WebKilderSync";
    public string Description=>"Opdatér kataloget og test næste gruppe af film og afsnit.";
    public string Category=>"WebKilder";
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()=>[new(){Type=TaskTriggerInfoType.IntervalTrigger,IntervalTicks=TimeSpan.FromMinutes(30).Ticks}];
    public Task ExecuteAsync(IProgress<double> progress,CancellationToken token)=>Plugin.Current.Engine.Run(Plugin.Current.Configuration,library,progress,token);
}
public class CatalogTask(ILibraryManager library):IScheduledTask {
    public string Name=>"WebKilder: fortsæt katalog";
    public string Key=>"WebKilderCatalog";
    public string Description=>"Henter katalogposter og skriver direkte STRM-filer, hvis publicering er aktiveret.";
    public string Category=>"WebKilder";
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()=>[];
    public Task ExecuteAsync(IProgress<double> progress,CancellationToken token)=>Plugin.Current.Engine.Run(Plugin.Current.Configuration,library,progress,token,RunMode.ContinueCatalog);
}
public class ImportTask(ILibraryManager library):IScheduledTask {
    public string Name=>"WebKilder: importér manglende";
    public string Key=>"WebKilderImportMissing";
    public string Description=>"Behandler næste gruppe af ikke publicerede katalogposter.";
    public string Category=>"WebKilder";
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()=>[];
    public Task ExecuteAsync(IProgress<double> progress,CancellationToken token)=>Plugin.Current.Engine.Run(Plugin.Current.Configuration,library,progress,token,RunMode.ImportMissing);
}
[ApiController,Route("WebKilder"),Authorize(Policy="RequiresElevation")]
public class WebController(ILibraryManager library):ControllerBase {
    static Plugin P=>Plugin.Current;
    [HttpGet("PythonStatus")]
    public async Task<IActionResult> PythonStatus(CancellationToken ct){
        var settings=P.Configuration;
        var worker=Path.Combine(Path.GetDirectoryName(typeof(Plugin).Assembly.Location)!,"python","worker.py");
        try {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            var info=new ProcessStartInfo(settings.PythonExecutable){UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true};
            info.ArgumentList.Add("--version");
            using var process=Process.Start(info)!;
            try {
                var output=await process.StandardOutput.ReadToEndAsync(timeout.Token);
                var error=await process.StandardError.ReadToEndAsync(timeout.Token);
                await process.WaitForExitAsync(timeout.Token);
                return Ok(new {enabled=settings.PythonEnabled,workerPresent=System.IO.File.Exists(worker),runtimeAvailable=process.ExitCode==0,version=(output+error).Trim()});
            } finally {if(!process.HasExited)process.Kill(true);}
        } catch {return Ok(new {enabled=settings.PythonEnabled,workerPresent=System.IO.File.Exists(worker),runtimeAvailable=false});}
    }
    [HttpGet("Version")]
    public IActionResult VersionInfo()=>Ok(new {version=typeof(Plugin).Assembly.GetName().Version?.ToString(),ui="0.8.6",dataRoot=P.Root});
    [HttpPost("Run/{mode}")]
    public IActionResult RunOperation(string mode){
        if(!Enum.TryParse<RunMode>(mode,true,out var operation)||!Enum.IsDefined(operation)||int.TryParse(mode,out _))return BadRequest("Ukendt handling.");
        if(!P.Configuration.Enabled&&operation is not (RunMode.ResetCatalog or RunMode.SubtitleInventory or RunMode.LibraryAudit or RunMode.PlaybackTest))return BadRequest("Aktivér import og gem først.");
        if(!P.Engine.RequestRun(P.Configuration,library,operation))return Conflict("Synkronisering er allerede aktiv.");
        return Accepted();
    }
    [HttpGet("Status")]
    public ContentResult Status()=>Content(P.Engine.Status(),"text/plain");
    [HttpGet("Dashboard")]
    public IActionResult Dashboard()=>Ok(P.Engine.GetDashboard(P.Configuration));
    [HttpGet("Issues")]
    public IActionResult Issues([FromQuery]string kind,[FromQuery]int page=1,[FromQuery]string? type=null,[FromQuery]string? query=null){
        try{return Ok(P.Engine.GetIssues(kind,page,type,query));}
        catch(InvalidDataException e){return BadRequest(e.Message);}
    }
    [HttpPost("RetryFailed")]
    public IActionResult RetryFailed(){
        if(!P.Configuration.Enabled)return BadRequest("Aktivér import og gem først.");
        if(!P.Engine.RequestRetry(P.Configuration,library))return Conflict("Synkronisering er allerede aktiv.");
        return Accepted();
    }
    [HttpPost("Probe")]
    public async Task<ContentResult> Probe([FromBody] Settings input,CancellationToken token){
        try{
            if(input.UseMultipleSources){
                var results=new List<string>();
                foreach(var feed in FeedCatalog.ParseSources(input.CatalogSources)){
                    try{var items=await FeedCatalog.Read(feed,token);results.Add($"{feed.Name}: {items.Count} titler");}
                    catch(Exception ex) when(!token.IsCancellationRequested){results.Add($"{feed.Name}: {Source.Error(ex)}");}
                }
                return Content(string.Join("\n",results),"text/plain");
            }
            var page=await Source.Page(input.Source,0,1,token);
            var shows=page.Items.Count(i=>i.Show);
            return Content($"Side 1 af {page.Total} · {page.Items.Count-shows} øvrige videoer/film og {shows} serier eller afsnit.\n"+string.Join(" · ",page.Items.Take(6).Select(i=>i.Title))+"\nAfspilning testes under import.","text/plain");
        }catch(Exception e){return Content(Source.Error(e),"text/plain");}
    }
    [HttpPost("Start")]
    public ContentResult Start(){
        if(!P.Configuration.Enabled)return Content("Aktivér import og gem først.");
        _=P.Engine.Run(P.Configuration,library,null,CancellationToken.None);
        return Status();
    }
    [HttpPost("Stop")]
    public ContentResult Stop(){P.Engine.Stop();return Status();}
    // Fixed, synthetic fixture; no user input, filesystem access or upstream proxy.
    [AllowAnonymous,HttpGet("TestMedia.mp4"),HttpHead("TestMedia.mp4")]
    public IActionResult TestMedia(){
        if(HttpContext.Connection.RemoteIpAddress is not {} ip || !IPAddress.IsLoopback(ip))return NotFound();
        return File(Engine.TestMedia.Value,"video/mp4",enableRangeProcessing:true);
    }
    [AllowAnonymous,HttpGet("Play/{key}"),HttpHead("Play/{key}")]
    public async Task<IActionResult> Play(string key,CancellationToken token){
        if(!P.Configuration.Enabled || HttpContext.Connection.RemoteIpAddress is not {} ip || !IPAddress.IsLoopback(ip))return NotFound();
        try{
            var data=await P.Engine.Stream(key,token);
            return File(data.Item1,data.Item2,enableRangeProcessing:true);
        }catch{return StatusCode(502);}
    }
}
