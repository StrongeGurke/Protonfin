using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.Protonfin.Configuration;

namespace Jellyfin.Plugin.Protonfin.Services;

public sealed class CliRunner
{
    /// <summary>Whether the program can be found, either at the given path or on PATH.</summary>
    public static bool Exists(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        if (path.Contains('/', StringComparison.Ordinal) || path.Contains('\\', StringComparison.Ordinal))
        {
            return File.Exists(path);
        }

        var names = OperatingSystem.IsWindows() ? new[] { path, path + ".exe" } : new[] { path };
        return (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Any(folder => names.Any(name => File.Exists(Path.Combine(folder, name))));
    }

    private static readonly Regex EnvName = new("^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.Compiled);

    private readonly PluginConfiguration _config;
    private readonly Func<PluginConfiguration, IEnumerable<string>, ProcessStartInfo> _factory;

    public CliRunner(PluginConfiguration config)
        : this(config, CreateStartInfo)
    {
    }

    public CliRunner(PluginConfiguration config, Func<PluginConfiguration, IEnumerable<string>, ProcessStartInfo> factory)
    {
        _config = config;
        _factory = factory;
    }

    public static void ApplyEnvironment(ProcessStartInfo info, string? text)
    {
        foreach (var line in (text ?? string.Empty).Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
            {
                continue;
            }

            var index = trimmed.IndexOf('=');
            if (index <= 0)
            {
                continue;
            }

            var key = trimmed.Substring(0, index).Trim();
            var value = trimmed.Substring(index + 1).Trim();
            if (EnvName.IsMatch(key))
            {
                info.Environment[key] = value;
            }
        }
    }

    public static ProcessStartInfo CreateStartInfo(PluginConfiguration config, IEnumerable<string> arguments)
    {
        var path = string.IsNullOrWhiteSpace(config.CliPath) ? "proton-drive" : config.CliPath.Trim();
        var info = new ProcessStartInfo
        {
            FileName = path,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        ProcessEnvironment.Filter(info, config);

        var dataDirectory = Settings.CliDataDirectory(config);
        if (dataDirectory is not null)
        {
            try
            {
                Directory.CreateDirectory(dataDirectory);
                info.Environment["PROTON_DRIVE_CACHE_DIR"] = dataDirectory;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
            }
        }

        var store = (config.CredentialStore ?? string.Empty).Trim();
        if (store == "pass" || store == "unsafe_file")
        {
            info.Environment["PROTON_DRIVE_CREDENTIALS_STORE"] = store;
        }

        ApplyEnvironment(info, config.ExtraEnvironment);

        return info;
    }

    public async Task<CliResult> RunAsync(
        IEnumerable<string> arguments,
        TimeSpan timeout,
        CancellationToken cancellationToken,
        Func<long>? activityProbe = null,
        TimeSpan? stallTimeout = null)
    {
        var info = _factory(_config, arguments);
        using var process = new Process { StartInfo = info };

        try
        {
            process.Start();
        }
        catch (Win32Exception ex)
        {
            throw new CliNotFoundException(info.FileName, ex);
        }
        catch (FileNotFoundException ex)
        {
            throw new CliNotFoundException(info.FileName, ex);
        }

        try
        {
            process.StandardInput.Close();
        }
        catch (IOException)
        {
        }

        var stdout = ReadCappedAsync(process.StandardOutput, 64 * 1024 * 1024);
        var stderr = ReadCappedAsync(process.StandardError, 1024 * 1024);

        using var timeoutSource = new CancellationTokenSource(timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutSource.Token);
        using var watchdogSource = CancellationTokenSource.CreateLinkedTokenSource(linked.Token);
        var stalled = false;
        Task? watchdog = null;

        if (activityProbe is not null && stallTimeout is not null && stallTimeout.Value > TimeSpan.Zero)
        {
            var limit = stallTimeout.Value;
            watchdog = Task.Run(async () =>
            {
                var last = activityProbe();
                var lastChange = DateTime.UtcNow;
                while (!watchdogSource.IsCancellationRequested && !process.HasExited)
                {
                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(5), watchdogSource.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }

                    var current = activityProbe();
                    if (current != last)
                    {
                        last = current;
                        lastChange = DateTime.UtcNow;
                    }
                    else if (DateTime.UtcNow - lastChange > limit)
                    {
                        stalled = true;
                        Kill(process);
                        return;
                    }
                }
            });
        }

        try
        {
            await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Kill(process);
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            throw new TimeoutException($"Proton Drive CLI did not finish within {timeout.TotalMinutes:0} minutes.");
        }

        watchdogSource.Cancel();
        var output = await stdout.ConfigureAwait(false);
        var error = await stderr.ConfigureAwait(false);

        if (watchdog is not null)
        {
            try
            {
                await watchdog.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        if (stalled)
        {
            throw new CliStalledException(stallTimeout ?? TimeSpan.Zero);
        }

        return new CliResult(process.ExitCode, output, error);
    }

    private static async Task<string> ReadCappedAsync(StreamReader reader, int maxChars)
    {
        var builder = new StringBuilder();
        var buffer = new char[8192];
        while (true)
        {
            var read = await reader.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false);
            if (read <= 0)
            {
                break;
            }

            if (builder.Length < maxChars)
            {
                builder.Append(buffer, 0, Math.Min(read, maxChars - builder.Length));
            }
        }

        return builder.ToString();
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(true);
            }
        }
        catch (InvalidOperationException)
        {
        }
        catch (Win32Exception)
        {
        }
    }
}
