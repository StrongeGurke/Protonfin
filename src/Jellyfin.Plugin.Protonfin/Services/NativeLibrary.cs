using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Protonfin.Services;

public sealed record MediaInfoState(bool Running, int Done, int Total, int Failed);

/// <summary>Work on the Jellyfin items that Native mode created.</summary>
public sealed class NativeLibrary
{
    private readonly ILibraryManager _libraryManager;
    private readonly IFileSystem _fileSystem;
    private readonly ILogger<NativeLibrary> _logger;
    private readonly SeekIndexService _seekIndex;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private (string Root, int Count, DateTime At) _counted = (string.Empty, 0, DateTime.MinValue);
    private int _done;
    private int _total;
    private int _failed;

    public NativeLibrary(ILibraryManager libraryManager, IFileSystem fileSystem, ILogger<NativeLibrary> logger, SeekIndexService seekIndex)
    {
        _seekIndex = seekIndex;
        _libraryManager = libraryManager;
        _fileSystem = fileSystem;
        _logger = logger;
    }

    public MediaInfoState MediaInfo => new(_gate.CurrentCount == 0, _done, _total, _failed);

    public List<BaseItem> Items(string root)
    {
        var prefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
        return _libraryManager.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = new[] { BaseItemKind.Movie, BaseItemKind.Episode, BaseItemKind.Video, BaseItemKind.MusicVideo, BaseItemKind.Audio },
            IsVirtualItem = false,
            Recursive = true,
        }).Where(i => i.Path is not null && i.Path.StartsWith(prefix, StringComparison.Ordinal)).ToList();
    }

    /// <summary>For the settings page, which asks every few seconds.</summary>
    public int Count(string root)
    {
        var counted = _counted;
        if (counted.Root != root || DateTime.UtcNow - counted.At > TimeSpan.FromSeconds(30))
        {
            _counted = counted = (root, Items(root).Count, DateTime.UtcNow);
        }

        return counted.Count;
    }

    /// <summary>
    /// Jellyfin only inspects a .strm file when it is first played. Reading duration, resolution and
    /// tracks up front gives quality badges, progress bars and resume from the start. Only the parts of
    /// a file that describe it are read.
    /// </summary>
    public async Task ReadMediaInfoAsync(string root, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        if (!await _gate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        try
        {
            var items = Items(root);
            var missing = items.Where(i => i.RunTimeTicks is null or <= 0).ToList();
            _total = missing.Count;
            _done = 0;
            _failed = 0;

            // Few at a time leaves the bridge free download slots for whoever is watching.
            var parallel = new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Plugin.Instance!.Configuration.MediaInfoParallel, 1, 4), CancellationToken = cancellationToken };
            await Parallel.ForEachAsync(missing, parallel, async (item, token) =>
            {
                try
                {
                    var options = new MetadataRefreshOptions(new DirectoryService(_fileSystem))
                    {
                        EnableRemoteContentProbe = true,
                        MetadataRefreshMode = MetadataRefreshMode.FullRefresh,
                    };
                    await item.RefreshMetadata(options, token).ConfigureAwait(false);
                    if (item.RunTimeTicks is null or <= 0)
                    {
                        Interlocked.Increment(ref _failed);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Interlocked.Increment(ref _failed);
                    _logger.LogWarning("Protonfin could not read media info of {Name}: {Message}", item.Name, ex.Message);
                }

                var done = Interlocked.Increment(ref _done);
                progress?.Report(100.0 * done / _total);
            }).ConfigureAwait(false);

            if (_total > 0)
            {
                _logger.LogInformation("Protonfin read media info of {Count} items, {Failed} without result", _total, _failed);
            }

            await ReadSeekIndexesAsync(items, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>One after the other and only once per film, so that skipping is exact from the first play.</summary>
    private async Task ReadSeekIndexesAsync(List<BaseItem> items, CancellationToken cancellationToken)
    {
        var config = Plugin.Instance!.Configuration;
        var read = 0;
        foreach (var item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var url = BridgeManager.StreamLink(config, item);
            if (_seekIndex.IsMissing(item, url) && await _seekIndex.EnsureAsync(item.Id, url).ConfigureAwait(false))
            {
                read++;
            }
        }

        if (read > 0)
        {
            _logger.LogInformation("Protonfin read the seek index of {Count} items", read);
        }
    }
}
