using System.Collections.Concurrent;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Protonfin.Services;

/// <summary>
/// Has the bridge keep the first seconds of films and episodes on disk, so that playback starts at
/// once. What is most likely to be watched next comes first.
/// </summary>
public sealed class InstantStartService : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromHours(6);
    private static readonly TimeSpan Throttle = TimeSpan.FromMinutes(10);

    private readonly BridgeManager _bridge;
    private readonly NativeLibrary _library;
    private readonly IUserManager _users;
    private readonly IUserDataManager _userData;
    private readonly ILogger<InstantStartService> _logger;
    private readonly SeekIndexService _seekIndex;
    private readonly SemaphoreSlim _requested = new(0, 1);
    private readonly ConcurrentDictionary<Guid, DateTime> _recent = new();

    public InstantStartService(BridgeManager bridge, NativeLibrary library, IUserManager users, IUserDataManager userData, ILogger<InstantStartService> logger, SeekIndexService seekIndex)
    {
        _seekIndex = seekIndex;
        _bridge = bridge;
        _library = library;
        _users = users;
        _userData = userData;
        _logger = logger;
    }

    private static bool Enabled => Plugin.Instance?.Configuration is { NativeEnabled: true, InstantStart: true };

    /// <summary>Asks for the list of prepared files to be renewed soon.</summary>
    public void Refresh()
    {
        try
        {
            _requested.Release();
        }
        catch (SemaphoreFullException)
        {
        }
    }

    /// <summary>Somebody is looking at this item: prepare it now.</summary>
    public async Task PrepareAsync(BaseItem item, double? fraction, bool always = false)
    {
        var plugin = Plugin.Instance;
        if (plugin is null || !(always || Enabled) || !_bridge.IsRunning
            || (_recent.TryGetValue(item.Id, out var last) && DateTime.UtcNow - last < Throttle))
        {
            return;
        }

        var id = BridgeManager.StreamId(plugin.Configuration, item);
        if (id is null)
        {
            return;
        }

        if (_recent.Count > 1000)
        {
            _recent.Clear();
        }

        _recent[item.Id] = DateTime.UtcNow;
        try
        {
            await _bridge.WarmAsync(plugin.Configuration, new[] { new WarmItem(id, fraction) }, true, CancellationToken.None).ConfigureAwait(false);
            await _seekIndex.EnsureAsync(item.Id, BridgeManager.StreamLink(plugin.Configuration, item)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException || ex is HttpRequestException || ex is TaskCanceledException)
        {
            _logger.LogDebug("Protonfin could not prepare {Name}: {Message}", item.Name, ex.Message);
        }
    }

    public override void Dispose()
    {
        _requested.Dispose();
        base.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken).ConfigureAwait(false);
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await RunAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning("Protonfin could not prepare instant start: {Message}", ex.Message);
                }

                await _requested.WaitAsync(Interval, stoppingToken).ConfigureAwait(false);

                // Several requests in a row are answered once.
                await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        var plugin = Plugin.Instance;
        if (plugin is null || !Enabled || plugin.Configuration.NativeDiskCacheGb <= 0 || !_bridge.IsRunning)
        {
            return;
        }

#if JELLYFIN_1011
        var users = _users.Users.ToList();
#else
        var users = _users.GetUsers().ToList();
#endif
        var ranked = new List<(int Rank, DateTime When, double? Fraction, string Id)>();
        foreach (var item in _library.Items(plugin.GetNativeRoot()))
        {
            var id = BridgeManager.StreamId(plugin.Configuration, item);
            if (id is null)
            {
                continue;
            }

            var rank = 2;
            var when = item.DateCreated;
            double? fraction = null;
            foreach (var user in users)
            {
                var data = _userData.GetUserData(user, item);
                if (data is { PlaybackPositionTicks: > 0 } && item.RunTimeTicks > 0)
                {
                    var played = data.LastPlayedDate ?? DateTime.MinValue;
                    if (rank > 0 || played > when)
                    {
                        rank = 0;
                        when = played;
                        fraction = (double)data.PlaybackPositionTicks / item.RunTimeTicks.Value;
                    }
                }
                else if (rank == 2 && data is { Played: false, IsFavorite: true })
                {
                    rank = 1;
                }
            }

            ranked.Add((rank, when, fraction, id));
        }

        var items = ranked
            .OrderBy(r => r.Rank)
            .ThenByDescending(r => r.When)
            .Take(5000)
            .Select(r => new WarmItem(r.Id, r.Fraction))
            .ToArray();
        if (items.Length > 0)
        {
            await _bridge.WarmAsync(plugin.Configuration, items, false, cancellationToken).ConfigureAwait(false);
        }
    }
}
