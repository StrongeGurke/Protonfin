using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Protonfin.Services;

/// <summary>While an episode plays, the beginning of the next one is loaded so that it starts at once.</summary>
public sealed class PlaybackWarmupService : IHostedService
{
    private readonly ISessionManager _sessions;
    private readonly ILibraryManager _libraryManager;
    private readonly ILogger<PlaybackWarmupService> _logger;
    private readonly InstantStartService _instantStart;

    public PlaybackWarmupService(ISessionManager sessions, ILibraryManager libraryManager, ILogger<PlaybackWarmupService> logger, InstantStartService instantStart)
    {
        _instantStart = instantStart;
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

    private void OnPlaybackStart(object? sender, PlaybackProgressEventArgs e)
    {
        var config = Plugin.Instance?.Configuration;
        if (config is { NativeEnabled: true, PreloadNextEpisode: true } && e.Item is Episode episode)
        {
            _ = Task.Run(() => WarmAsync(episode));
        }
    }

    private async Task WarmAsync(Episode episode)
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
            if (next is not null)
            {
                await _instantStart.PrepareAsync(next, null, true).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException || ex is IOException)
        {
            _logger.LogDebug("Protonfin could not preload the next episode: {Message}", ex.Message);
        }
    }
}
