using Jellyfin.Plugin.Protonfin.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Protonfin.Services;

public sealed class SyncEngine
{
    private readonly PluginConfiguration _config;
    private readonly ProtonDriveClient _client;
    private readonly ManifestStore _manifests;
    private readonly string _mirrorRoot;
    private readonly ILogger _logger;
    private readonly Action<string> _log;

    public SyncEngine(
        PluginConfiguration config,
        ProtonDriveClient client,
        ManifestStore manifests,
        string mirrorRoot,
        ILogger logger,
        Action<string> log)
    {
        _config = config;
        _client = client;
        _manifests = manifests;
        _mirrorRoot = mirrorRoot;
        _logger = logger;
        _log = log;
    }

    public async Task<SyncReport> RunAsync(bool dryRun, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var report = new SyncReport { StartedAt = DateTimeOffset.UtcNow, DryRun = dryRun };
        var mappings = _config.Mappings.Where(m => m.Enabled).ToList();

        if (mappings.Count == 0)
        {
            Warn(report, "No enabled folder mappings are configured.");
            report.FinishedAt = DateTimeOffset.UtcNow;
            return report;
        }

        var extensions = ParseExtensions(_config.FileExtensions);
        var exclusions = new GlobMatcher(_config.ExcludePatterns);
        var minSize = Settings.MinFileSizeBytes(_config);
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            Directory.CreateDirectory(_mirrorRoot);

            for (var i = 0; i < mappings.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var mapping = mappings[i];
                var low = 100.0 * i / mappings.Count;
                var high = 100.0 * (i + 1) / mappings.Count;
                await SyncMappingAsync(mapping, extensions, exclusions, minSize, usedNames, dryRun, report, p => progress?.Report(low + ((high - low) * p)), cancellationToken).ConfigureAwait(false);
            }

            progress?.Report(100);
        }
        catch (OperationCanceledException)
        {
            report.Cancelled = true;
            _log("Sync cancelled.");
        }
        catch (CliNotFoundException ex)
        {
            Fail(report, ex.Message);
        }
        catch (IOException ex)
        {
            Fail(report, "File system error: " + ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            Fail(report, "Access denied: " + ex.Message);
        }

        report.FinishedAt = DateTimeOffset.UtcNow;
        return report;
    }

