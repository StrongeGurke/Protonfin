using Jellyfin.Plugin.Protonfin.Configuration;

namespace Jellyfin.Plugin.Protonfin.Services;

/// <summary>
/// Builds library folders for Native mode: one .strm file per video pointing at the bridge, and real
/// copies of the small files next to it (subtitles, NFO, artwork). Videos are never downloaded.
/// </summary>
public sealed class NativeSync
{
    private const long MaxSidecarBytes = 32 * 1024 * 1024;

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
    private readonly BridgeManager _bridge;
    private readonly ManifestStore _manifests;
    private readonly string _root;
    private readonly Action<string> _log;

    public NativeSync(PluginConfiguration config, BridgeManager bridge, ManifestStore manifests, string root, Action<string> log)
    {
        _config = config;
        _bridge = bridge;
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
                var (id, relative) = pending.Pop();
                List<BridgeEntry> entries;
                try
                {
                    entries = id is null
                        ? await _bridge.ListPathAsync(_config, remoteRoot, cancellationToken).ConfigureAwait(false)
                        : await _bridge.ListIdAsync(_config, id, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is InvalidOperationException || ex is HttpRequestException)
                {
                    complete = false;
                    Fail(report, $"Listing {remoteRoot}/{relative} failed: {ex.Message}");
                    continue;
                }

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
                        skippedOther++;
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
            }

            if (skippedOther > 0)
            {
                Warn(report, $"{name}: {skippedOther} file(s) are not media, subtitle, NFO or image files and were left out.");
            }

            if (complete)
            {
                Remove(localRoot, manifest, seen, report);
            }
        }
        finally
        {
            _manifests.Save(key, manifest);
        }
    }

    private async Task WriteAsync(BridgeEntry entry, bool video, string path, string target, Dictionary<string, ManifestEntry> manifest, SyncReport report, CancellationToken cancellationToken)
    {
        var url = _bridge.StreamUrl(_config, entry.Id, entry.Name);
        var stamp = video ? url : entry.Id + "|" + entry.Modified;
        var size = entry.Size ?? 0;
        var known = manifest.TryGetValue(target, out var old);
        if (known && old!.Stamp == stamp && (video || old.Size == size) && File.Exists(path))
        {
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
            await File.WriteAllTextAsync(path, url + "\n", cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await _bridge.DownloadAsync(url, path, cancellationToken).ConfigureAwait(false);
            report.BytesDownloaded += size;
        }

        manifest[target] = new ManifestEntry { Size = video ? 0 : size, Stamp = stamp };
        report.Downloaded++;
        report.ChangedPaths.Add(path);
    }

    private void Remove(string localRoot, Dictionary<string, ManifestEntry> manifest, HashSet<string> seen, SyncReport report)
    {
        var gone = manifest.Keys.Where(k => !seen.Contains(k)).ToList();

        // An account that suddenly looks empty is more likely a fault than a clean up.
        if (gone.Count > 0 && seen.Count == 0)
        {
            Warn(report, $"Nothing was found in Proton Drive, so the {gone.Count} existing entries were kept.");
            return;
        }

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
