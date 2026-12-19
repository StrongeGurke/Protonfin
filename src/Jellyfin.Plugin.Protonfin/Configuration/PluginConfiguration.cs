using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.Protonfin.Configuration;

public class FolderMapping
{
    public string Name { get; set; } = string.Empty;

    public string RemotePath { get; set; } = string.Empty;

    public bool Enabled { get; set; } = true;
}

public class PluginConfiguration : BasePluginConfiguration
{
    public const string DefaultExtensions =
        "mkv,mp4,m4v,avi,mov,wmv,ts,m2ts,webm,mpg,mpeg,mp3,flac,m4a,m4b,aac,ogg,opus,wav,srt,ass,ssa,sub,idx,vtt,nfo,jpg,jpeg,png,webp";

    public string CliPath { get; set; } = "proton-drive";

    public string CredentialStore { get; set; } = "keychain";

    public string ExtraEnvironment { get; set; } = string.Empty;

    public string MirrorRoot { get; set; } = string.Empty;

    public List<FolderMapping> Mappings { get; set; } = new();

    public string FileExtensions { get; set; } = DefaultExtensions;

    public bool DeleteRemovedFiles { get; set; }

    public bool RefreshLibrariesAfterSync { get; set; } = true;

    public int RequestDelayMs { get; set; } = 500;

    public int StallTimeoutMinutes { get; set; } = 10;

    public int MaxMirrorSizeGb { get; set; }
}
