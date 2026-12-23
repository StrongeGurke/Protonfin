using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Jellyfin.Plugin.Protonfin.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Protonfin.Services;

/// <summary>
/// Installs the bridge that belongs to this plugin version. The download comes from the project's own
/// release and is only used if it matches the checksum compiled into the plugin.
/// </summary>
public sealed class BridgeInstaller : IDisposable
{
    private readonly BridgeManager _bridge;
    private readonly ILogger<BridgeInstaller> _logger;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromMinutes(15) };
    private readonly SemaphoreSlim _gate = new(1, 1);

    public BridgeInstaller(BridgeManager bridge, ILogger<BridgeInstaller> logger)
    {
        _bridge = bridge;
        _logger = logger;
    }

    public bool IsRunning => _gate.CurrentCount == 0;

    private static string? Asset => !OperatingSystem.IsLinux() ? null : RuntimeInformation.OSArchitecture switch
    {
        Architecture.X64 => "protonfin-bridge-linux-x64-baseline",
        Architecture.Arm64 => "protonfin-bridge-linux-arm64",
        _ => null,
    };

    private static string? ExpectedChecksum
    {
        get
        {
            var key = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "BridgeSha256Arm64" : "BridgeSha256X64";
            var value = typeof(BridgeInstaller).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                .FirstOrDefault(a => a.Key == key)?.Value;
            return value is { Length: 64 } ? value : null;
        }
    }

    /// <summary>Whether this build and platform support the one click installation.</summary>
    public static bool CanInstall => Asset is not null && ExpectedChecksum is not null;

    public static string Target(string dataFolder) => Path.Combine(dataFolder, "bridge", "protonfin-bridge");

    /// <summary>True if the installed bridge is not the one this plugin version was released with.</summary>
    public static bool IsOutdated(string dataFolder)
    {
        var target = Target(dataFolder);
        return CanInstall && File.Exists(target) && !string.Equals(Checksum(target), ExpectedChecksum, StringComparison.OrdinalIgnoreCase);
    }

    public async Task InstallAsync(PluginConfiguration config, string dataFolder, CancellationToken cancellationToken)
    {
        if (!CanInstall)
        {
            throw new InvalidOperationException("Automatic installation is not available on this system. Copy protonfin-bridge yourself.");
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var version = typeof(BridgeInstaller).Assembly.GetName().Version!.ToString(3);
            var url = $"https://github.com/StrongeGurke/Protonfin/releases/download/v{version}/{Asset}";
            var target = Target(dataFolder);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var temp = target + ".download";
            try
            {
                using (var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
                {
                    response.EnsureSuccessStatusCode();
                    var file = File.Create(temp);
                    await using (file.ConfigureAwait(false))
                    {
                        await response.Content.CopyToAsync(file, cancellationToken).ConfigureAwait(false);
                    }
                }

                if (!string.Equals(Checksum(temp), ExpectedChecksum, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException("The downloaded bridge does not match its checksum and was discarded.");
                }

                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute);
                }

                await _bridge.StopAsync(cancellationToken).ConfigureAwait(false);
                File.Move(temp, target, true);
                _logger.LogInformation("Protonfin: installed bridge {Version}", version);
            }
            finally
            {
                if (File.Exists(temp))
                {
                    File.Delete(temp);
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        _http.Dispose();
        _gate.Dispose();
    }

    private static string Checksum(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}
