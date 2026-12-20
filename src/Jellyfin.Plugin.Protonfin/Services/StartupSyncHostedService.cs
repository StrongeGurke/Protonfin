using Microsoft.Extensions.Hosting;

namespace Jellyfin.Plugin.Protonfin.Services;

public sealed class StartupSyncHostedService : IHostedService
{
    private readonly SyncCoordinator _coordinator;
    private CancellationTokenSource? _cancel;

    public StartupSyncHostedService(SyncCoordinator coordinator)
    {
        _coordinator = coordinator;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _cancel = new CancellationTokenSource();
        var token = _cancel.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(30), token).ConfigureAwait(false);
                var config = Plugin.Instance?.Configuration;
                if (config is null || !config.SyncOnStartup)
                {
                    return;
                }

                var remaining = TimeSpan.FromMinutes(Settings.StartupDelayMinutes(config)) - TimeSpan.FromSeconds(30);
                if (remaining > TimeSpan.Zero)
                {
                    await Task.Delay(remaining, token).ConfigureAwait(false);
                }

                if (Plugin.Instance?.Configuration.SyncOnStartup == true && config.Mappings.Any(m => m.Enabled))
                {
                    _coordinator.TryStartBackground(false);
                }
            }
            catch (OperationCanceledException)
            {
            }
        }, CancellationToken.None);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _cancel?.Cancel();
        return Task.CompletedTask;
    }
}
