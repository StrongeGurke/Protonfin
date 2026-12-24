using Jellyfin.Plugin.Protonfin.Configuration;

namespace Jellyfin.Plugin.Protonfin.Services;

/// <summary>
/// Builds library folders for Native mode: one .strm file per video pointing at the bridge, and real
/// copies of the small files next to it (subtitles, NFO, artwork). Videos are never downloaded.
/// </summary>
public sealed class NativeSync
{
    private const long MaxSidecarBytes = 32 * 1024 * 1024;
    private const int ParallelListings = 4;

    private static readonly HashSet<string> Media = new(StringComparer.OrdinalIgnoreCase)
    {
        "mkv", "mp4", "m4v", "avi", "mov", "wmv", "ts", "m2ts", "webm", "mpg", "mpeg",
        "mp3", "flac", "m4a", "m4b", "aac", "ogg", "opus", "wav",
    };

    private static readonly HashSet<string> Sidecars = new(StringComparer.OrdinalIgnoreCase)
    {
        "srt", "ass", "ssa", "sub", "idx", "vtt", "nfo", "jpg", "jpeg", "png", "webp",
    };

    private readonly PluginConfiguration _config;
    private readonly INativeSource _source;
    private readonly ManifestStore _manifests;
    private readonly string _root;
    private readonly Action<string> _log;
    private readonly bool _removeNow;

    /// <param name="removeNow">The administrator confirmed that everything missing may be removed.</param>
    public NativeSync(PluginConfiguration config, INativeSource source, ManifestStore manifests, string root, Action<string> log, bool removeNow = false)
    {
        _config = config;
        _source = source;
        _removeNow = removeNow;
        _manifests = manifests;
        _root = root;
        _log = log;
    }

    public async Task<SyncReport> RunAsync(IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var report = new SyncReport { StartedAt = DateTimeOffset.UtcNow };
        var mappings = _config.Mappings.Where(m => m.Enabled).ToList();
        if (mappings.Count == 0)
        {
            Warn(report, "No enabled folder mappings are configured.");
        }

        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            Directory.CreateDirectory(_root);
            for (var i = 0; i < mappings.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var name = PathSafety.SanitizeName(mappings[i].Name);
                var remote = mappings[i].RemotePath;
                if (name is null || !used.Add(name))
                {
                    Fail(report, $"Mapping '{mappings[i].Name}' has an invalid or repeated folder name.");
                }
                else if (!PathSafety.IsValidRemotePath(remote) || PathSafety.IsForbiddenSyncRoot(remote))
                {
                    Fail(report, $"Mapping '{name}' has an invalid Proton Drive path: {remote}");
                }
                else
                {
                    await SyncMappingAsync(name, PathSafety.NormalizeRemotePath(remote), report, cancellationToken).ConfigureAwait(false);
                }

                progress?.Report(100.0 * (i + 1) / mappings.Count);
            }
        }
        catch (OperationCanceledException)
        {
            report.Cancelled = true;
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            Fail(report, "File system error: " + ex.Message);
        }

