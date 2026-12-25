using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Protonfin.Services;

public sealed class NativeSyncCoordinator
{
    private const int MaxTargetedPaths = 100;

    private readonly BridgeManager _bridge;
    private readonly ILibraryManager _libraryManager;
    private readonly ILogger<NativeSyncCoordinator> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ILibraryMonitor _monitor;
    private readonly InstantStartService _instantStart;

    public NativeSyncCoordinator(BridgeManager bridge, ILibraryManager libraryManager, ILogger<NativeSyncCoordinator> logger, ILibraryMonitor monitor, InstantStartService instantStart)
    {
        _monitor = monitor;
        _instantStart = instantStart;
        _bridge = bridge;
        _libraryManager = libraryManager;
        _logger = logger;
    }

    public bool IsRunning => _gate.CurrentCount == 0;

    public SyncReport? LastReport { get; private set; }

    private volatile bool _removeNow;

    /// <summary>The next update removes what was held back.</summary>
    public void ConfirmRemovals() => _removeNow = true;

    private UpdateState? _last;

    /// <summary>For the regular update: does nothing while Proton Drive is followed and reports no change.</summary>
    public async Task RunIfNeededAsync(IProgress<double>? progress, CancellationToken cancellationToken)
    {
        if (Plugin.Instance is { } plugin && plugin.Configuration.NativeEnabled && _bridge.IsRunning && _last is not null)
        {
            BridgeStatus? status = null;
            try
            {
                status = await _bridge.StatusAsync(plugin.Configuration, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException || ex is InvalidOperationException)
            {
                // The update itself reports what is wrong.
            }

            if (status is { SignedIn: true } && UpdateState.IsCurrent(_last, plugin.Configuration, plugin.GetNativeRoot(), status.Changes, DateTime.UtcNow))
            {
                _logger.LogDebug("Protonfin: nothing changed in Proton Drive, no update needed");
                return;
            }
        }

        await RunAsync(progress, cancellationToken).ConfigureAwait(false);
    }

    public async Task<SyncReport?> RunAsync(IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var plugin = Plugin.Instance;
        if (plugin is null || !plugin.Configuration.NativeEnabled || !await _gate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        try
        {
            var config = plugin.Configuration;
            if (!await _bridge.EnsureRunningAsync(cancellationToken).ConfigureAwait(false))
            {
                return Failed(_bridge.LastError ?? "The bridge is not running.");
            }

            var status = await _bridge.StatusAsync(config, cancellationToken).ConfigureAwait(false);
            if (!status.SignedIn)
            {
                return Failed("Not signed in to Proton. Sign in on the Protonfin page.");
            }

            var removeNow = _removeNow;
            // Taken before listing: a change during the update makes the next one run.
            var state = UpdateState.Of(config, plugin.GetNativeRoot(), status.Changes, DateTime.UtcNow);
            var sync = new NativeSync(config, new BridgeSource(_bridge, config), new ManifestStore(plugin.DataFolderPath), plugin.GetNativeRoot(), line => _logger.LogInformation("Protonfin: {Message}", line), removeNow);
            var report = await sync.RunAsync(progress, cancellationToken).ConfigureAwait(false);
            LastReport = report;
            _last = !report.Cancelled && report.Failed == 0 && report.HeldBack == 0 ? state : null;
            if (!report.Cancelled && report.Failed == 0)
            {
                _removeNow = false;
            }

            _logger.LogInformation("Protonfin library update: {Added} added, {Replaced} replaced, {Deleted} removed, {Failed} failed", report.Downloaded, report.Replaced, report.Deleted, report.Failed);

            if (!report.Cancelled && config.RefreshLibrariesAfterSync && report.ChangedPaths.Count > 0)
            {
                // A few files are looked at directly, which is much faster than scanning everything.
                if (report.ChangedPaths.Count <= MaxTargetedPaths)
                {
                    foreach (var path in report.ChangedPaths)
                    {
                        _monitor.ReportFileSystemChanged(path);
                    }
                }
                else
                {
                    await _libraryManager.ValidateMediaLibrary(new Progress<double>(), cancellationToken).ConfigureAwait(false);
                }
            }

            if (report.Downloaded > 0 || report.Replaced > 0)
            {
                _instantStart.Refresh();
            }

            return report;
        }
        finally
        {
            _gate.Release();
        }
    }

    private SyncReport Failed(string message)
    {
        _logger.LogWarning("Protonfin library update failed: {Message}", message);
        LastReport = new SyncReport { StartedAt = DateTimeOffset.UtcNow, FinishedAt = DateTimeOffset.UtcNow, Failed = 1, Errors = { message } };
        return LastReport;
    }
}
