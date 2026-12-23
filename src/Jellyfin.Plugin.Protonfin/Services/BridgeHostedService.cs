using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Protonfin.Services;

/// <summary>Keeps the bridge running while Native mode is enabled.</summary>
public sealed class BridgeHostedService : BackgroundService
{
    private readonly BridgeManager _bridge;
    private readonly ILogger<BridgeHostedService> _logger;
    private readonly BridgeInstaller _installer;

    public BridgeHostedService(BridgeManager bridge, ILogger<BridgeHostedService> logger, BridgeInstaller installer)
    {
        _installer = installer;
        _bridge = bridge;
        _logger = logger;
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
        await _bridge.StopAsync(cancellationToken).ConfigureAwait(false);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await UpdateBridgeAsync(stoppingToken).ConfigureAwait(false);
        var failures = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            var delay = TimeSpan.FromSeconds(10);
            try
            {
                if (Plugin.Instance?.Configuration.NativeEnabled == true)
                {
                    failures = await _bridge.EnsureRunningAsync(stoppingToken).ConfigureAwait(false) ? 0 : failures + 1;

                    // Back off so a broken setup does not restart every few seconds.
                    delay = TimeSpan.FromSeconds(Math.Min(600, 10 * (1 << Math.Min(failures, 6))));
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Protonfin bridge supervision failed");
            }

            try
            {
                await Task.Delay(delay, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>After a plugin update, the installed bridge is updated with it.</summary>
    private async Task UpdateBridgeAsync(CancellationToken cancellationToken)
    {
        var plugin = Plugin.Instance;
        if (plugin is null || !plugin.Configuration.NativeEnabled || !string.IsNullOrWhiteSpace(plugin.Configuration.BridgePath))
        {
            return;
        }

        try
        {
            if (BridgeInstaller.IsOutdated(plugin.DataFolderPath))
            {
                await _installer.InstallAsync(plugin.Configuration, plugin.DataFolderPath, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Protonfin could not update the bridge, the installed one stays in use");
        }
    }
}
