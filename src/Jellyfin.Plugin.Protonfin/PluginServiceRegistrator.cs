using Jellyfin.Plugin.Protonfin.Api;
using Jellyfin.Plugin.Protonfin.Services;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.Protonfin;

public class PluginServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<SyncCoordinator>();
        serviceCollection.AddSingleton<LoginSession>();
        serviceCollection.AddSingleton<MountManager>();
        serviceCollection.AddSingleton<BridgeManager>();
        serviceCollection.AddSingleton<NativeSyncCoordinator>();
        serviceCollection.AddSingleton<BridgeInstaller>();
        serviceCollection.AddSingleton<SeekIndexService>();
        serviceCollection.AddSingleton<NativeLibrary>();
        serviceCollection.AddSingleton<LibrarySetup>();
        serviceCollection.AddSingleton<LibraryMigration>();
        serviceCollection.AddSingleton<InstantStartService>();
        serviceCollection.AddHostedService(provider => provider.GetRequiredService<InstantStartService>());
        serviceCollection.AddHostedService<ChangeWatcherService>();
        serviceCollection.AddHostedService<PlaybackWarmupService>();
        serviceCollection.AddHostedService<MediaInfoHostedService>();
        serviceCollection.AddHostedService<BridgeHostedService>();
        serviceCollection.Configure<MvcOptions>(options =>
        {
            options.Filters.Add<PlaybackInfoFilter>();
            options.Filters.Add<StreamFileFilter>();
            options.Filters.Add<BrowseWarmFilter>();
        });
        serviceCollection.AddHostedService<MountHostedService>();
        serviceCollection.AddHostedService<StartupSyncHostedService>();
    }
}
