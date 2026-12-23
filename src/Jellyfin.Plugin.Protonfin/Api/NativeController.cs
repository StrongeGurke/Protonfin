using System.Net.Mime;
using Jellyfin.Plugin.Protonfin.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.Protonfin.Api;

[ApiController]
[Route("Protonfin/Native")]
[Authorize(Policy = "RequiresElevation")]
[Produces(MediaTypeNames.Application.Json)]
public class NativeController : ControllerBase
{
    private readonly BridgeManager _bridge;
    private readonly NativeSyncCoordinator _coordinator;

    public NativeController(BridgeManager bridge, NativeSyncCoordinator coordinator)
    {
        _bridge = bridge;
        _coordinator = coordinator;
    }

    [HttpGet("Status")]
    public async Task<ActionResult<object>> GetStatus(CancellationToken cancellationToken)
    {
        var plugin = Plugin.Instance;
        if (plugin is null)
        {
            return StatusCode(503, new { message = "Protonfin is not initialised." });
        }

        BridgeStatus? status = null;
        if (_bridge.IsRunning)
        {
            try
            {
                status = await _bridge.StatusAsync(plugin.Configuration, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is HttpRequestException)
            {
            }
        }

        var report = _coordinator.LastReport;
        return Ok(new
        {
            enabled = plugin.Configuration.NativeEnabled,
            running = _bridge.IsRunning,
            version = status?.Version,
            signedIn = status?.SignedIn ?? false,
            loginState = status?.Login.State,
            loginUrl = status?.Login.Url,
            message = _bridge.LastError ?? status?.Login.Message,
            libraryRoot = plugin.GetNativeRoot(),
            updating = _coordinator.IsRunning,
            lastUpdate = report is null ? null : new
            {
                finishedAt = report.FinishedAt,
                added = report.Downloaded,
                unchanged = report.Skipped,
                removed = report.Deleted,
                failed = report.Failed,
                errors = report.Errors,
                warnings = report.Warnings,
            },
            log = _bridge.RecentLog,
        });
    }

    [HttpPost("Login")]
    public Task<ActionResult<object>> Login(CancellationToken cancellationToken)
        => WithBridge(async config => await _bridge.LoginAsync(config, cancellationToken).ConfigureAwait(false), cancellationToken);

    [HttpPost("Logout")]
    public Task<ActionResult<object>> Logout(CancellationToken cancellationToken)
        => WithBridge(async config => await _bridge.LogoutAsync(config, cancellationToken).ConfigureAwait(false), cancellationToken);

    [HttpGet("Browse")]
    public Task<ActionResult<object>> Browse([FromQuery] string? path, CancellationToken cancellationToken)
    {
        var target = string.IsNullOrWhiteSpace(path) ? "/my-files" : PathSafety.NormalizeRemotePath(path);
        if (!PathSafety.IsValidRemotePath(target))
        {
            return Task.FromResult<ActionResult<object>>(BadRequest(new { message = "Invalid Proton Drive path." }));
        }

        return WithBridge(
            async config =>
            {
                var entries = await _bridge.ListPathAsync(config, target, cancellationToken).ConfigureAwait(false);
                return new
                {
                    path = target,
                    entries = entries
                        .OrderByDescending(e => e.Type == "folder")
                        .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                        .Select(e => new { name = e.Name, isFolder = e.Type == "folder", size = e.Size }),
                };
            },
            cancellationToken);
    }

    [HttpPost("Update")]
    public ActionResult<object> Update()
    {
        if (_coordinator.IsRunning)
        {
            return Conflict(new { message = "An update is already running." });
        }

        _ = Task.Run(() => _coordinator.RunAsync(null, CancellationToken.None));
        return Accepted(new { message = "Library update started." });
    }

    private async Task<ActionResult<object>> WithBridge(Func<Configuration.PluginConfiguration, Task<object>> action, CancellationToken cancellationToken)
    {
        var plugin = Plugin.Instance;
        if (plugin is null || !plugin.Configuration.NativeEnabled)
        {
            return StatusCode(409, new { message = "Enable Native mode and save first." });
        }

        if (!await _bridge.EnsureRunningAsync(cancellationToken).ConfigureAwait(false))
        {
            return StatusCode(503, new { message = _bridge.LastError });
        }

        try
        {
            return Ok(await action(plugin.Configuration).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is InvalidOperationException || ex is HttpRequestException)
        {
            return StatusCode(502, new { message = ex.Message });
        }
    }
}
