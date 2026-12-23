using System.Runtime.InteropServices;
using System.Text;
using Jellyfin.Plugin.Protonfin.Configuration;

namespace Jellyfin.Plugin.Protonfin.Services;

public static class DiagnosticsBuilder
{
    public static string Build(
        PluginConfiguration config,
        string? cliVersion,
        string? rcloneVersion,
        MountStatus mount,
        SyncReport? lastReport)
    {
        var builder = new StringBuilder();
        builder.AppendLine("Protonfin diagnostics");
        builder.AppendLine("Plugin version: " + typeof(DiagnosticsBuilder).Assembly.GetName().Version);
        builder.AppendLine($"Runtime: .NET {Environment.Version} on {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})");
        builder.AppendLine("Proton Drive CLI: " + (cliVersion ?? "not detected"));
        builder.AppendLine("rclone: " + (rcloneVersion ?? "not detected"));
        builder.AppendLine("FUSE available: " + MountProbe.FuseAvailable());
        builder.AppendLine();
        builder.AppendLine("Native settings");
        builder.AppendLine($"  enabled: {config.NativeEnabled}, port: {config.BridgePort}, cache MB: {config.NativeCacheMb}, read ahead: {config.NativeReadAhead}, custom bridge path: {!string.IsNullOrWhiteSpace(config.BridgePath)}");
        builder.AppendLine();
        builder.AppendLine("Mirror settings");
        builder.AppendLine($"  folders: {config.Mappings.Count} ({config.Mappings.Count(m => m.Enabled)} enabled)");
        builder.AppendLine("  credential store: " + config.CredentialStore);
        builder.AppendLine("  extensions: " + (string.IsNullOrWhiteSpace(config.FileExtensions) ? "all" : "custom list"));
        builder.AppendLine($"  exclusion rules: {new GlobMatcher(config.ExcludePatterns).HasRules}, min size MB: {config.MinFileSizeMb}");
        builder.AppendLine($"  delete removed: {config.DeleteRemovedFiles}, refresh libraries: {config.RefreshLibrariesAfterSync}, preserve time: {config.PreserveModifiedTime}");
        builder.AppendLine($"  delay ms: {config.RequestDelayMs}, retries: {Settings.Retries(config)}, stall minutes: {config.StallTimeoutMinutes}, size limit GB: {config.MaxMirrorSizeGb}");
        builder.AppendLine($"  sync on startup: {config.SyncOnStartup}");
        builder.AppendLine();
        builder.AppendLine("Stream settings");
        builder.AppendLine($"  enabled: {config.StreamEnabled}, auto mount: {config.MountAutoStart}, allow other: {config.AllowOther}");
        builder.AppendLine($"  cache mode: {MountArguments.NormalizeCacheMode(config.CacheMode)}, size GB: {config.CacheMaxSizeGb}, age h: {config.CacheMaxAgeHours}");
        builder.AppendLine($"  read ahead MB: {config.ReadAheadMb}, buffer MB: {config.BufferSizeMb}, dir cache min: {config.DirCacheMinutes}, tps: {config.TransactionsPerSecond}");
        builder.AppendLine($"  remote configured: {!string.IsNullOrWhiteSpace(config.RcloneRemote)}, extra arguments: {MountArguments.SplitExtraArguments(config.ExtraRcloneArguments).Count}");
        builder.AppendLine($"  environment mode: {config.EnvironmentMode}, log redaction: {config.RedactLogs}");
        builder.AppendLine($"  mount state: {mount.State}" + (mount.Message is null ? string.Empty : " - " + mount.Message));
        builder.AppendLine();
        if (lastReport is null)
        {
            builder.AppendLine("Last sync: none since startup");
        }
        else
        {
            builder.AppendLine($"Last sync: {lastReport.StartedAt:u}, downloaded {lastReport.Downloaded}, unchanged {lastReport.Skipped}, deleted {lastReport.Deleted}, failed {lastReport.Failed}, dry run {lastReport.DryRun}, cancelled {lastReport.Cancelled}");
            foreach (var error in lastReport.Errors.Take(10))
            {
                builder.AppendLine("  error: " + error);
            }
        }

        if (mount.Log.Count > 0)
        {
            builder.AppendLine();
            builder.AppendLine("Mount log (last lines)");
            foreach (var line in mount.Log.Skip(Math.Max(0, mount.Log.Count - 15)))
            {
                builder.AppendLine("  " + line);
            }
        }

        return Scrub(LogRedactor.Redact(builder.ToString(), true));
    }

    private static string Scrub(string text)
    {
        var result = text;
        var home = Environment.GetEnvironmentVariable("HOME") ?? Environment.GetEnvironmentVariable("USERPROFILE");
        if (!string.IsNullOrEmpty(home) && home.Length > 3)
        {
            result = result.Replace(home, "~", StringComparison.Ordinal);
        }

        var user = Environment.UserName;
        if (!string.IsNullOrEmpty(user) && user.Length > 3)
        {
            result = result.Replace(user, "<user>", StringComparison.Ordinal);
        }

        return result;
    }
}
