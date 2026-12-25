using Jellyfin.Plugin.Protonfin.Configuration;

namespace Jellyfin.Plugin.Protonfin.Services;

/// <summary>What a library update needs from Proton Drive.</summary>
public interface INativeSource
{
    /// <summary>The content of a folder, by id or, for the top folder, by path.</summary>
    Task<List<BridgeEntry>> ListAsync(string? id, string path, CancellationToken cancellationToken);

    string StreamUrl(string id, string name);

    Task DownloadAsync(string url, string target, CancellationToken cancellationToken);
}

public sealed class BridgeSource : INativeSource
{
    private readonly BridgeManager _bridge;
    private readonly PluginConfiguration _config;

    public BridgeSource(BridgeManager bridge, PluginConfiguration config)
    {
        _bridge = bridge;
        _config = config;
    }

    public Task<List<BridgeEntry>> ListAsync(string? id, string path, CancellationToken cancellationToken)
        => id is null ? _bridge.ListPathAsync(_config, path, true, cancellationToken) : _bridge.ListIdAsync(_config, id, cancellationToken);

    public string StreamUrl(string id, string name) => _bridge.StreamUrl(_config, id, name);

    public Task DownloadAsync(string url, string target, CancellationToken cancellationToken) => _bridge.DownloadAsync(url, target, cancellationToken);
}
