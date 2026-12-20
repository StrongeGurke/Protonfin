using Jellyfin.Plugin.Protonfin.Services;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.Protonfin;

public class PluginServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<SyncCoordinator>();
        serviceCollection.AddSingleton<LoginSession>();
        serviceCollection.AddSingleton<MountManager>();
        serviceCollection.AddHostedService<MountHostedService>();
        serviceCollection.AddHostedService<StartupSyncHostedService>();
    }
}
