using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using Jellyfin.Plugin.Protonfin.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Protonfin.Services;

public sealed record MountStatus(string State, string? Message, string? MountPoint, DateTimeOffset? Since, IReadOnlyList<string> Log);

public sealed class MountManager : IDisposable
{
    private const int MaxLogLines = 200;

    private readonly ILogger<MountManager> _logger;
    private readonly Func<string, bool?> _isMounted;
    private readonly Func<string, CancellationToken, Task> _unmount;
    private readonly SemaphoreSlim _operation = new(1, 1);
    private readonly ConcurrentQueue<string> _lines = new();
    private readonly object _lock = new();
    private Process? _process;
    private string _state = "stopped";
    private string? _message;
    private string? _mountPoint;
    private DateTimeOffset? _since;
    private bool _stopping;

    public MountManager(ILogger<MountManager> logger)
        : this(logger, MountProbe.IsMounted, MountProbe.UnmountAsync)
    {
    }

    internal MountManager(ILogger<MountManager> logger, Func<string, bool?> isMounted, Func<string, CancellationToken, Task> unmount)
    {
        _logger = logger;
        _isMounted = isMounted;
        _unmount = unmount;
    }

    public bool UserStopped { get; private set; }

    public bool IsActive
    {
        get
        {
            lock (_lock)
            {
                return _state == "mounted" || _state == "starting";
            }
        }
    }

    public string State
    {
        get
        {
            lock (_lock)
            {
                return _state;
            }
        }
    }

    public MountStatus Snapshot()
    {
        lock (_lock)
        {
            return new MountStatus(_state, _message, _mountPoint, _since, _lines.ToArray());
        }
    }

    public async Task<MountStatus> StartAsync(PluginConfiguration config, string mountPoint, string cacheDirectory, bool manual, CancellationToken cancellationToken)
    {
        await _operation.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (manual)
            {
                UserStopped = false;
            }

            if (IsActive)
            {
                return Snapshot();
            }

            var problem = Validate(config, mountPoint);
            if (problem is not null)
            {
                SetState("failed", problem, mountPoint);
                return Snapshot();
            }

            while (_lines.TryDequeue(out _))
            {
            }

            SetState("starting", "Starting rclone mount.", mountPoint);
            _stopping = false;

            if (_isMounted(mountPoint) == true)
            {
                AddLine("Found a leftover mount and removing it.");
                await _unmount(mountPoint, cancellationToken).ConfigureAwait(false);
                if (_isMounted(mountPoint) == true)
                {
                    SetState("failed", "A previous mount at this location could not be removed.", mountPoint);
                    return Snapshot();
                }
            }

            try
            {
                Directory.CreateDirectory(mountPoint);
                if (Directory.EnumerateFileSystemEntries(mountPoint).Any())
                {
                    SetState("failed", "The mount folder is not empty. Choose an empty folder.", mountPoint);
                    return Snapshot();
                }

                if (MountArguments.NormalizeCacheMode(config.CacheMode) != "off")
                {
                    Directory.CreateDirectory(cacheDirectory);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                SetState("failed", "The mount or cache folder is not usable: " + ex.Message, mountPoint);
                return Snapshot();
            }

            foreach (var ignored in MountArguments.IgnoredExtraArguments(config))
            {
                AddLine("Ignored unsafe extra argument: " + ignored);
            }

            var info = MountArguments.CreateStartInfo(config, MountArguments.Build(config, mountPoint, cacheDirectory));
            var process = new Process { StartInfo = info, EnableRaisingEvents = true };
            process.OutputDataReceived += (_, e) => AddLine(e.Data);
            process.ErrorDataReceived += (_, e) => AddLine(e.Data);
            process.Exited += (_, _) => OnExited(process);

            try
            {
                process.Start();
                process.StandardInput.Close();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
            }
            catch (Win32Exception ex)
            {
                process.Dispose();
                SetState("failed", "rclone could not be started: " + ex.Message, mountPoint);
                return Snapshot();
            }
            catch (InvalidOperationException ex)
            {
                process.Dispose();
                SetState("failed", "rclone could not be started: " + ex.Message, mountPoint);
                return Snapshot();
            }

            lock (_lock)
            {
                _process = process;
            }

            var deadline = DateTime.UtcNow.AddSeconds(45);
            var started = DateTime.UtcNow;
            while (DateTime.UtcNow < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (HasExited(process))
                {
                    var tail = LastLines(4);
                    SetState("failed", tail.Length > 0 ? "rclone stopped: " + tail : "rclone stopped right after starting.", mountPoint);
                    return Snapshot();
                }

                var mounted = _isMounted(mountPoint);
                if (mounted == true || (mounted is null && DateTime.UtcNow - started > TimeSpan.FromSeconds(6)))
                {
                    SetState("mounted", "Mounted.", mountPoint);
                    return Snapshot();
                }

                await Task.Delay(300, cancellationToken).ConfigureAwait(false);
            }

            await KillAsync(process, mountPoint).ConfigureAwait(false);
            SetState("failed", "rclone did not finish mounting in time. " + LastLines(3), mountPoint);
            return Snapshot();
        }
        finally
        {
            _operation.Release();
        }
    }

