using Jellyfin.Plugin.Protonfin.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.Protonfin;

public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    public static readonly Guid PluginId = new("c0ad8f38-0b15-459c-a423-acf8763534ce");

    private readonly IApplicationPaths _applicationPaths;

    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        _applicationPaths = applicationPaths;
        Instance = this;
    }

    public static Plugin? Instance { get; private set; }

    public override string Name => "Protonfin";

    public override Guid Id => PluginId;

    public override string Description => "Beta. Brings Proton Drive into Jellyfin with native streaming through the Proton Drive SDK, mirroring, or an rclone mount.";

    public string DefaultMirrorRoot => Path.Combine(_applicationPaths.DataPath, "protonfin", "library");

    public string DefaultNativeRoot => Path.Combine(_applicationPaths.DataPath, "protonfin", "native");

    public string GetNativeRoot()
    {
        var configured = Configuration.NativeRoot?.Trim();
        return string.IsNullOrEmpty(configured) ? DefaultNativeRoot : configured;
    }

    public string DefaultMountPoint => Path.Combine(_applicationPaths.DataPath, "protonfin", "stream");

    public string DefaultCacheDirectory => Path.Combine(_applicationPaths.DataPath, "protonfin", "cache");

    public string GetMountPoint()
    {
        var configured = Configuration.MountPoint?.Trim();
        return string.IsNullOrEmpty(configured) ? DefaultMountPoint : configured;
    }

    public string GetCacheDirectory()
    {
        var configured = Configuration.CacheDirectory?.Trim();
        return string.IsNullOrEmpty(configured) ? DefaultCacheDirectory : configured;
    }

    public string GetMirrorRoot()
    {
        var configured = Configuration.MirrorRoot?.Trim();
        return string.IsNullOrEmpty(configured) ? DefaultMirrorRoot : configured;
    }

    public IEnumerable<PluginPageInfo> GetPages()
    {
        yield return new PluginPageInfo
        {
            Name = "Protonfin",
            EmbeddedResourcePath = GetType().Namespace + ".Configuration.configPage.html",
            EnableInMainMenu = true,
            MenuSection = "server",
            MenuIcon = "cloud",
            DisplayName = "Protonfin",
        };
    }
}
