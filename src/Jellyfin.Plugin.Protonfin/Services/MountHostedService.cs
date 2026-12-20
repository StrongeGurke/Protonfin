using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Protonfin.Services;

public sealed class MountHostedService : IHostedService
{
    private static readonly TimeSpan[] Backoff =
    {
        TimeSpan.FromSeconds(30),
        TimeSpan.FromMinutes(2),
        TimeSpan.FromMinutes(5),
    };

    private readonly MountManager _manager;
    private readonly ILogger<MountHostedService> _logger;
    private CancellationTokenSource? _cancel;
    private Task? _loop;

    public MountHostedService(MountManager manager, ILogger<MountHostedService> logger)
    {
        _manager = manager;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _cancel = new CancellationTokenSource();
        var token = _cancel.Token;
        _loop = Task.Run(() => RunAsync(token), CancellationToken.None);
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _cancel?.Cancel();
        if (_loop is not null)
        {
            try
            {
                await _loop.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException || ex is TimeoutException)
            {
            }
        }

        try
        {
            await _manager.StopAsync(false, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Protonfin could not unmount cleanly on shutdown");
        }
    }

    private async Task RunAsync(CancellationToken token)
    {
        var failures = 0;
        var nextAttempt = DateTime.UtcNow.AddSeconds(20);
        var mountedSince = (DateTime?)null;

        while (!token.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(10), token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            var plugin = Plugin.Instance;
            if (plugin is null)
            {
                continue;
            }

            var config = plugin.Configuration;
            var state = _manager.State;

            if (state == "mounted")
            {
                mountedSince ??= DateTime.UtcNow;
                if (DateTime.UtcNow - mountedSince > TimeSpan.FromMinutes(10))
                {
                    failures = 0;
                }

                continue;
            }

            mountedSince = null;

            if (!config.StreamEnabled || !config.MountAutoStart || _manager.UserStopped || state == "starting")
            {
                continue;
            }

            if (DateTime.UtcNow < nextAttempt)
            {
                continue;
            }

            var maxRetries = Settings.MaxMountRetries(config);
            if (failures > maxRetries)
            {
                continue;
            }

            try
            {
                var result = await _manager
                    .StartAsync(config, plugin.GetMountPoint(), plugin.GetCacheDirectory(), false, token)
                    .ConfigureAwait(false);
                if (result.State == "mounted")
                {
                    mountedSince = DateTime.UtcNow;
                    nextAttempt = DateTime.UtcNow;
                }
                else
                {
                    failures++;
                    nextAttempt = DateTime.UtcNow + Backoff[Math.Min(failures - 1, Backoff.Length - 1)];
                    if (failures > maxRetries)
                    {
                        _logger.LogWarning("Protonfin stopped retrying the rclone mount. Start it manually from the plugin page.");
                    }
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                failures++;
                nextAttempt = DateTime.UtcNow + Backoff[Math.Min(failures - 1, Backoff.Length - 1)];
                _logger.LogWarning(ex, "Protonfin mount attempt failed");
            }
        }
    }
}