        report.FinishedAt = DateTimeOffset.UtcNow;
        return report;
    }

    private async Task SyncMappingAsync(string name, string remoteRoot, SyncReport report, CancellationToken cancellationToken)
    {
        var localRoot = Path.Combine(_root, name);
        var key = "native-" + name;
        var manifest = _manifests.Load(key);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var exclusions = new GlobMatcher(_config.ExcludePatterns);
        var minSize = Settings.MinFileSizeBytes(_config);
        var complete = true;
        var skippedOther = 0;

        var pending = new Stack<(string? Id, string Relative)>();
        pending.Push((null, string.Empty));
        try
        {
            while (pending.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var batch = new List<(string? Id, string Relative)>();
                while (batch.Count < ParallelListings && pending.TryPop(out var folder))
                {
                    batch.Add(folder);
                }

                var listings = await Task.WhenAll(batch.Select(f => ListAsync(f.Id, remoteRoot, f.Relative, cancellationToken))).ConfigureAwait(false);
                foreach (var ((_, relative), (entries, error)) in batch.Zip(listings))
                {
                    if (entries is null)
                    {
                        complete = false;
                        Fail(report, $"Listing {remoteRoot}/{relative} failed: {error}");
                        continue;
                    }

                    skippedOther += await FolderAsync(entries, relative).ConfigureAwait(false);
                }
            }

            if (skippedOther > 0)
            {
                Warn(report, $"{name}: {skippedOther} file(s) are not media, subtitle, NFO or image files and were left out.");
            }

            if (complete)
            {
                Remove(key, localRoot, manifest, seen, report);
            }
        }
        finally
        {
            _manifests.Save(key, manifest);
        }

        // One listing failed or a name was unusable: then nothing may be removed.
        async Task<int> FolderAsync(List<BridgeEntry> entries, string relative)
        {
            var skipped = 0;
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in entries.OrderBy(e => e.Name, StringComparer.Ordinal))
            {
                var safe = PathSafety.SanitizeName(entry.Name);
                if (safe is null || !names.Add(safe))
                {
                    complete = false;
                    Warn(report, $"Skipped '{entry.Name}': unusable or colliding name.");
                    continue;
                }

                var child = relative.Length == 0 ? safe : relative + "/" + safe;
                if (exclusions.IsExcluded(child))
                {
                    continue;
                }

                if (entry.Type == "folder")
                {
                    pending.Push((entry.Id, child));
                    continue;
                }

                var extension = Path.GetExtension(safe).TrimStart('.');
                var video = Media.Contains(extension);
                if (!video && !Sidecars.Contains(extension))
                {
                    skipped++;
                    continue;
                }

                if (video && minSize > 0 && entry.Size < minSize)
                {
                    continue;
                }

                var target = video ? child[..^(extension.Length + 1)] + ".strm" : child;
                if (video && seen.Contains(target))
                {
                    target = child[..^(extension.Length + 1)] + " - " + extension + ".strm";
                }

                var path = Path.Combine(localRoot, target.Replace('/', Path.DirectorySeparatorChar));
                if (!PathSafety.IsUnder(localRoot, path))
                {
                    Warn(report, $"Skipped '{entry.Name}': resolves outside of the library folder.");
                    continue;
                }

                seen.Add(target);
                try
                {
                    await WriteAsync(entry, video, path, target, manifest, report, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException || ex is HttpRequestException)
                {
                    Fail(report, $"{child}: {ex.Message}");
                }
            }

            return skipped;
        }
    }

    private async Task<(List<BridgeEntry>? Entries, string? Error)> ListAsync(string? id, string remoteRoot, string relative, CancellationToken cancellationToken)
    {
        try
        {
            return (await _source.ListAsync(id, remoteRoot, cancellationToken).ConfigureAwait(false), null);
        }
        catch (Exception ex) when (ex is InvalidOperationException || ex is HttpRequestException)
        {
            return (null, ex.Message);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return (null, "Proton Drive took too long to answer.");
        }
    }

    private async Task WriteAsync(BridgeEntry entry, bool video, string path, string target, Dictionary<string, ManifestEntry> manifest, SyncReport report, CancellationToken cancellationToken)
    {
        var url = _source.StreamUrl(entry.Id, entry.Name);
        var stamp = video ? url : entry.Id + "|" + entry.Modified;
        var size = entry.Size ?? 0;
        var revision = video ? entry.Modified + "|" + size : null;
        var known = manifest.TryGetValue(target, out var old);
        if (known && old!.Stamp == stamp && (video || old.Size == size) && File.Exists(path))
        {
            if (video && old.Revision != revision)
            {
                // The link stays the same when a video is replaced. The new date makes Jellyfin read
                // its details again. Entries of older versions carry no revision yet.
                if (old.Revision is not null)
                {
                    File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
                    report.Replaced++;
                    report.ChangedPaths.Add(path);
                }

                old.Revision = revision;
            }

            report.Skipped++;
            return;
        }

        // Never overwrite a file that Protonfin did not create.
        if (!known && File.Exists(path))
        {
            Warn(report, $"Left '{target}' alone: a file with this name already exists.");
            return;
        }

        if (!video && size > MaxSidecarBytes)
        {
            Warn(report, $"Skipped '{target}': too large for a subtitle, NFO or image.");
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (video)
        {
            var temp = path + ".protonfin-part";
            await File.WriteAllTextAsync(temp, url + "\n", cancellationToken).ConfigureAwait(false);
            File.Move(temp, path, true);
        }
        else
        {
            await _source.DownloadAsync(url, path, cancellationToken).ConfigureAwait(false);
            report.BytesDownloaded += size;
        }

        manifest[target] = new ManifestEntry { Size = video ? 0 : size, Stamp = stamp, Revision = revision };
        report.Downloaded++;
        report.ChangedPaths.Add(path);
    }

    private void Remove(string key, string localRoot, Dictionary<string, ManifestEntry> manifest, HashSet<string> seen, SyncReport report)
    {
        var gone = manifest.Keys.Where(k => !seen.Contains(k)).ToList();
        var state = _manifests.LoadState(key);

        // Removals that follow from a changed setting are intended.
        var settings = _config.ExcludePatterns + "|" + _config.MinFileSizeMb;
        var intended = _removeNow || (state.HeldSince is null && state.Settings is not null && state.Settings != settings);
        state.Settings = settings;

        // An account that suddenly looks empty is more likely a fault than a clean up.
        var empty = gone.Count > 0 && seen.Count == 0;
        if (!intended && (empty || (_config.ProtectRemovals && RemovalGuard.IsLarge(gone.Count, manifest.Count))))
        {
            state.HeldSince ??= DateTimeOffset.UtcNow;
            if (empty || DateTimeOffset.UtcNow - state.HeldSince < RemovalGuard.Wait)
            {
                report.HeldBack += gone.Count;
                Warn(report, empty
                    ? $"Nothing was found in Proton Drive, so the {gone.Count} existing entries were kept."
                    : $"{gone.Count} entries are missing in Proton Drive at once. They are kept for {RemovalGuard.Wait.TotalHours:0} hours in case this is a temporary fault.");
                _manifests.SaveState(key, state);
                return;
            }
        }

        state.HeldSince = null;
        _manifests.SaveState(key, state);

        foreach (var relative in gone)
        {
            var path = Path.Combine(localRoot, relative.Replace('/', Path.DirectorySeparatorChar));
            if (PathSafety.IsUnder(localRoot, path) && File.Exists(path))
            {
                File.Delete(path);
                report.Deleted++;
                report.ChangedPaths.Add(path);

                var folder = Path.GetDirectoryName(path);
                while (folder is not null && PathSafety.IsUnder(localRoot, folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
                {
                    Directory.Delete(folder);
                    folder = Path.GetDirectoryName(folder);
                }
            }

            manifest.Remove(relative);
        }
    }

    private void Warn(SyncReport report, string message)
    {
        report.Warnings.Add(message);
        _log("Warning: " + message);
    }

    private void Fail(SyncReport report, string message)
    {
        report.Failed++;
        report.Errors.Add(message);
        _log("Error: " + message);
    }
}
