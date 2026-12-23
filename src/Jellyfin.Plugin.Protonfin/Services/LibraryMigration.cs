using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Protonfin.Services;

public sealed record MigrationReport(int Matched, int WatchStates, int Collections, int Unmatched, IReadOnlyList<string> UnmatchedNames, bool Applied);

/// <summary>
/// Moves a library from mounted or downloaded folders to the streaming folders. Items are matched by
/// their relative file name; watch state, favorites, resume points, date added, provider ids and
/// collection membership are carried over. No file is changed or deleted.
/// </summary>
public sealed class LibraryMigration
{
    private readonly ILibraryManager _libraryManager;
    private readonly IUserManager _userManager;
    private readonly IUserDataManager _userData;
    private readonly ILogger<LibraryMigration> _logger;

    public LibraryMigration(ILibraryManager libraryManager, IUserManager userManager, IUserDataManager userData, ILogger<LibraryMigration> logger)
    {
        _libraryManager = libraryManager;
        _userManager = userManager;
        _userData = userData;
        _logger = logger;
    }

    public async Task<MigrationReport> RunAsync(string oldFolder, string newFolder, bool apply, CancellationToken cancellationToken)
    {
        var before = Index(oldFolder);
        var after = Index(newFolder);
        var pairs = new Dictionary<Guid, (BaseItem Old, BaseItem New)>();
        var unmatched = new List<string>();
        foreach (var (key, item) in before)
        {
            if (after.TryGetValue(key, out var target))
            {
                pairs[item.Id] = (item, target);
            }
            else if (!item.IsFolder)
            {
                unmatched.Add(key);
            }
        }

        var users = UserList();
        var states = 0;
        foreach (var (old, item) in pairs.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var user in users)
            {
                var data = _userData.GetUserData(user, old);
                if (data is null || !(data.Played || data.PlayCount > 0 || data.PlaybackPositionTicks > 0 || data.IsFavorite || data.Rating is not null))
                {
                    continue;
                }

                states++;
                if (!apply)
                {
                    continue;
                }

                var target = _userData.GetUserData(user, item);
                if (target is null)
                {
                    continue;
                }

                target.Played = data.Played;
                target.PlayCount = data.PlayCount;
                target.PlaybackPositionTicks = data.PlaybackPositionTicks;
                target.IsFavorite = data.IsFavorite;
                target.Rating = data.Rating;
                target.LastPlayedDate = data.LastPlayedDate;
                target.AudioStreamIndex = data.AudioStreamIndex;
                target.SubtitleStreamIndex = data.SubtitleStreamIndex;
                _userData.SaveUserData(user, item, target, UserDataSaveReason.Import, cancellationToken);
            }

            if (!apply)
            {
                continue;
            }

            // Keep "recently added" as it was, and keep manual identifications.
            item.DateCreated = old.DateCreated;
            foreach (var (provider, id) in old.ProviderIds)
            {
                item.ProviderIds.TryAdd(provider, id);
            }

            await item.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, cancellationToken).ConfigureAwait(false);
        }

        var collections = await MoveCollectionsAsync(pairs, apply).ConfigureAwait(false);
        _logger.LogInformation("Protonfin migration ({Mode}): {Matched} matched, {States} watch states, {Unmatched} unmatched", apply ? "applied" : "preview", pairs.Count, states, unmatched.Count);
        return new MigrationReport(pairs.Count, states, collections, unmatched.Count, unmatched.Order(StringComparer.OrdinalIgnoreCase).Take(20).ToList(), apply);
    }

    private async Task<int> MoveCollectionsAsync(Dictionary<Guid, (BaseItem Old, BaseItem New)> pairs, bool apply)
    {
        var changed = 0;
        var boxSets = _libraryManager.GetItemList(new InternalItemsQuery { IncludeItemTypes = new[] { BaseItemKind.BoxSet }, Recursive = true }).OfType<BoxSet>();
        foreach (var set in boxSets)
        {
            var members = set.GetLinkedChildren().Where(c => pairs.ContainsKey(c.Id)).Select(c => pairs[c.Id]).ToList();
            if (members.Count == 0)
            {
                continue;
            }

            changed++;
            if (apply)
            {
                // Replacing the links in one step behaves the same on every supported Jellyfin release.
                var gone = members.Select(m => m.Old).ToList();
                set.LinkedChildren = set.LinkedChildren
                    .Where(link => !gone.Any(old => link.ItemId == old.Id || string.Equals(link.Path, old.Path, StringComparison.Ordinal)))
                    .Concat(members.Select(m => LinkedChild.Create(m.New)))
                    .ToArray();
                await set.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, CancellationToken.None).ConfigureAwait(false);
            }
        }

        return changed;
    }

    /// <summary>Movies, episodes, series and seasons below a folder, keyed by relative path without extension.</summary>
    private Dictionary<string, BaseItem> Index(string folder)
    {
        var prefix = Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar;
        var result = new Dictionary<string, BaseItem>(StringComparer.OrdinalIgnoreCase);
        var items = _libraryManager.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = new[] { BaseItemKind.Movie, BaseItemKind.Episode, BaseItemKind.Video, BaseItemKind.MusicVideo, BaseItemKind.Series, BaseItemKind.Season, BaseItemKind.Audio },
            IsVirtualItem = false,
            Recursive = true,
        });
        foreach (var item in items)
        {
            if (item.Path is null || !item.Path.StartsWith(prefix, StringComparison.Ordinal))
            {
                continue;
            }

            var relative = item.Path[prefix.Length..];
            if (!item.IsFolder)
            {
                relative = Path.Combine(Path.GetDirectoryName(relative) ?? string.Empty, Path.GetFileNameWithoutExtension(relative));
            }

            // Streaming folders use sanitized names, for example a colon becomes an underscore.
            var key = string.Join('/', relative.Split(Path.DirectorySeparatorChar).Select(part => PathSafety.SanitizeName(part) ?? part));
            result.TryAdd(key, item);
        }

        return result;
    }

    private IReadOnlyList<Jellyfin.Database.Implementations.Entities.User> UserList()
    {
#if JELLYFIN_1011
        // Early 10.11 releases have a Users property, later ones a GetUsers method.
        var users = typeof(IUserManager).GetMethod("GetUsers", Type.EmptyTypes) is { } method
            ? method.Invoke(_userManager, null)
            : typeof(IUserManager).GetProperty("Users")!.GetValue(_userManager);
        return ((IEnumerable<Jellyfin.Database.Implementations.Entities.User>)users!).ToList();
#else
        return _userManager.GetUsers().ToList();
#endif
    }
}
