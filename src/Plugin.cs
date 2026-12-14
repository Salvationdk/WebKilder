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
    public string MoviesPath {get;set;}="";
    public string ShowsPath {get;set;}="";
    public string OtherPath {get;set;}="";
}
public sealed class Plugin : BasePlugin<Settings>, IHasWebPages, IDisposable {
    internal static Plugin Current=null!;
    public override string Name=>"WebKilder";
    public override Guid Id=>new("833e68cc-c10b-402d-9506-e86a55d4db23");
    public IEnumerable<PluginPageInfo> GetPages()=>new[]{new PluginPageInfo{Name=Name,EmbeddedResourcePath="WebKilder.web.html",EnableInMainMenu=true},new PluginPageInfo{Name="webkilder.js",EmbeddedResourcePath="WebKilder.webkilder.js"}};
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
[ApiController,Route("WebKilder"),Authorize(Policy="RequiresElevation")]
public class WebController(ILibraryManager library):ControllerBase {
    static Plugin P=>Plugin.Current;
    [HttpGet("Status")]
    public ContentResult Status()=>Content(P.Engine.Status(),"text/plain");
    [HttpGet("Dashboard")]
    public IActionResult Dashboard()=>Ok(P.Engine.GetDashboard(P.Configuration));
    [HttpGet("Issues")]
    public IActionResult Issues([FromQuery]string kind,[FromQuery]int page=1){
        try{return Ok(P.Engine.GetIssues(kind,page));}
        catch(InvalidDataException e){return BadRequest(e.Message);}
    }
    [HttpPost("RetryFailed")]
    public IActionResult RetryFailed(){
        if(!P.Configuration.Enabled||!P.Configuration.UseMultipleSources)return BadRequest("Aktivér katalogtilstand og gem først.");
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
    [AllowAnonymous,HttpGet("Play/{key}"),HttpHead("Play/{key}")]
    public async Task<IActionResult> Play(string key,CancellationToken token){
        if(!P.Configuration.Enabled || HttpContext.Connection.RemoteIpAddress is not {} ip || !IPAddress.IsLoopback(ip))return NotFound();
        try{
            var data=await P.Engine.Stream(key,token);
            return File(data.Item1,data.Item2,enableRangeProcessing:true);
        }catch{return StatusCode(502);}
    }
}
