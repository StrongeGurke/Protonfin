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

    public string ExcludePatterns { get; set; } = string.Empty;

    public int MinFileSizeMb { get; set; }

    public bool PreserveModifiedTime { get; set; } = true;

    public int DownloadRetries { get; set; } = 2;

    public int DownloadBatchSize { get; set; } = 25;

    public string CliDataMode { get; set; } = "default";

    public string CliDataDirectory { get; set; } = string.Empty;

    public bool SyncOnStartup { get; set; }

    public int StartupSyncDelayMinutes { get; set; } = 5;

    public int HistoryLength { get; set; } = 20;

    public bool NativeEnabled { get; set; }

    public string BridgePath { get; set; } = string.Empty;

    public int BridgePort { get; set; } = 8765;

    public string BridgeCredentialStore { get; set; } = "unsafe_file";

    public string NativeRoot { get; set; } = string.Empty;

    public int NativeCacheMb { get; set; } = 256;

    public int NativeReadAhead { get; set; } = 8;

    /// <summary>The bridge gives its memory cache back after this many minutes without playback. 0 keeps it.</summary>
    public int NativeIdleMinutes { get; set; } = 10;

    public bool PreloadNextEpisode { get; set; } = true;

    public int NativeDiskCacheGb { get; set; } = 5;

    public bool InstantStart { get; set; } = true;

    public bool AutoUpdate { get; set; } = true;

    /// <summary>While changes are followed and there are none, the regular update only runs this often. 0: every time.</summary>
    public int FullCheckHours { get; set; } = 6;

    /// <summary>How many new files are inspected at the same time.</summary>
    public int MediaInfoParallel { get; set; } = 2;

    public bool ProtectRemovals { get; set; } = true;

    public bool StreamEnabled { get; set; }

    public string RclonePath { get; set; } = "rclone";

    public string RcloneConfigPath { get; set; } = string.Empty;

    public string RcloneRemote { get; set; } = string.Empty;

    public string MountPoint { get; set; } = string.Empty;

    public bool MountAutoStart { get; set; } = true;

    public string CacheMode { get; set; } = "full";

    public string CacheDirectory { get; set; } = string.Empty;

    public int CacheMaxSizeGb { get; set; } = 20;

    public int CacheMaxAgeHours { get; set; } = 24;

    public int ReadAheadMb { get; set; } = 128;

    public int BufferSizeMb { get; set; } = 32;

    public int DirCacheMinutes { get; set; } = 30;

    public int TransactionsPerSecond { get; set; } = 4;

    public string RcloneEnvironment { get; set; } = string.Empty;

    public string ExtraRcloneArguments { get; set; } = string.Empty;

    public bool AllowOther { get; set; }

    public string Umask { get; set; } = "022";

    public int MaxMountRetries { get; set; } = 3;

    public string EnvironmentMode { get; set; } = "filtered";

    public bool RedactLogs { get; set; } = true;

    public string UiTheme { get; set; } = "auto";

    public string UiAccent { get; set; } = string.Empty;

    public string UiDensity { get; set; } = "comfortable";

    public int UiRadius { get; set; } = 12;

    public bool UiShowHelp { get; set; } = true;

    public int UiLogLines { get; set; } = 100;

    public int UiLogFontSize { get; set; } = 12;

    public string UiSizeUnits { get; set; } = "binary";

    public string UiTimeFormat { get; set; } = "local";

    public string UiLayout { get; set; } = "tabs";

    public string UiDefaultTab { get; set; } = "home";

    public string UiLanguage { get; set; } = "auto";

    public int UiRefreshSeconds { get; set; } = 2;

    public bool UiConfirmActions { get; set; } = true;
}
