using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;

namespace WebKilder;

public sealed class PlaybackServiceRegistrator : IPluginServiceRegistrator
{
	public void RegisterServices(IServiceCollection services, IServerApplicationHost host)
	{
		services.AddHostedService<PlaybackObserver>();
	}
}
