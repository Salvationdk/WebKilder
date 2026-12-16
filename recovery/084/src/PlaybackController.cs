using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
namespace WebKilder;
[ApiController]
[AllowAnonymous]
[Route("WebKilder/Python/Play")]
public sealed class PlaybackController:ControllerBase
{
    [HttpGet("{mediaId}")]
    public async Task<IActionResult> Play(string mediaId,CancellationToken ct)
    {
        if(HttpContext.Connection.RemoteIpAddress is not {} ip || !System.Net.IPAddress.IsLoopback(ip)) return NotFound();
        if(!Guid.TryParseExact(mediaId,"N",out _)) return BadRequest();
        var plugin=Plugin.Current;
        var settings=plugin.Configuration;
        if(!settings.PythonEnabled) return StatusCode(503);
        var executable=settings.PythonExecutable;
        var worker=Path.Combine(Path.GetDirectoryName(typeof(Plugin).Assembly.Location)!, "python", "worker.py");
        var database=Path.Combine(plugin.Root,"python-registry.db");
        var hosts=settings.PythonHosts;
        if(string.IsNullOrWhiteSpace(executable)||!System.IO.File.Exists(worker)||string.IsNullOrWhiteSpace(hosts)) return StatusCode(503);
        Directory.CreateDirectory(plugin.Root);
        try {
            var result=await new PythonBridge(executable,worker,database,hosts).ResolveAsync(mediaId,ct);
            if(!result.GetProperty("ok").GetBoolean()) return StatusCode(503);
            if(!Uri.TryCreate(result.GetProperty("url").GetString(),UriKind.Absolute,out var url)||url.Scheme!="https"||url.Port!=443||url.UserInfo.Length!=0||!Array.Exists(hosts.Split(','),h=>string.Equals(h.Trim(),url.Host,StringComparison.OrdinalIgnoreCase))) return StatusCode(502);
            Response.Headers["Cache-Control"]="no-store";
            return Redirect(url.AbsoluteUri);
        } catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch(Exception){return StatusCode(503);}
    }
}