    public async Task<MountStatus> StopAsync(bool manual, CancellationToken cancellationToken)
    {
        await _operation.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (manual)
            {
                UserStopped = true;
            }

            Process? process;
            string? mountPoint;
            lock (_lock)
            {
                process = _process;
                mountPoint = _mountPoint;
                _stopping = true;
            }

            if (process is not null)
            {
                await KillAsync(process, mountPoint).ConfigureAwait(false);
            }
            else if (mountPoint is not null && _isMounted(mountPoint) == true)
            {
                await _unmount(mountPoint, cancellationToken).ConfigureAwait(false);
            }

            lock (_lock)
            {
                _process = null;
            }

            SetState("stopped", "Unmounted.", mountPoint);
            return Snapshot();
        }
        finally
        {
            _operation.Release();
        }
    }

    public void Dispose()
    {
        _operation.Dispose();
    }

    private static string? Validate(PluginConfiguration config, string mountPoint)
    {
        if (!MountArguments.IsValidRemote(config.RcloneRemote))
        {
            return "Enter the rclone remote to stream from, for example proton:Media.";
        }

        if (!MountArguments.IsValidMountPoint(mountPoint))
        {
            return "The mount folder must be an absolute path to a dedicated folder.";
        }

        return null;
    }

    private async Task KillAsync(Process process, string? mountPoint)
    {
        if (mountPoint is not null && _isMounted(mountPoint) == true)
        {
            await _unmount(mountPoint, CancellationToken.None).ConfigureAwait(false);
        }

        try
        {
            if (!HasExited(process))
            {
                using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                try
                {
                    await process.WaitForExitAsync(wait.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    process.Kill(true);
                    await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
                }
            }
        }
        catch (InvalidOperationException)
        {
        }
        catch (Win32Exception)
        {
        }

        if (mountPoint is not null && _isMounted(mountPoint) == true)
        {
            await _unmount(mountPoint, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static bool HasExited(Process process)
    {
        try
        {
            return process.HasExited;
        }
        catch (InvalidOperationException)
        {
            return true;
        }
    }

    private void OnExited(Process process)
    {
        lock (_lock)
        {
            if (!ReferenceEquals(_process, process) || _stopping)
            {
                return;
            }

            if (_state == "mounted")
            {
                var tail = LastLinesUnlocked(4);
                _state = "failed";
                _message = tail.Length > 0 ? "rclone stopped unexpectedly: " + tail : "rclone stopped unexpectedly.";
                _since = DateTimeOffset.UtcNow;
                _logger.LogWarning("Protonfin: rclone mount stopped unexpectedly");
            }
        }
    }

    private void SetState(string state, string? message, string? mountPoint)
    {
        lock (_lock)
        {
            _state = state;
            _message = message;
            _mountPoint = mountPoint;
            _since = DateTimeOffset.UtcNow;
        }

        if (message is not null)
        {
            _logger.LogInformation("Protonfin mount {State}: {Message}", state, message);
        }
    }

    private void AddLine(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return;
        }

        var text = LogRedactor.Redact(line.Trim(), Plugin.Instance?.Configuration.RedactLogs ?? true);
        if (text.Length > 500)
        {
            text = text.Substring(0, 500);
        }

        _lines.Enqueue($"{DateTime.UtcNow:HH:mm:ss} {text}");
        while (_lines.Count > MaxLogLines && _lines.TryDequeue(out _))
        {
        }
    }

    private string LastLines(int count)
    {
        lock (_lock)
        {
            return LastLinesUnlocked(count);
        }
    }

    private string LastLinesUnlocked(int count)
    {
        var lines = _lines.ToArray();
        return string.Join(" ", lines.Skip(Math.Max(0, lines.Length - count)).Select(l => l.Length > 9 ? l.Substring(9) : l));
    }
}
