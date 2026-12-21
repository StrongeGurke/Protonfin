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
    private readonly MountManager _mount;

    public ProtonfinController(SyncCoordinator coordinator, LoginSession login, MountManager mount)
    {
        _coordinator = coordinator;
        _login = login;
        _mount = mount;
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
        var mount = _mount.Snapshot();
        return Ok(new
        {
            version = typeof(Plugin).Assembly.GetName().Version?.ToString(),
            defaultMirrorRoot = plugin.DefaultMirrorRoot,
            mirrorRoot = plugin.GetMirrorRoot(),
            defaultMountPoint = plugin.DefaultMountPoint,
            defaultCacheDirectory = plugin.DefaultCacheDirectory,
            mount = new
            {
                state = mount.State,
                message = mount.Message,
                mountPoint = mount.MountPoint ?? plugin.GetMountPoint(),
                log = mount.Log,
            },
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
            var text = authenticated ? "Connected to Proton Drive." : "The CLI is installed but not signed in.";
            if (Settings.IsOlderThan(version, "0.9.0"))
            {
                text += " This CLI is older than 0.9.0. Update it from Proton's download page for the best results.";
            }

            return Ok(new
            {
                cliFound = true,
                cliVersion = version,
                authenticated,
                message = text,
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

    [HttpPost("Rclone/Check")]
    public async Task<ActionResult<object>> CheckRclone(CancellationToken cancellationToken)
    {
        var plugin = Plugin.Instance;
        if (plugin is null)
        {
            return StatusCode(503, new { message = "Protonfin is not initialised." });
        }

        var client = new RcloneClient(plugin.Configuration);
        var fuse = MountProbe.FuseAvailable();
        try
        {
            var version = await client.GetVersionAsync(cancellationToken).ConfigureAwait(false);
            if (version is null)
            {
                return Ok(new { found = true, version = (string?)null, fuse, remotes = Array.Empty<string>(), message = "rclone started but did not report a version." });
            }

            var remotes = await client.ListRemotesAsync(cancellationToken).ConfigureAwait(false);
            var message = fuse
                ? "rclone is available."
                : "rclone is available, but FUSE was not found. Mounting needs /dev/fuse and fusermount3 (see the README for Docker).";
            var warning = ConfigPermissionWarning(plugin.Configuration.RcloneConfigPath);
            if (warning is not null)
            {
                message += " " + warning;
            }

            return Ok(new { found = true, version, fuse, remotes, message });
        }
        catch (CliNotFoundException ex)
        {
            return Ok(new { found = false, version = (string?)null, fuse, remotes = Array.Empty<string>(), message = ex.Message });
        }
        catch (TimeoutException ex)
        {
            return Ok(new { found = true, version = (string?)null, fuse, remotes = Array.Empty<string>(), message = ex.Message });
        }
    }

    [HttpPost("Rclone/Test")]
    public async Task<ActionResult<object>> TestRemote(CancellationToken cancellationToken)
    {
        var plugin = Plugin.Instance;
        if (plugin is null)
        {
            return StatusCode(503, new { message = "Protonfin is not initialised." });
        }

        var remote = plugin.Configuration.RcloneRemote;
        if (!MountArguments.IsValidRemote(remote))
        {
            return Ok(new { ok = false, entries = Array.Empty<object>(), message = "Save a valid rclone remote first, for example proton:Media." });
        }

        try
        {
            var items = await new RcloneClient(plugin.Configuration).ListAsync(remote, cancellationToken).ConfigureAwait(false);
            var entries = items
                .OrderByDescending(i => i.IsDirectory)
                .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
                .Take(100)
                .Select(i => new { name = i.Name, isFolder = i.IsDirectory })
                .ToList();
            return Ok(new { ok = true, entries, total = items.Count, message = $"Connected. {items.Count} entries at the top level." });
        }
        catch (CliNotFoundException ex)
        {
            return Ok(new { ok = false, entries = Array.Empty<object>(), message = ex.Message });
        }
        catch (Exception ex) when (ex is InvalidOperationException || ex is TimeoutException)
        {
            return Ok(new { ok = false, entries = Array.Empty<object>(), message = ex.Message });
        }
    }

    [HttpPost("Mount/Start")]
    public async Task<ActionResult<object>> StartMount(CancellationToken cancellationToken)
    {
        var plugin = Plugin.Instance;
        if (plugin is null)
        {
            return StatusCode(503, new { message = "Protonfin is not initialised." });
        }

        var result = await _mount
            .StartAsync(plugin.Configuration, plugin.GetMountPoint(), plugin.GetCacheDirectory(), true, cancellationToken)
            .ConfigureAwait(false);
        return Ok(new { state = result.State, message = result.Message });
    }

    [HttpPost("Mount/Stop")]
    public async Task<ActionResult<object>> StopMount(CancellationToken cancellationToken)
    {
        var result = await _mount.StopAsync(true, cancellationToken).ConfigureAwait(false);
        return Ok(new { state = result.State, message = result.Message });
    }

    [HttpGet("History")]
    public ActionResult<object> GetHistory()
    {
        var items = _coordinator.History.Select(r => new
        {
            startedAt = r.StartedAt,
            finishedAt = r.FinishedAt,
            dryRun = r.DryRun,
            cancelled = r.Cancelled,
            downloaded = r.Downloaded,
            skipped = r.Skipped,
            failed = r.Failed,
            deleted = r.Deleted,
            bytesDownloaded = r.BytesDownloaded,
            errors = r.Errors,
            warnings = r.Warnings,
        }).ToList();
        return Ok(new { items });
    }

    [HttpPost("History/Clear")]
    public ActionResult<object> ClearHistory()
    {
        _coordinator.ClearHistory();
        return Ok(new { message = "History cleared." });
    }

    [HttpPost("Diagnostics")]
    public async Task<ActionResult<object>> Diagnostics(CancellationToken cancellationToken)
    {
        var plugin = Plugin.Instance;
        if (plugin is null)
        {
            return StatusCode(503, new { message = "Protonfin is not initialised." });
        }

        string? cliVersion = null;
        string? rcloneVersion = null;
        try
        {
            cliVersion = await new ProtonDriveClient(plugin.Configuration).GetVersionAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is CliNotFoundException || ex is TimeoutException)
        {
        }

        try
        {
            rcloneVersion = await new RcloneClient(plugin.Configuration).GetVersionAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is CliNotFoundException || ex is TimeoutException)
        {
        }

        var text = DiagnosticsBuilder.Build(plugin.Configuration, cliVersion, rcloneVersion, _mount.Snapshot(), _coordinator.LastReport);
        return Ok(new { text });
    }

    [HttpPost("Mount/ClearCache")]
    public ActionResult<object> ClearCache()
    {
        var plugin = Plugin.Instance;
        if (plugin is null)
        {
            return StatusCode(503, new { message = "Protonfin is not initialised." });
        }

        if (_mount.IsActive)
        {
            return Ok(new { ok = false, message = "Unmount first, then clear the cache." });
        }

        var result = CacheCleaner.Clear(plugin.GetCacheDirectory());
        return Ok(new { ok = result.Ok, message = result.Message });
    }

    private static string? ConfigPermissionWarning(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
        {
            return null;
        }

        try
        {
            if (!System.IO.File.Exists(path))
            {
                return "The rclone config file was not found.";
            }

            var mode = System.IO.File.GetUnixFileMode(path);
            var others = UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.OtherRead | UnixFileMode.OtherWrite;
            return (mode & others) != 0
                ? "The rclone config file can be read by other users. Restrict it, for example with chmod 600."
                : null;
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            return null;
        }
    }
}
