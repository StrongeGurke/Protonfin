using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Protonfin.Services;

public sealed class NativeSyncCoordinator
{
    private readonly BridgeManager _bridge;
    private readonly ILibraryManager _libraryManager;
    private readonly ILogger<NativeSyncCoordinator> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public NativeSyncCoordinator(BridgeManager bridge, ILibraryManager libraryManager, ILogger<NativeSyncCoordinator> logger)
    {
        _bridge = bridge;
        _libraryManager = libraryManager;
        _logger = logger;
    }

    public bool IsRunning => _gate.CurrentCount == 0;

    public SyncReport? LastReport { get; private set; }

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

            var sync = new NativeSync(config, _bridge, new ManifestStore(plugin.DataFolderPath), plugin.GetNativeRoot(), line => _logger.LogInformation("Protonfin: {Message}", line));
            var report = await sync.RunAsync(progress, cancellationToken).ConfigureAwait(false);
            LastReport = report;
            _logger.LogInformation("Protonfin library update: {Added} added, {Deleted} removed, {Failed} failed", report.Downloaded, report.Deleted, report.Failed);

            if (!report.Cancelled && config.RefreshLibrariesAfterSync && (report.Downloaded > 0 || report.Deleted > 0))
            {
                await _libraryManager.ValidateMediaLibrary(new Progress<double>(), cancellationToken).ConfigureAwait(false);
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
