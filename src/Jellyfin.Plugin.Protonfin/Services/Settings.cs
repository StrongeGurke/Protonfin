using System.Text.RegularExpressions;
using Jellyfin.Plugin.Protonfin.Configuration;

namespace Jellyfin.Plugin.Protonfin.Services;

public static class Settings
{
    private static readonly Regex UmaskPattern = new("^[0-7]{3,4}$", RegexOptions.Compiled);

    public static int Retries(PluginConfiguration config) => Math.Clamp(config.DownloadRetries, 0, 5);

    public static int HistoryLength(PluginConfiguration config) => Math.Clamp(config.HistoryLength, 5, 100);

    public static int StartupDelayMinutes(PluginConfiguration config) => Math.Clamp(config.StartupSyncDelayMinutes, 1, 120);

    public static int MaxMountRetries(PluginConfiguration config) => Math.Clamp(config.MaxMountRetries, 0, 10);

    public static long MinFileSizeBytes(PluginConfiguration config) => Math.Max(0, config.MinFileSizeMb) * 1024L * 1024L;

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
