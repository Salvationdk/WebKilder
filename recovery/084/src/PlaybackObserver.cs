using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using Microsoft.Extensions.Hosting;

namespace WebKilder;

public sealed class PlaybackObserver(ISessionManager sessions) : IHostedService
{
	public Task StartAsync(CancellationToken ct)
	{
		sessions.PlaybackStart += Started;
		sessions.PlaybackProgress += Progress;
		sessions.PlaybackStopped += Stopped;
		return Task.CompletedTask;
	}

	public Task StopAsync(CancellationToken ct)
	{
		sessions.PlaybackStart -= Started;
		sessions.PlaybackProgress -= Progress;
		sessions.PlaybackStopped -= Stopped;
		return Task.CompletedTask;
	}

	private void Started(object? sender, PlaybackProgressEventArgs e)
	{
		try
		{
			Plugin current = Plugin.Current;
			if (current != null)
			{
				Engine engine = current.Engine;
				string playSessionId = e.PlaySessionId;
				BaseItem item = e.Item;
				engine.ObserveStart(playSessionId, (item != null) ? item.Path : null, e.PlaybackPositionTicks.GetValueOrDefault());
			}
		}
		catch
		{
		}
	}

	private void Progress(object? sender, PlaybackProgressEventArgs e)
	{
		try
		{
			if (!e.IsAutomated && !e.IsPaused)
			{
				Plugin current = Plugin.Current;
				if (current != null)
				{
					Engine engine = current.Engine;
					string playSessionId = e.PlaySessionId;
					BaseItem item = e.Item;
					engine.ObserveProgress(playSessionId, (item != null) ? item.Path : null, e.PlaybackPositionTicks.GetValueOrDefault());
				}
			}
		}
		catch
		{
		}
	}

	private void Stopped(object? sender, PlaybackStopEventArgs e)
	{
		try
		{
			Plugin.Current?.Engine.ForgetStart(((PlaybackProgressEventArgs)e).PlaySessionId);
		}
		catch
		{
		}
	}
}
