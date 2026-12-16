using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
namespace WebKilder;
[ApiController]
[Authorize]
[Route("WebKilder/Python/Play")]
public sealed class PlaybackController:ControllerBase
{
    [HttpGet("{mediaId}")]
    public async Task<IActionResult> Play(string mediaId,CancellationToken ct)
    {
        if(!Guid.TryParseExact(mediaId,"N",out _)) return BadRequest();
        var executable=Environment.GetEnvironmentVariable("WEBKILDER_PYTHON");
        var worker=Environment.GetEnvironmentVariable("WEBKILDER_WORKER");
        var database=Environment.GetEnvironmentVariable("WEBKILDER_DATABASE");
        var hosts=Environment.GetEnvironmentVariable("WEBKILDER_HOSTS");
        if(string.IsNullOrWhiteSpace(executable)||string.IsNullOrWhiteSpace(worker)||string.IsNullOrWhiteSpace(database)||string.IsNullOrWhiteSpace(hosts)) return StatusCode(503);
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
