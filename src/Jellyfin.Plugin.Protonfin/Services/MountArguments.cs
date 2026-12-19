using System.Diagnostics;
using Jellyfin.Plugin.Protonfin.Configuration;

namespace Jellyfin.Plugin.Protonfin.Services;

public static class MountArguments
{
    public static readonly string[] CacheModes = { "off", "minimal", "full" };

    public static string NormalizeCacheMode(string? mode)
    {
        var value = (mode ?? string.Empty).Trim().ToLowerInvariant();
        return Array.IndexOf(CacheModes, value) >= 0 ? value : "full";
    }

    public static bool IsValidRemote(string? remote)
    {
        if (string.IsNullOrWhiteSpace(remote))
        {
            return false;
        }

        var value = remote.Trim();
        if (value.Length > 1024 || value[0] == '-')
        {
            return false;
        }

        foreach (var c in value)
        {
            if (char.IsControl(c))
            {
                return false;
            }
        }

        return value.Contains(':') || Path.IsPathRooted(value);
    }

    public static bool IsValidMountPoint(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 4096)
        {
            return false;
        }

        foreach (var c in path)
        {
            if (char.IsControl(c))
            {
                return false;
            }
        }

        if (!Path.IsPathRooted(path))
        {
            return false;
        }

        var full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return full.Length > 3 && full != Path.GetPathRoot(full)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    public static List<string> SplitExtraArguments(string? text)
    {
        var result = new List<string>();
        foreach (var line in (text ?? string.Empty).Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.Length > 0 && !trimmed.StartsWith('#'))
            {
                result.Add(trimmed);
            }
        }

        return result;
    }

    public static List<string> Build(PluginConfiguration config, string mountPoint, string cacheDirectory)
    {
        var args = new List<string>
        {
            "mount",
            config.RcloneRemote.Trim(),
            mountPoint,
            "--read-only",
            "--log-level",
            "NOTICE",
        };

        if (!string.IsNullOrWhiteSpace(config.RcloneConfigPath))
        {
            args.Add("--config");
            args.Add(config.RcloneConfigPath.Trim());
        }

        var mode = NormalizeCacheMode(config.CacheMode);
        args.Add("--vfs-cache-mode");
        args.Add(mode);

        if (mode != "off")
        {
            args.Add("--cache-dir");
            args.Add(cacheDirectory);
            args.Add("--vfs-cache-max-size");
            args.Add(Math.Max(1, config.CacheMaxSizeGb) + "G");
            args.Add("--vfs-cache-max-age");
            args.Add(Math.Max(1, config.CacheMaxAgeHours) + "h");
        }

        args.Add("--vfs-read-ahead");
        args.Add(Math.Max(0, config.ReadAheadMb) + "M");
        args.Add("--buffer-size");
        args.Add(Math.Max(0, config.BufferSizeMb) + "M");
        args.Add("--dir-cache-time");
        args.Add(Math.Max(1, config.DirCacheMinutes) + "m");
        args.Add("--attr-timeout");
        args.Add("1m");

        if (config.TransactionsPerSecond > 0)
        {
            args.Add("--tpslimit");
            args.Add(config.TransactionsPerSecond.ToString(System.Globalization.CultureInfo.InvariantCulture));
            args.Add("--tpslimit-burst");
            args.Add(config.TransactionsPerSecond.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        args.AddRange(SplitExtraArguments(config.ExtraRcloneArguments));
        return args;
    }

    public static ProcessStartInfo CreateStartInfo(PluginConfiguration config, IEnumerable<string> arguments)
    {
        var path = string.IsNullOrWhiteSpace(config.RclonePath) ? "rclone" : config.RclonePath.Trim();
        var info = new ProcessStartInfo
        {
            FileName = path,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
        };

        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        CliRunner.ApplyEnvironment(info, config.RcloneEnvironment);
        return info;
    }
}