    private async Task SyncMappingAsync(
        FolderMapping mapping,
        HashSet<string> extensions,
        GlobMatcher exclusions,
        long minSize,
        HashSet<string> usedNames,
        bool dryRun,
        SyncReport report,
        Action<double> progress,
        CancellationToken cancellationToken)
    {
        var localName = PathSafety.SanitizeName(mapping.Name);
        if (localName is null)
        {
            Fail(report, $"Mapping '{mapping.Name}' has an invalid folder name.");
            return;
        }

        if (!usedNames.Add(localName))
        {
            Fail(report, $"Mapping folder name '{localName}' is used more than once.");
            return;
        }

        if (!PathSafety.IsValidRemotePath(mapping.RemotePath) || PathSafety.IsForbiddenSyncRoot(mapping.RemotePath))
        {
            Fail(report, $"Mapping '{localName}' has an invalid or unsupported Proton Drive path: {mapping.RemotePath}");
            return;
        }

        var remoteRoot = PathSafety.NormalizeRemotePath(mapping.RemotePath);
        var localRoot = Path.Combine(_mirrorRoot, localName);
        if (!PathSafety.IsUnder(_mirrorRoot, localRoot))
        {
            Fail(report, $"Mapping '{localName}' resolves outside of the mirror folder.");
            return;
        }

        _log($"Scanning {remoteRoot} -> {localRoot}");
        var manifest = _manifests.Load(localName);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var files = new List<(string Remote, string Relative, RemoteNode Node)>();
        var walkComplete = true;

        var pending = new Stack<(string Remote, string Relative)>();
        pending.Push((remoteRoot, string.Empty));
        var firstList = true;

        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (remote, relative) = pending.Pop();

            IReadOnlyList<RemoteNode> nodes;
            try
            {
                nodes = await _client.ListAsync(remote, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (CliNotFoundException)
            {
                throw;
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is FormatException || ex is TimeoutException)
            {
                walkComplete = false;
                Fail(report, ex.Message);
                if (firstList)
                {
                    return;
                }

                continue;
            }

            firstList = false;
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var node in nodes)
            {
                var safe = PathSafety.SanitizeName(node.Name);
                if (safe is null)
                {
                    walkComplete = false;
                    Warn(report, $"Skipped entry with unusable name in {remote}.");
                    continue;
                }

                if (!names.Add(safe))
                {
                    walkComplete = false;
                    Warn(report, $"Skipped '{node.Name}' in {remote}: name collides with another entry after conversion.");
                    continue;
                }

                var childRelative = relative.Length == 0 ? safe : relative + "/" + safe;
                var childRemote = PathSafety.JoinRemote(remote, node.Name);

                if (exclusions.IsExcluded(childRelative))
                {
                    continue;
                }

                if (node.IsFolder)
                {
                    pending.Push((childRemote, childRelative));
                }
                else if (extensions.Count == 0 || extensions.Contains(Path.GetExtension(safe).TrimStart('.')))
                {
                    if (minSize > 0 && node.Size is not null && node.Size.Value < minSize)
                    {
                        continue;
                    }

                    files.Add((childRemote, childRelative, node));
                }
            }

            if (_config.RequestDelayMs > 0)
            {
                await Task.Delay(_config.RequestDelayMs, cancellationToken).ConfigureAwait(false);
            }
        }

        _log($"Found {files.Count} matching file(s) in {remoteRoot}.");

        var limitBytes = _config.MaxMirrorSizeGb > 0 ? _config.MaxMirrorSizeGb * 1024L * 1024L * 1024L : 0;
        var tracked = manifest.Values.Sum(e => e.Size);
        var limitReported = false;
        var toDownload = new List<PendingDownload>();

        for (var i = 0; i < files.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress(files.Count == 0 ? 0.3 : 0.3 * i / files.Count);

            var (remote, relative, node) = files[i];
            seen.Add(relative);

            var localPath = Path.Combine(localRoot, relative.Replace('/', Path.DirectorySeparatorChar));
            if (!PathSafety.IsUnder(localRoot, localPath))
            {
                Warn(report, $"Skipped {remote}: resolves outside of the mirror folder.");
                report.Skipped++;
                continue;
            }

            var entry = new ManifestEntry { Size = node.Size ?? 0, Stamp = node.Stamp, Sha1 = node.Sha1 };
            var upToDate = false;

            if (File.Exists(localPath))
            {
                var localSize = new FileInfo(localPath).Length;
                var sizeMatches = node.Size is null || localSize == node.Size.Value;
                if (sizeMatches)
                {
                    if (manifest.TryGetValue(relative, out var known))
                    {
                        upToDate = known.Stamp == node.Stamp && known.Size == entry.Size;
                    }
                    else
                    {
                        upToDate = true;
                    }
                }
            }

            if (upToDate)
            {
                manifest[relative] = entry;
                report.Skipped++;
                continue;
            }

            if (limitBytes > 0 && tracked + (node.Size ?? 0) > limitBytes)
            {
                if (!limitReported)
                {
                    Warn(report, $"Mirror size limit of {_config.MaxMirrorSizeGb} GB reached; remaining files were skipped.");
                    limitReported = true;
                }

                report.Skipped++;
                continue;
            }

            if (dryRun)
            {
                _log($"Would download {remote} ({FormatSize(node.Size)})");
                report.Downloaded++;
                report.BytesDownloaded += node.Size ?? 0;
                continue;
            }

            tracked += node.Size ?? 0;
            toDownload.Add(new PendingDownload(remote, relative, localPath, node, entry));
        }

        if (toDownload.Count > 0)
        {
            await DownloadPendingAsync(toDownload, manifest, localName, report, progress, cancellationToken).ConfigureAwait(false);
        }

        if (_config.DeleteRemovedFiles && !dryRun)
        {
            DeleteRemoved(localName, localRoot, manifest, seen, walkComplete, report);
        }
        else if (_config.DeleteRemovedFiles && dryRun)
        {
            var stale = manifest.Keys.Count(k => !seen.Contains(k));
            if (stale > 0)
            {
                _log($"Would delete {stale} file(s) that no longer exist in Proton Drive.");
            }
        }

        if (!dryRun)
        {
            _manifests.Save(localName, manifest);
        }

        progress(1);
    }


    private sealed record PendingDownload(string Remote, string Relative, string LocalPath, RemoteNode Node, ManifestEntry Entry);

