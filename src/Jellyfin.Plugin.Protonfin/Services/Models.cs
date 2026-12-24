namespace Jellyfin.Plugin.Protonfin.Services;

public sealed record RemoteNode(string Name, bool IsFolder, long? Size, string? Stamp, string? Sha1);

public sealed record CliResult(int ExitCode, string StdOut, string StdErr);

public sealed class CliNotFoundException : Exception
{
    public CliNotFoundException(string path, Exception inner)
        : base($"Proton Drive CLI not found or not executable: {path}", inner)
    {
    }
}

public sealed class CliStalledException : Exception
{
    public CliStalledException(TimeSpan timeout)
        : base($"Proton Drive CLI made no progress for {timeout.TotalMinutes:0} minutes and was stopped.")
    {
    }
}

public sealed class SyncReport
{
    public DateTimeOffset StartedAt { get; set; }

    public DateTimeOffset? FinishedAt { get; set; }

    public bool DryRun { get; set; }

    public bool Cancelled { get; set; }

    public int Downloaded { get; set; }

    public int Skipped { get; set; }

    public int Failed { get; set; }

    public int Deleted { get; set; }

    public long BytesDownloaded { get; set; }

    public List<string> Errors { get; set; } = new();

    public List<string> Warnings { get; set; } = new();

    /// <summary>Files an update wrote or removed, so that only those are looked at again.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public List<string> ChangedPaths { get; } = new();
}

public sealed class ManifestEntry
{
    public long Size { get; set; }

    public string? Stamp { get; set; }

    public string? Sha1 { get; set; }
}
