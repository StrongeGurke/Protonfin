using Jellyfin.Database.Implementations.Entities;
using MediaBrowser.Model.Activity;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Protonfin.Services;

/// <summary>
/// Follows the changes the bridge sees in Proton Drive, so that new files appear within about a minute,
/// and tells the administrator in Jellyfin's activity log when streaming stopped working.
/// </summary>
public sealed class ChangeWatcherService : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(15);

    private readonly BridgeManager _bridge;
    private readonly NativeSyncCoordinator _coordinator;
    private readonly IActivityManager _activity;
    private readonly ILogger<ChangeWatcherService> _logger;
    private long _seen;
    private bool _pending;
    private bool _signedOutReported;
    private bool _downReported;
    private int _down;

    public ChangeWatcherService(BridgeManager bridge, NativeSyncCoordinator coordinator, IActivityManager activity, ILogger<ChangeWatcherService> logger)
    {
        _bridge = bridge;
        _coordinator = coordinator;
        _activity = activity;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(Interval, stoppingToken).ConfigureAwait(false);
                await CheckAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Protonfin could not check for changes");
            }
        }
    }

    private async Task CheckAsync(CancellationToken cancellationToken)
    {
        var config = Plugin.Instance?.Configuration;
        if (config is not { NativeEnabled: true } || !config.Mappings.Any(m => m.Enabled))
        {
            return;
        }

        if (!_bridge.IsRunning)
        {
            // Three checks in a row, so that a restart is not reported as a fault.
            if (++_down >= 3 && !_downReported)
            {
                _downReported = true;
                await ReportAsync("Protonfin cannot stream: the helper is not running", _bridge.LastError ?? "See the Protonfin page.").ConfigureAwait(false);
            }

            return;
        }

        _down = 0;
        _downReported = false;
        var status = await _bridge.StatusAsync(config, cancellationToken).ConfigureAwait(false);
        if (!status.SignedIn)
        {
            if (!_signedOutReported)
            {
                _signedOutReported = true;
                await ReportAsync("Protonfin is signed out of Proton", "Films cannot be played until you sign in again on the Protonfin page.").ConfigureAwait(false);
            }

            return;
        }

        _signedOutReported = false;
        var count = status.Changes?.Count ?? 0;
        if (count != _seen)
        {
            // Wait for one quiet interval, an upload usually causes several events.
            _seen = count;
            _pending = count > 0;
            return;
        }

        if (_pending && config.AutoUpdate && !_coordinator.IsRunning)
        {
            _pending = false;
            _logger.LogInformation("Protonfin: Proton Drive changed, updating the library");
            await _coordinator.RunAsync(null, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task ReportAsync(string name, string detail)
    {
        _logger.LogWarning("{Name}. {Detail}", name, detail);
        await _activity.CreateAsync(new ActivityLog(name, "Protonfin", Guid.Empty)
        {
            ShortOverview = detail,
            LogSeverity = LogLevel.Warning,
        }).ConfigureAwait(false);
    }
}