    private static string ParentOf(string remote)
    {
        var index = remote.LastIndexOf('/');
        return index <= 0 ? "/" : remote.Substring(0, index);
    }

    private void PlaceFile(string source, string localPath, RemoteNode node)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(localPath)!);
        File.Move(source, localPath, true);

        var modified = _config.PreserveModifiedTime ? ListingParser.TryParseStamp(node.Stamp) : null;
        if (modified is not null)
        {
            File.SetLastWriteTimeUtc(localPath, modified.Value);
        }
    }

    private void RecordSuccess(PendingDownload item, Dictionary<string, ManifestEntry> manifest, SyncReport report)
    {
        manifest[item.Relative] = item.Entry;
        report.Downloaded++;
        report.BytesDownloaded += item.Node.Size ?? 0;
    }

    private async Task DownloadPendingAsync(
        List<PendingDownload> pending,
        Dictionary<string, ManifestEntry> manifest,
        string localName,
        SyncReport report,
        Action<double> progress,
        CancellationToken cancellationToken)
    {
        var batchSize = Settings.BatchSize(_config);
        var total = pending.Count;
        var done = 0;

        foreach (var group in pending.GroupBy(p => ParentOf(p.Remote)))
        {
            foreach (var chunk in group.Chunk(batchSize))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var leftovers = new List<PendingDownload>();

                if (chunk.Length == 1)
                {
                    leftovers.AddRange(chunk);
                }
                else
                {
                    await TryBatchAsync(chunk, leftovers, manifest, report, cancellationToken).ConfigureAwait(false);
                }

                foreach (var item in leftovers)
                {
                    var ok = await DownloadWithRetryAsync(item.Remote, item.LocalPath, item.Node, report, cancellationToken).ConfigureAwait(false);
                    if (ok)
                    {
                        RecordSuccess(item, manifest, report);
                    }
                    else
                    {
                        report.Failed++;
                    }
                }

                _manifests.Save(localName, manifest);
                done += chunk.Length;
                progress(0.3 + (0.7 * done / total));

                if (_config.RequestDelayMs > 0)
                {
                    await Task.Delay(_config.RequestDelayMs, cancellationToken).ConfigureAwait(false);
                }
            }
        }
    }

    private async Task TryBatchAsync(
        PendingDownload[] chunk,
        List<PendingDownload> leftovers,
        Dictionary<string, ManifestEntry> manifest,
        SyncReport report,
        CancellationToken cancellationToken)
    {
        var temp = Path.Combine(_mirrorRoot, ".protonfin-tmp", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(temp);
            _log($"Downloading {chunk.Length} files from {ParentOf(chunk[0].Remote)}");

            try
            {
                await _client
                    .DownloadBatchAsync(chunk.Select(c => c.Remote).ToList(), temp, TimeSpan.FromMinutes(Math.Max(0, _config.StallTimeoutMinutes)), cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is CliStalledException || ex is TimeoutException)
            {
                _log("The batch had problems, checking each file: " + ex.Message.Split('\n')[0]);
            }

            foreach (var item in chunk)
            {
                var produced = FindProduced(temp, item);
                if (produced is null)
                {
                    leftovers.Add(item);
                    continue;
                }

                try
                {
                    PlaceFile(produced, item.LocalPath, item.Node);
                    RecordSuccess(item, manifest, report);
                }
                catch (IOException ex)
                {
                    _logger.LogWarning(ex, "Protonfin file system error while placing {Remote}", item.Remote);
                    Fail(report, $"File system error for {item.Remote}: {ex.Message}");
                    report.Failed++;
                }
            }
        }
        finally
        {
            TryDeleteDirectory(temp);
        }
    }

    private static string? FindProduced(string temp, PendingDownload item)
    {
        foreach (var name in new[] { item.Node.Name, Path.GetFileName(item.Relative) })
        {
            if (string.IsNullOrEmpty(name) || Path.GetFileName(name) != name)
            {
                continue;
            }

            var path = Path.Combine(temp, name);
            if (!File.Exists(path))
            {
                continue;
            }

            if (item.Node.Size is not null && new FileInfo(path).Length != item.Node.Size.Value)
            {
                return null;
            }

            return path;
        }

        return null;
    }

    private async Task<bool> DownloadWithRetryAsync(
        string remote,
        string localPath,
        RemoteNode node,
        SyncReport report,
        CancellationToken cancellationToken)
    {
        var maxRetries = Settings.Retries(_config);
        for (var attempt = 0; attempt <= maxRetries; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var temp = Path.Combine(_mirrorRoot, ".protonfin-tmp", Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(temp);
                _log($"Downloading {remote} ({FormatSize(node.Size)})");

                await _client
                    .DownloadFileAsync(remote, temp, TimeSpan.FromMinutes(Math.Max(0, _config.StallTimeoutMinutes)), cancellationToken)
                    .ConfigureAwait(false);

                var produced = new DirectoryInfo(temp).GetFiles("*", SearchOption.AllDirectories);
                if (produced.Length != 1)
                {
                    throw new InvalidOperationException($"Expected one downloaded file for {remote} but found {produced.Length}.");
                }

                var file = produced[0];
                if (node.Size is not null && file.Length != node.Size.Value)
                {
                    throw new InvalidOperationException($"Size mismatch for {remote}: expected {node.Size.Value} bytes, got {file.Length}.");
                }

                PlaceFile(file.FullName, localPath, node);
                return true;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (CliNotFoundException)
            {
                throw;
            }
            catch (IOException ex)
            {
                _logger.LogWarning(ex, "Protonfin file system error while downloading {Remote}", remote);
                Fail(report, $"File system error for {remote}: {ex.Message}");
                return false;
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is CliStalledException || ex is TimeoutException)
            {
                if (attempt == maxRetries)
                {
                    Fail(report, ex.Message);
                    return false;
                }

                _log($"Retrying {remote} after error: {ex.Message}");
                await Task.Delay(TimeSpan.FromSeconds(5 * (attempt + 1)), cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                TryDeleteDirectory(temp);
            }
        }

        return false;
    }

    private void DeleteRemoved(
        string localName,
        string localRoot,
        Dictionary<string, ManifestEntry> manifest,
        HashSet<string> seen,
        bool walkComplete,
        SyncReport report)
    {
        if (!walkComplete)
        {
            Warn(report, $"Deletion skipped for '{localName}' because the Proton Drive listing was incomplete.");
            return;
        }

        var stale = manifest.Keys.Where(k => !seen.Contains(k)).ToList();
        if (stale.Count == 0)
        {
            return;
        }

        if (seen.Count == 0 || (stale.Count >= 20 && stale.Count * 2 > manifest.Count))
        {
            Warn(report, $"Deletion skipped for '{localName}': {stale.Count} of {manifest.Count} tracked files would be removed, which looks unsafe.");
            return;
        }

        foreach (var relative in stale)
        {
            var path = Path.Combine(localRoot, relative.Replace('/', Path.DirectorySeparatorChar));
            if (PathSafety.IsUnder(localRoot, path) && File.Exists(path))
            {
                try
                {
                    File.Delete(path);
                    report.Deleted++;
                    _log($"Deleted {path}");
                }
                catch (IOException ex)
                {
                    Fail(report, $"Could not delete {path}: {ex.Message}");
                    continue;
                }
                catch (UnauthorizedAccessException ex)
                {
                    Fail(report, $"Could not delete {path}: {ex.Message}");
                    continue;
                }
            }

            manifest.Remove(relative);
        }

        RemoveEmptyDirectories(localRoot);
    }

    private static void RemoveEmptyDirectories(string root)
    {
        if (!Directory.Exists(root))
        {
            return;
        }

        foreach (var directory in Directory.GetDirectories(root, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length))
        {
            try
            {
                if (!Directory.EnumerateFileSystemEntries(directory).Any())
                {
                    Directory.Delete(directory);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static HashSet<string> ParseExtensions(string? value)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in (value ?? string.Empty).Split(new[] { ',', ';', ' ', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = part.Trim().TrimStart('.');
            if (trimmed == "*")
            {
                return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            }

            if (trimmed.Length > 0)
            {
                set.Add(trimmed);
            }
        }

        return set;
    }

    private static string FormatSize(long? size)
    {
        if (size is null)
        {
            return "unknown size";
        }

        double value = size.Value;
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return $"{value:0.#} {units[unit]}";
    }

    private void Warn(SyncReport report, string message)
    {
        message = LogRedactor.Redact(message, _config.RedactLogs);
        report.Warnings.Add(message);
        _log("Warning: " + message);
    }

    private void Fail(SyncReport report, string message)
    {
        message = LogRedactor.Redact(message, _config.RedactLogs);
        report.Errors.Add(message);
        _log("Error: " + message);
    }
}
