using System.Diagnostics;
using System.Text.Json;
namespace WebKilder;
internal sealed class PythonBridge(string executable,string worker,string database,string hosts)
{
    internal async Task<JsonElement> ResolveAsync(string mediaId,CancellationToken cancellationToken)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var info=new ProcessStartInfo(executable){UseShellExecute=false,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,CreateNoWindow=true};
        foreach(var arg in new[]{worker,"--db",database,"--hosts",hosts}) info.ArgumentList.Add(arg);
        using var process=Process.Start(info) ?? throw new InvalidOperationException("Python start failed");
        var stderr=process.StandardError.ReadToEndAsync(timeout.Token);
        try {
            await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new{op="resolve",media_id=mediaId}).AsMemory(),timeout.Token);
            process.StandardInput.Close();
            var output=await process.StandardOutput.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            await stderr;
            if(process.ExitCode!=0) throw new InvalidOperationException("Python worker failed");
            using var doc=JsonDocument.Parse(output);
            return doc.RootElement.Clone();
        } finally { if(!process.HasExited) process.Kill(entireProcessTree:true); }
    }
}
