using System.Text.RegularExpressions;
using Jellyfin.Plugin.Protonfin.Configuration;

namespace Jellyfin.Plugin.Protonfin.Services;

public static class Settings
{
    private static readonly Regex UmaskPattern = new("^[0-7]{3,4}$", RegexOptions.Compiled);

    public static int Retries(PluginConfiguration config) => Math.Clamp(config.DownloadRetries, 0, 5);

    public static int BatchSize(PluginConfiguration config) => Math.Clamp(config.DownloadBatchSize, 1, 100);

    public static int HistoryLength(PluginConfiguration config) => Math.Clamp(config.HistoryLength, 5, 100);

    public static int StartupDelayMinutes(PluginConfiguration config) => Math.Clamp(config.StartupSyncDelayMinutes, 1, 120);

    public static int MaxMountRetries(PluginConfiguration config) => Math.Clamp(config.MaxMountRetries, 0, 10);

    public static long MinFileSizeBytes(PluginConfiguration config) => Math.Max(0, config.MinFileSizeMb) * 1024L * 1024L;

    public static string? CliDataDirectory(PluginConfiguration config)
    {
        var mode = (config.CliDataMode ?? string.Empty).Trim().ToLowerInvariant();
        if (mode == "plugin")
        {
            var folder = Plugin.Instance?.DataFolderPath;
            return string.IsNullOrEmpty(folder) ? null : Path.Combine(folder, "cli");
        }

        if (mode == "custom")
        {
            var custom = (config.CliDataDirectory ?? string.Empty).Trim();
            return custom.Length > 0 && Path.IsPathRooted(custom) ? custom : null;
        }

        return null;
    }

    public static bool IsOlderThan(string? version, string minimum)
    {
        if (!TryParse(version, out var found) || !TryParse(minimum, out var wanted))
        {
            return false;
        }

        return found < wanted;
    }

    private static bool TryParse(string? text, out Version version)
    {
        version = new Version(0, 0, 0);
        var match = Regex.Match(text ?? string.Empty, @"^\s*v?(\d+)\.(\d+)(?:\.(\d+))?");
        if (!match.Success)
        {
            return false;
        }

        version = new Version(int.Parse(match.Groups[1].Value), int.Parse(match.Groups[2].Value), match.Groups[3].Success ? int.Parse(match.Groups[3].Value) : 0);
        return true;
    }

    public static string Umask(PluginConfiguration config)
    {
        var value = (config.Umask ?? string.Empty).Trim();
        return UmaskPattern.IsMatch(value) ? value : "022";
    }

    public static bool InheritEnvironment(PluginConfiguration config)
    {
        return string.Equals((config.EnvironmentMode ?? string.Empty).Trim(), "inherit", StringComparison.OrdinalIgnoreCase);
    }
}
