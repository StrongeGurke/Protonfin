using System.Collections.Concurrent;
using Jellyfin.MediaEncoding.Keyframes;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Persistence;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Protonfin.Services;

/// <summary>
/// Gives Jellyfin the key frame positions of cloud films. It reads them itself for local files only and
/// otherwise guesses, which makes skipping inexact and can stall when a film is repackaged for a browser.
/// </summary>
public sealed class SeekIndexService
{
    private readonly BridgeManager _bridge;
    private readonly IKeyframeRepository _repository;
    private readonly ILogger<SeekIndexService> _logger;
    private readonly ConcurrentDictionary<Guid, Lazy<Task<bool>>> _running = new();

    /// <summary>Files without a usable index are not read again until Jellyfin restarts or they change.</summary>
    private readonly ConcurrentDictionary<Guid, string> _without = new();

    public SeekIndexService(BridgeManager bridge, IKeyframeRepository repository, ILogger<SeekIndexService> logger)
    {
        _bridge = bridge;
        _repository = repository;
        _logger = logger;
    }

    /// <summary>Only Matroska keeps its key frames in one place, and only there does Jellyfin use them.</summary>
    public static bool IsSupported(string? url) => url is not null && url.EndsWith(".mkv", StringComparison.OrdinalIgnoreCase);

    public bool IsMissing(BaseItem item, string? url) => IsSupported(url) && !IsKnownWithout(item.Id, url!) && _repository.GetKeyframeData(item.Id).Count == 0;

    /// <summary>Reads and stores the index unless that has happened before. True when it is available.</summary>
    public async Task<bool> EnsureAsync(Guid itemId, string? url)
    {
        if (!IsSupported(url) || IsKnownWithout(itemId, url!) || !_bridge.IsRunning)
        {
            return false;
        }

        if (_repository.GetKeyframeData(itemId).Count > 0)
        {
            return true;
        }

        var run = _running.GetOrAdd(itemId, id => new Lazy<Task<bool>>(() => ReadAsync(id, url!)));
        try
        {
            return await run.Value.ConfigureAwait(false);
        }
        finally
        {
            _running.TryRemove(new KeyValuePair<Guid, Lazy<Task<bool>>>(itemId, run));
        }
    }

    public void Forget() => _without.Clear();

    private bool IsKnownWithout(Guid itemId, string url) => _without.TryGetValue(itemId, out var known) && known == url;

    private async Task<bool> ReadAsync(Guid itemId, string url)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        try
        {
            var index = await MatroskaIndex.ReadAsync((offset, length, token) => _bridge.ReadRangeAsync(url, offset, length, token), timeout.Token).ConfigureAwait(false);
            if (index is null)
            {
                _without[itemId] = url;
                return false;
            }

            await _repository.SaveKeyframeDataAsync(itemId, new KeyframeData(index.DurationTicks, index.KeyframeTicks), timeout.Token).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException || ex is IOException || ex is OperationCanceledException)
        {
            _logger.LogDebug("Protonfin could not read a seek index: {Message}", ex.Message);
            return false;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // For example an item that was deleted in the meantime. Playback works without the index.
            _without[itemId] = url;
            _logger.LogDebug(ex, "Protonfin could not store a seek index");
            return false;
        }
    }
}
