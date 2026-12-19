using System.Net.Mime;
using Jellyfin.Plugin.Protonfin.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.Protonfin.Api;

[ApiController]
[Route("Protonfin")]
[Authorize(Policy = "RequiresElevation")]
[Produces(MediaTypeNames.Application.Json)]
public class ProtonfinController : ControllerBase
{
    private readonly SyncCoordinator _coordinator;
    private readonly LoginSession _login;

    public ProtonfinController(SyncCoordinator coordinator, LoginSession login)
    {
        _coordinator = coordinator;
        _login = login;
    }

    [HttpGet("Status")]
    public ActionResult<object> GetStatus()
    {
        var plugin = Plugin.Instance;
        if (plugin is null)
        {
            return StatusCode(503, new { message = "Protonfin is not initialised." });
        }

        var login = _login.Snapshot();
        var report = _coordinator.LastReport;
        return Ok(new
        {
            defaultMirrorRoot = plugin.DefaultMirrorRoot,
            mirrorRoot = plugin.GetMirrorRoot(),
            running = _coordinator.IsRunning,
            progress = _coordinator.Progress,
            login = new { state = login.State, url = login.Url, message = login.Message },
            lastReport = report is null ? null : new
            {
                startedAt = report.StartedAt,
                finishedAt = report.FinishedAt,
                dryRun = report.DryRun,
                cancelled = report.Cancelled,
                downloaded = report.Downloaded,
                skipped = report.Skipped,
                failed = report.Failed,
                deleted = report.Deleted,
                bytesDownloaded = report.BytesDownloaded,
                errors = report.Errors,
                warnings = report.Warnings,
            },
            log = _coordinator.RecentLog,
        });
    }

    [HttpPost("Check")]
    public async Task<ActionResult<object>> Check(CancellationToken cancellationToken)
    {
        var plugin = Plugin.Instance;
        if (plugin is null)
        {
            return StatusCode(503, new { message = "Protonfin is not initialised." });
        }

        var client = new ProtonDriveClient(plugin.Configuration);
        try
        {
            var version = await client.GetVersionAsync(cancellationToken).ConfigureAwait(false);
            if (version is null)
            {
                return Ok(new { cliFound = true, cliVersion = (string?)null, authenticated = false, message = "The CLI started but did not report a version." });
            }

            var authenticated = await client.IsAuthenticatedAsync(cancellationToken).ConfigureAwait(false);
            return Ok(new
            {
                cliFound = true,
                cliVersion = version,
                authenticated,
                message = authenticated ? "Connected to Proton Drive." : "The CLI is installed but not signed in.",
            });
        }
        catch (CliNotFoundException ex)
        {
            return Ok(new { cliFound = false, cliVersion = (string?)null, authenticated = false, message = ex.Message });
        }
        catch (TimeoutException ex)
        {
            return Ok(new { cliFound = true, cliVersion = (string?)null, authenticated = false, message = ex.Message });
        }
    }

    [HttpPost("Login/Start")]
    public ActionResult<object> StartLogin()
    {
        var plugin = Plugin.Instance;
        if (plugin is null)
        {
            return StatusCode(503, new { message = "Protonfin is not initialised." });
        }

        var result = _login.Start(plugin.Configuration);
        return Ok(new { state = result.State, url = result.Url, message = result.Message });
    }

    [HttpPost("Login/Cancel")]
    public ActionResult<object> CancelLogin()
    {
        var result = _login.Cancel();
        return Ok(new { state = result.State, url = result.Url, message = result.Message });
    }

    [HttpPost("Logout")]
    public async Task<ActionResult<object>> Logout(CancellationToken cancellationToken)
    {
        var plugin = Plugin.Instance;
        if (plugin is null)
        {
            return StatusCode(503, new { message = "Protonfin is not initialised." });
        }

        try
        {
            var message = await new ProtonDriveClient(plugin.Configuration).LogoutAsync(cancellationToken).ConfigureAwait(false);
            return Ok(new { message });
        }
        catch (CliNotFoundException ex)
        {
            return Ok(new { message = ex.Message });
        }
        catch (TimeoutException ex)
        {
            return Ok(new { message = ex.Message });
        }
    }

    [HttpGet("Browse")]
    public async Task<ActionResult<object>> Browse([FromQuery] string? path, CancellationToken cancellationToken)
    {
        var plugin = Plugin.Instance;
        if (plugin is null)
        {
            return StatusCode(503, new { message = "Protonfin is not initialised." });
        }

        var target = string.IsNullOrWhiteSpace(path) ? "/" : PathSafety.NormalizeRemotePath(path);
        if (!PathSafety.IsValidRemotePath(target))
        {
            return BadRequest(new { message = "Invalid Proton Drive path." });
        }

        try
        {
            var nodes = await new ProtonDriveClient(plugin.Configuration).ListAsync(target, cancellationToken).ConfigureAwait(false);
            var entries = nodes
                .OrderByDescending(n => n.IsFolder)
                .ThenBy(n => n.Name, StringComparer.OrdinalIgnoreCase)
                .Select(n => new { name = n.Name, isFolder = n.IsFolder, size = n.Size })
                .ToList();
            return Ok(new { path = target, entries });
        }
        catch (CliNotFoundException ex)
        {
            return Ok(new { path = target, entries = Array.Empty<object>(), message = ex.Message });
        }
        catch (Exception ex) when (ex is InvalidOperationException || ex is FormatException || ex is TimeoutException)
        {
            return Ok(new { path = target, entries = Array.Empty<object>(), message = ex.Message });
        }
    }

    [HttpPost("Sync")]
    public ActionResult<object> StartSync([FromQuery] bool dryRun = false)
    {
        if (!_coordinator.TryStartBackground(dryRun))
        {
            return Conflict(new { message = "A sync is already running." });
        }

        return Accepted(new { message = dryRun ? "Dry run started." : "Sync started." });
    }

    [HttpPost("Sync/Cancel")]
    public ActionResult<object> CancelSync()
    {
        _coordinator.Cancel();
        return Ok(new { message = "Cancellation requested." });
    }
}
