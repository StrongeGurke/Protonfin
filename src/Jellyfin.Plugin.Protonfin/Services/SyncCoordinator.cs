using System.Collections.Concurrent;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Protonfin.Services;

public sealed class SyncCoordinator
{
    private const int MaxLogLines = 500;

    private readonly ILogger<SyncCoordinator> _logger;
    private readonly ILibraryManager _libraryManager;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ConcurrentQueue<string> _lines = new();
    private CancellationTokenSource? _cancel;
    private volatile bool _running;
    private double _progress;

    public SyncCoordinator(ILogger<SyncCoordinator> logger, ILibraryManager libraryManager)
    {
        _logger = logger;
        _libraryManager = libraryManager;
    }

    public bool IsRunning => _running;

    public double Progress => Volatile.Read(ref _progress);

    public SyncReport? LastReport { get; private set; }

    public IReadOnlyList<string> RecentLog => _lines.ToArray();

    public IReadOnlyList<SyncReport> History => Plugin.Instance is null ? Array.Empty<SyncReport>() : new HistoryStore(Plugin.Instance.DataFolderPath).Load();

    public void ClearHistory()
    {
        if (Plugin.Instance is not null)
        {
            new HistoryStore(Plugin.Instance.DataFolderPath).Clear();
        }
    }

    public bool TryStartBackground(bool dryRun)
    {
        if (!_gate.Wait(0))
        {
            return false;
        }

        _running = true;
        _cancel = new CancellationTokenSource();
        var token = _cancel.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await ExecuteAsync(dryRun, null, token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Protonfin sync failed unexpectedly");
                AddLine("Error: " + ex.Message);
            }
            finally
            {
                _running = false;
                _cancel?.Dispose();
                _cancel = null;
                _gate.Release();
            }
        });

        return true;
    }

    public async Task<SyncReport?> RunAsync(bool dryRun, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        if (!await _gate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            AddLine("A sync is already running.");
            return null;
        }

        _running = true;
        try
        {
            return await ExecuteAsync(dryRun, progress, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _running = false;
            _gate.Release();
        }
    }

    public void Cancel()
    {
        try
        {
            _cancel?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    public void AddLine(string message)
    {
        var redact = Plugin.Instance?.Configuration.RedactLogs ?? true;
        message = LogRedactor.Redact(message, redact);
        _lines.Enqueue($"{DateTime.UtcNow:HH:mm:ss} {message}");
        while (_lines.Count > MaxLogLines && _lines.TryDequeue(out _))
        {
        }

        _logger.LogInformation("Protonfin: {Message}", message);
    }

    private async Task<SyncReport> ExecuteAsync(bool dryRun, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var plugin = Plugin.Instance ?? throw new InvalidOperationException("Protonfin is not initialised.");
        var config = plugin.Configuration;

        Volatile.Write(ref _progress, 0);
        AddLine(dryRun ? "Dry run started." : "Sync started.");

        var client = new ProtonDriveClient(config);
        var manifests = new ManifestStore(plugin.DataFolderPath);
        var engine = new SyncEngine(config, client, manifests, plugin.GetMirrorRoot(), _logger, AddLine);

        var reporter = new Progress<double>(value =>
        {
            Volatile.Write(ref _progress, value);
            progress?.Report(value);
        });

        var report = await engine.RunAsync(dryRun, reporter, cancellationToken).ConfigureAwait(false);
        LastReport = report;
        new HistoryStore(plugin.DataFolderPath).Add(report, Settings.HistoryLength(config));

        AddLine($"Finished: {report.Downloaded} downloaded, {report.Skipped} unchanged, {report.Deleted} deleted, {report.Failed} failed.");

        if (!dryRun && !report.Cancelled && config.RefreshLibrariesAfterSync && (report.Downloaded > 0 || report.Deleted > 0))
        {
            try
            {
                AddLine("Starting Jellyfin library scan.");
                await _libraryManager.ValidateMediaLibrary(new Progress<double>(), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Protonfin could not start a library scan");
                AddLine("Could not start the library scan: " + ex.Message);
            }
        }

        Volatile.Write(ref _progress, 100);
        return report;
    }
}
