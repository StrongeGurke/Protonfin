using Jellyfin.Plugin.Protonfin.Configuration;

namespace Jellyfin.Plugin.Protonfin.Services;

/// <summary>What the library was built from. While that stays the same, another update finds nothing.</summary>
public sealed record UpdateState(string Settings, long Changes, DateTime At)
{
    public static UpdateState Of(PluginConfiguration config, string root, BridgeChanges? changes, DateTime now)
        => new(
            string.Join(
                '\n',
                config.Mappings.Where(m => m.Enabled).Select(m => m.Name + "\t" + m.RemotePath)
                    .Append(root)
                    .Append(config.BridgePort.ToString(System.Globalization.CultureInfo.InvariantCulture))
                    .Append(config.ExcludePatterns)
                    .Append(config.MinFileSizeMb.ToString(System.Globalization.CultureInfo.InvariantCulture))
                    .Append(config.ProtectRemovals.ToString())),
            changes?.Count ?? -1,
            now);

    public static bool IsCurrent(UpdateState? last, PluginConfiguration config, string root, BridgeChanges? changes, DateTime now)
        => last is not null
            && config.AutoUpdate
            && config.FullCheckHours > 0
            && changes is { Watching: true }
            // Only the own files are followed, not computers and what others share.
            && config.Mappings.Where(m => m.Enabled).All(m => (PathSafety.NormalizeRemotePath(m.RemotePath) + "/").StartsWith("/my-files/", StringComparison.Ordinal))
            && Directory.Exists(root)
            && now - last.At < TimeSpan.FromHours(Math.Min(config.FullCheckHours, 168)) - TimeSpan.FromMinutes(5)
            && last == Of(config, root, changes, last.At);
}
