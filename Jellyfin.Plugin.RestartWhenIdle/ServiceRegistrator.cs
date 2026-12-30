using Jellyfin.Plugin.RestartWhenIdle.Services;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.RestartWhenIdle;

public class ServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<RestartQueue>();
        serviceCollection.AddHostedService(provider => provider.GetRequiredService<RestartQueue>());
        serviceCollection.AddTransient<IStartupFilter, WebHook>();
        HeldSystemManager.Wrap(serviceCollection);
    }
}
