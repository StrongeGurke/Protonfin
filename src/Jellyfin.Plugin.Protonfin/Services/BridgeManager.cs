using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Jellyfin.Plugin.Protonfin.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Protonfin.Services;

public sealed record BridgeEntry(string Id, string Name, string Type, long? Size, string? Modified);

public sealed record BridgeLogin(string State, string? Url, string? Message);

public sealed record BridgeChanges(bool Watching, long Count);

public sealed record BridgeStatus(string Version, bool SignedIn, BridgeLogin Login, BridgeChanges? Changes = null);

public sealed record WarmItem(string Id, double? Fraction);

/// <summary>
/// Runs the Protonfin bridge, the local service that streams from Proton Drive, and talks to it.
/// </summary>
public sealed class BridgeManager : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly ILogger<BridgeManager> _logger;
    private readonly string _cacheDirectory;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromMinutes(5) };
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Queue<string> _log = new();
    private Process? _process;
    private string _signature = string.Empty;
    private (string Token, string StreamKey)? _secrets;

    public BridgeManager(ILogger<BridgeManager> logger, IApplicationPaths paths)
    {
        _logger = logger;

        // In Jellyfin's cache folder, which backups leave out.
        _cacheDirectory = Path.Combine(paths.CachePath, "protonfin");
    }

    public bool IsRunning => _process is { HasExited: false };

    public string? LastError { get; private set; }

    public IReadOnlyList<string> RecentLog
    {
        get
        {
            lock (_log)
            {
                return _log.ToArray();
            }
        }
    }

    public static string BaseUrl(PluginConfiguration config) => $"http://127.0.0.1:{Port(config)}";

    public static int Port(PluginConfiguration config) => Math.Clamp(config.BridgePort, 1024, 65535);

    public static string ResolvePath(PluginConfiguration config, string dataFolder)
    {
        var configured = (config.BridgePath ?? string.Empty).Trim();
        if (configured.Length > 0)
        {
            return configured;
        }

        var bundled = Path.Combine(dataFolder, "bridge", OperatingSystem.IsWindows() ? "protonfin-bridge.exe" : "protonfin-bridge");
        return File.Exists(bundled) ? bundled : "protonfin-bridge";
    }

    /// <summary>The permanent link written into .strm files. It only grants access to this one file.</summary>
    public string StreamUrl(PluginConfiguration config, string id, string name)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(Secrets().StreamKey));
        var signature = Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(id)))
            .Replace('+', '-').Replace('/', '_').Substring(0, 32);
        return $"{BaseUrl(config)}/s/{signature}/{Uri.EscapeDataString(id)}/{Uri.EscapeDataString(name)}";
    }

    /// <summary>Starts the bridge if needed and restarts it when its settings changed.</summary>
    public async Task<bool> EnsureRunningAsync(CancellationToken cancellationToken)
    {
        var plugin = Plugin.Instance;
        if (plugin is null)
        {
            return false;
        }

        var config = plugin.Configuration;
        var path = ResolvePath(config, plugin.DataFolderPath);
        var signature = string.Join('|', path, Port(config), config.BridgeCredentialStore, config.NativeCacheMb, config.NativeReadAhead, config.NativeDiskCacheGb, config.NativeIdleMinutes);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (IsRunning && signature == _signature)
            {
                return true;
            }

            Kill();
            var info = new ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            info.ArgumentList.Add("serve");
            ProcessEnvironment.Filter(info, config);
            // The bridge is a private local service. Never let an inherited host environment
            // variable expose its file-streaming endpoint on the LAN or public interfaces.
            info.Environment["PROTONFIN_HOST"] = "127.0.0.1";

            var data = Path.Combine(plugin.DataFolderPath, "bridge-data");
            CreatePrivateDirectory(data);
            info.Environment["PROTON_DRIVE_CACHE_DIR"] = data;
            info.Environment["PROTON_DRIVE_CREDENTIALS_STORE"] = config.BridgeCredentialStore == "pass" ? "pass" : "unsafe_file";
            info.Environment["PROTON_DRIVE_LOG_LEVEL"] = "WARNING";
            info.Environment["PROTONFIN_TOKEN"] = Secrets().Token;
            info.Environment["PROTONFIN_STREAM_KEY"] = Secrets().StreamKey;
            info.Environment["PROTONFIN_PORT"] = Port(config).ToString(System.Globalization.CultureInfo.InvariantCulture);
            info.Environment["PROTONFIN_CACHE_MB"] = Math.Clamp(config.NativeCacheMb, 32, 4096).ToString(System.Globalization.CultureInfo.InvariantCulture);
            info.Environment["PROTONFIN_READ_AHEAD"] = Math.Clamp(config.NativeReadAhead, 0, 32).ToString(System.Globalization.CultureInfo.InvariantCulture);
            info.Environment["PROTONFIN_IDLE_MINUTES"] = Math.Clamp(config.NativeIdleMinutes, 0, 1440).ToString(System.Globalization.CultureInfo.InvariantCulture);
            info.Environment["PROTONFIN_EXIT_ON_STDIN_CLOSE"] = "1";
            info.Environment["PROTONFIN_DISK_CACHE_DIR"] = _cacheDirectory;
            info.Environment["PROTONFIN_DISK_CACHE_MB"] = (Math.Clamp(config.NativeDiskCacheGb, 0, 1000) * 1024).ToString(System.Globalization.CultureInfo.InvariantCulture);

            var process = new Process { StartInfo = info };
            process.OutputDataReceived += (_, e) => AddLog(e.Data);
            process.ErrorDataReceived += (_, e) => AddLog(e.Data);
            try
            {
                process.Start();
            }
            catch (Exception ex) when (ex is Win32Exception || ex is InvalidOperationException)
            {
                process.Dispose();
                LastError = $"Protonfin bridge not found or not executable: {path}";
                _logger.LogWarning(ex, "Protonfin could not start the bridge at {Path}", path);
                return false;
            }

            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            _process = process;
            _signature = signature;

            for (var i = 0; i < 100 && !process.HasExited; i++)
            {
                try
                {
                    await SendAsync<BridgeStatus>(config, HttpMethod.Get, "/status", cancellationToken).ConfigureAwait(false);
                    LastError = null;
                    return true;
                }
                catch (HttpRequestException)
                {
                    await Task.Delay(200, cancellationToken).ConfigureAwait(false);
                }
                catch (InvalidOperationException)
                {
                    break;
                }
            }

            LastError = "The bridge did not start. " + string.Join(' ', RecentLog.TakeLast(3));
            Kill();
            return false;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Kill();
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task<BridgeStatus> StatusAsync(PluginConfiguration config, CancellationToken cancellationToken)
        => SendAsync<BridgeStatus>(config, HttpMethod.Get, "/status", cancellationToken);

    public Task<BridgeLogin> LoginAsync(PluginConfiguration config, CancellationToken cancellationToken)
        => SendAsync<BridgeLogin>(config, HttpMethod.Post, "/auth/login", cancellationToken);

    public Task<JsonElement> LogoutAsync(PluginConfiguration config, CancellationToken cancellationToken)
        => SendAsync<JsonElement>(config, HttpMethod.Post, "/auth/logout", cancellationToken);

    /// <param name="follow">The library shows this folder: changes in it count from now on.</param>
    public Task<List<BridgeEntry>> ListPathAsync(PluginConfiguration config, string path, bool follow, CancellationToken cancellationToken)
        => ListAsync(config, "/list?path=" + Uri.EscapeDataString(path) + (follow ? "&follow" : string.Empty), cancellationToken);

    public Task<List<BridgeEntry>> ListIdAsync(PluginConfiguration config, string id, CancellationToken cancellationToken)
        => ListAsync(config, "/list?follow&id=" + Uri.EscapeDataString(id), cancellationToken);

    public Task<JsonElement> StatsAsync(PluginConfiguration config, CancellationToken cancellationToken)
        => SendAsync<JsonElement>(config, HttpMethod.Get, "/stats", cancellationToken);

    public Task<JsonElement> ClearCacheAsync(PluginConfiguration config, CancellationToken cancellationToken)
        => SendAsync<JsonElement>(config, HttpMethod.Post, "/cache/clear", cancellationToken);

    public Task<JsonElement> WarmAsync(PluginConfiguration config, IReadOnlyList<WarmItem> items, bool urgent, CancellationToken cancellationToken)
        => SendAsync<JsonElement>(config, HttpMethod.Post, "/warm", cancellationToken, new { items, urgent });

    /// <summary>The link of a streaming entry, or null if the item is not one of ours.</summary>
    public static string? StreamLink(PluginConfiguration config, BaseItem item)
    {
        if (item.Path is null || !item.Path.EndsWith(".strm", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        // Jellyfin remembers the link once it has looked at the file.
        var prefix = BaseUrl(config) + "/s/";
        var url = item.ShortcutPath;
        if (url?.StartsWith(prefix, StringComparison.Ordinal) != true)
        {
            try
            {
                url = File.ReadAllText(item.Path).Trim();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return null;
            }
        }

        return url.StartsWith(prefix, StringComparison.Ordinal) ? url : null;
    }

    /// <summary>The Proton Drive id inside a streaming entry, or null if the item is not one of ours.</summary>
    public static string? StreamId(PluginConfiguration config, BaseItem item)
    {
        var parts = StreamLink(config, item)?[(BaseUrl(config).Length + "/s/".Length)..].Split('/');
        return parts?.Length >= 3 ? Uri.UnescapeDataString(parts[1]) : null;
    }

    /// <summary>Reads a piece of a file for the plugin itself, behind everything players ask for.</summary>
    public async Task<ReadOnlyMemory<byte>> ReadRangeAsync(string url, long offset, int length, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Range = new RangeHeaderValue(offset, offset + length - 1);
        request.Headers.Add("X-Protonfin-Background", "1");
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
        {
            return ReadOnlyMemory<byte>.Empty;
        }

        response.EnsureSuccessStatusCode();
        return response.StatusCode == HttpStatusCode.PartialContent
            ? await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false)
            : throw new HttpRequestException("The bridge ignored the requested range.");
    }

    public async Task DownloadAsync(string url, string target, CancellationToken cancellationToken)
    {
        var temp = target + ".protonfin-part";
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

            File.Move(temp, target, true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }

    public void Dispose()
    {
        Kill();
        _http.Dispose();
        _gate.Dispose();
    }

    private static void CreatePrivateDirectory(string path)
    {
        Directory.CreateDirectory(path);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private (string Token, string StreamKey) Secrets()
    {
        if (_secrets is not null)
        {
            return _secrets.Value;
        }

        lock (_log)
        {
            if (_secrets is not null)
            {
                return _secrets.Value;
            }

            var folder = Plugin.Instance?.DataFolderPath ?? throw new InvalidOperationException("Protonfin is not initialised.");
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, "bridge-secrets");
            var lines = File.Exists(path) ? File.ReadAllLines(path) : Array.Empty<string>();
            if (lines.Length < 2 || lines[0].Length < 24 || lines[1].Length < 24)
            {
                lines = new[] { NewSecret(), NewSecret() };
                var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
                if (!OperatingSystem.IsWindows())
                {
                    options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                }

                using var writer = new StreamWriter(path, options);
                writer.WriteLine(lines[0]);
                writer.WriteLine(lines[1]);
            }

            _secrets = (lines[0], lines[1]);
            return _secrets.Value;
        }
    }

    private static string NewSecret() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    /// <summary>A listing survives the bridge restarting in the middle of an update.</summary>
    private async Task<List<BridgeEntry>> ListAsync(PluginConfiguration config, string path, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await SendAsync<List<BridgeEntry>>(config, HttpMethod.Get, path, cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException) when (attempt < 2)
            {
                await Task.Delay(TimeSpan.FromSeconds(2 * (attempt + 1)), cancellationToken).ConfigureAwait(false);
                await EnsureRunningAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task<T> SendAsync<T>(PluginConfiguration config, HttpMethod method, string path, CancellationToken cancellationToken, object? payload = null)
    {
        using var request = new HttpRequestMessage(method, BaseUrl(config) + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Secrets().Token);
        if (payload is not null)
        {
            request.Content = new StringContent(JsonSerializer.Serialize(payload, Json), Encoding.UTF8, "application/json");
        }
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Bridge request failed ({(int)response.StatusCode}): {(body.Length > 300 ? body[..300] : body)}");
        }

        return JsonSerializer.Deserialize<T>(body, Json) ?? throw new InvalidOperationException("Empty bridge response.");
    }

    private void AddLog(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return;
        }

        line = LogRedactor.Redact(line, Plugin.Instance?.Configuration.RedactLogs ?? true);
        lock (_log)
        {
            _log.Enqueue(line);
            while (_log.Count > 100)
            {
                _log.Dequeue();
            }
        }
    }

    private void Kill()
    {
        var process = _process;
        _process = null;
        if (process is null)
        {
            return;
        }

        try
        {
            if (!process.HasExited)
            {
                process.StandardInput.Close();
                if (!process.WaitForExit(5000))
                {
                    process.Kill(true);
                    process.WaitForExit(5000);
                }
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException || ex is Win32Exception || ex is IOException)
        {
        }

        process.Dispose();
    }
}
