using System.ComponentModel;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.Protonfin.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Protonfin.Services;

public sealed class LoginSession
{
    private static readonly Regex UrlPattern = new(@"https?://[^\s""'<>]+", RegexOptions.Compiled);

    private readonly ILogger<LoginSession> _logger;
    private readonly object _lock = new();
    private readonly List<string> _output = new();
    private Process? _process;
    private string _state = "idle";
    private string? _url;
    private string? _message;

    public LoginSession(ILogger<LoginSession> logger)
    {
        _logger = logger;
    }

    public (string State, string? Url, string? Message) Snapshot()
    {
        lock (_lock)
        {
            return (_state, _url, _message);
        }
    }

    public (string State, string? Url, string? Message) Start(PluginConfiguration config)
    {
        lock (_lock)
        {
            if (_state == "waiting")
            {
                return (_state, _url, _message);
            }

            _state = "waiting";
            _url = null;
            _message = "Waiting for the Proton Drive CLI to provide a sign-in link.";
            _output.Clear();
        }

        Process process;
        try
        {
            process = new Process { StartInfo = CliRunner.CreateStartInfo(config, new[] { "auth", "login" }), EnableRaisingEvents = true };
            process.OutputDataReceived += (_, e) => OnLine(e.Data);
            process.ErrorDataReceived += (_, e) => OnLine(e.Data);
            process.Exited += (_, _) => OnExited(process);
            process.Start();
            process.StandardInput.Close();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
        }
        catch (Win32Exception ex)
        {
            return Fail("Proton Drive CLI could not be started: " + ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return Fail("Proton Drive CLI could not be started: " + ex.Message);
        }

        lock (_lock)
        {
            _process = process;
        }

        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromMinutes(10)).ConfigureAwait(false);
            lock (_lock)
            {
                if (!ReferenceEquals(_process, process))
                {
                    return;
                }
            }

            Cancel("Sign-in timed out.");
        });

        return Snapshot();
    }

    public (string State, string? Url, string? Message) Cancel(string message = "Sign-in cancelled.")
    {
        Process? process;
        lock (_lock)
        {
            process = _process;
            if (_state == "waiting")
            {
                _state = "failed";
                _message = message;
            }
        }

        try
        {
            if (process is not null && !process.HasExited)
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

        return Snapshot();
    }

    private (string State, string? Url, string? Message) Fail(string message)
    {
        lock (_lock)
        {
            _state = "failed";
            _message = message;
            return (_state, _url, _message);
        }
    }

    private void OnLine(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return;
        }

        lock (_lock)
        {
            _output.Add(line.Trim());
            if (_output.Count > 20)
            {
                _output.RemoveAt(0);
            }

            if (_url is null)
            {
                var match = UrlPattern.Match(line);
                if (match.Success)
                {
                    _url = match.Value.TrimEnd('.', ',', ')');
                    _message = "Open the link, sign in to Proton, and approve the request. This page updates automatically.";
                }
            }
        }
    }

    private void OnExited(Process process)
    {
        int code;
        try
        {
            code = process.ExitCode;
        }
        catch (InvalidOperationException)
        {
            code = -1;
        }

        lock (_lock)
        {
            if (_state != "waiting")
            {
                return;
            }

            if (code == 0)
            {
                _state = "succeeded";
                _message = "Signed in.";
            }
            else
            {
                _state = "failed";
                var tail = string.Join(" ", _output.TakeLast(3));
                _message = tail.Length > 0 ? "Sign-in failed: " + tail : $"Sign-in failed (exit code {code}).";
                _logger.LogWarning("Protonfin sign-in failed with exit code {Code}", code);
            }
        }
    }
}
