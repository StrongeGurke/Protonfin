using System.Net.Http.Headers;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Protonfin.Services;

/// <summary>While an episode plays, the beginning of the next one is loaded so that it starts at once.</summary>
public sealed class PlaybackWarmupService : IHostedService, IDisposable
{
    private const int WarmupBytes = 8 * 1024 * 1024;

    private readonly ISessionManager _sessions;
    private readonly ILibraryManager _libraryManager;
    private readonly ILogger<PlaybackWarmupService> _logger;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromMinutes(2) };

    public PlaybackWarmupService(ISessionManager sessions, ILibraryManager libraryManager, ILogger<PlaybackWarmupService> logger)
    {
        _sessions = sessions;
        _libraryManager = libraryManager;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _sessions.PlaybackStart += OnPlaybackStart;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _sessions.PlaybackStart -= OnPlaybackStart;
        return Task.CompletedTask;
    }

    public void Dispose() => _http.Dispose();

    private void OnPlaybackStart(object? sender, PlaybackProgressEventArgs e)
    {
        var config = Plugin.Instance?.Configuration;
        if (config is { NativeEnabled: true, PreloadNextEpisode: true } && e.Item is Episode episode)
        {
            _ = Task.Run(() => WarmAsync(episode, BridgeManager.BaseUrl(config) + "/s/"));
        }
    }

    private async Task WarmAsync(Episode episode, string prefix)
    {
        try
        {
            var next = _libraryManager.GetItemList(new InternalItemsQuery
                {
                    IncludeItemTypes = new[] { BaseItemKind.Episode },
                    AncestorIds = new[] { episode.SeriesId },
                    IsVirtualItem = false,
                    Recursive = true,
                })
                .OrderBy(i => i.ParentIndexNumber ?? 0)
                .ThenBy(i => i.IndexNumber ?? 0)
                .SkipWhile(i => i.Id != episode.Id)
                .Skip(1)
                .FirstOrDefault();
            if (next?.Path is null || !next.Path.EndsWith(".strm", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var url = (await File.ReadAllTextAsync(next.Path).ConfigureAwait(false)).Trim();
            if (!url.StartsWith(prefix, StringComparison.Ordinal))
            {
                return;
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Range = new RangeHeaderValue(0, WarmupBytes - 1);
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            await response.Content.CopyToAsync(Stream.Null).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException || ex is IOException || ex is TaskCanceledException)
        {
            _logger.LogDebug("Protonfin could not preload the next episode: {Message}", ex.Message);
        }
    }
}
