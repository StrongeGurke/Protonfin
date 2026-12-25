using System.Net.Mime;
using System.Diagnostics;
using System.Net.Http.Headers;
using Jellyfin.Plugin.Protonfin.Services;
using MediaBrowser.Controller.Library;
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
    private readonly BridgeInstaller _installer;
    private readonly NativeLibrary _library;
    private readonly LibrarySetup _setup;
    private readonly LibraryMigration _migration;
    private readonly ILibraryManager _libraryManager;

    public NativeController(BridgeManager bridge, NativeSyncCoordinator coordinator, BridgeInstaller installer, NativeLibrary library, LibrarySetup setup, LibraryMigration migration, ILibraryManager libraryManager)
    {
        _installer = installer;
        _library = library;
        _setup = setup;
        _migration = migration;
        _libraryManager = libraryManager;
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
            watching = status?.Changes?.Watching ?? false,
            autoUpdate = plugin.Configuration.AutoUpdate,
            loginState = status?.Login.State,
            loginUrl = status?.Login.Url,
            message = _bridge.LastError ?? status?.Login.Message,
            libraryRoot = plugin.GetNativeRoot(),
            bridgeFound = System.IO.File.Exists(BridgeManager.ResolvePath(plugin.Configuration, plugin.DataFolderPath)),
            canInstall = BridgeInstaller.CanInstall,
            installing = _installer.IsRunning,
            mediaInfo = _library.MediaInfo,
            items = _library.Count(plugin.GetNativeRoot()),
            updating = _coordinator.IsRunning,
            lastUpdate = report is null ? null : new
            {
                finishedAt = report.FinishedAt,
                added = report.Downloaded,
                unchanged = report.Skipped,
                replaced = report.Replaced,
                removed = report.Deleted,
                heldBack = report.HeldBack,
                failed = report.Failed,
                errors = report.Errors,
                warnings = report.Warnings,
            },
            log = _bridge.RecentLog,
        });
    }

    /// <summary>What is being streamed right now, and how much the cache saved.</summary>
    [HttpGet("Stats")]
    public async Task<ActionResult<object>> GetStats(CancellationToken cancellationToken)
    {
        var plugin = Plugin.Instance;
        if (plugin is null || !_bridge.IsRunning)
        {
            return Ok(new { });
        }

        try
        {
            return Ok(await _bridge.StatsAsync(plugin.Configuration, cancellationToken).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is InvalidOperationException || ex is HttpRequestException)
        {
            return StatusCode(502, new { message = ex.Message });
        }
    }

    [HttpPost("ClearCache")]
    public Task<ActionResult<object>> ClearCache(CancellationToken cancellationToken)
        => WithBridge(async config => await _bridge.ClearCacheAsync(config, cancellationToken).ConfigureAwait(false), cancellationToken);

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
                var entries = await _bridge.ListPathAsync(config, target, false, cancellationToken).ConfigureAwait(false);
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

    /// <summary>Removes entries that were kept because unusually many went missing at once.</summary>
    [HttpPost("RemoveHeld")]
    public ActionResult<object> RemoveHeld()
    {
        if (_coordinator.IsRunning)
        {
            return Conflict(new { message = "An update is already running." });
        }

        _coordinator.ConfirmRemovals();
        return Update();
    }

    [HttpPost("InstallBridge")]
    public async Task<ActionResult<object>> InstallBridge(CancellationToken cancellationToken)
    {
        var plugin = Plugin.Instance;
        if (plugin is null)
        {
            return StatusCode(503, new { message = "Protonfin is not initialised." });
        }

        try
        {
            await _installer.InstallAsync(plugin.Configuration, plugin.DataFolderPath, cancellationToken).ConfigureAwait(false);
            return Ok(new { message = "The bridge was installed." });
        }
        catch (Exception ex) when (ex is InvalidOperationException || ex is HttpRequestException || ex is IOException || ex is UnauthorizedAccessException)
        {
            return StatusCode(502, new { message = ex.Message });
        }
    }

    [HttpGet("Libraries")]
    public ActionResult<object> Libraries()
    {
        var plugin = Plugin.Instance;
        if (plugin is null)
        {
            return StatusCode(503, new { message = "Protonfin is not initialised." });
        }

        var libraries = _setup.Libraries();
        var folders = plugin.Configuration.Mappings
            .Where(m => m.Enabled && PathSafety.SanitizeName(m.Name) is not null)
            .Select(m =>
            {
                var folder = Path.Combine(plugin.GetNativeRoot(), PathSafety.SanitizeName(m.Name)!);
                return new
                {
                    name = m.Name,
                    folder,
                    library = libraries.FirstOrDefault(l => l.Folders.Contains(folder, StringComparer.Ordinal))?.Name,
                };
            });
        return Ok(new { folders, libraries });
    }

    [HttpPost("Libraries")]
    public async Task<ActionResult<object>> AddLibrary([FromQuery] string folder, [FromQuery] string library, [FromQuery] string type)
    {
        var target = FolderOf(folder);
        if (target is null || string.IsNullOrWhiteSpace(library) || PathSafety.SanitizeName(library) is null)
        {
            return BadRequest(new { message = "Choose a folder and a valid library name." });
        }

        await _setup.AddAsync(library.Trim(), type, target).ConfigureAwait(false);
        await _libraryManager.ValidateMediaLibrary(new Progress<double>(), CancellationToken.None).ConfigureAwait(false);
        return Ok(new { message = "Added. Jellyfin is scanning now." });
    }

    /// <summary>Carries watch history from an old media folder over to a streaming folder.</summary>
    [HttpPost("Migrate")]
    public async Task<ActionResult<object>> Migrate([FromQuery] string oldFolder, [FromQuery] string folder, [FromQuery] bool apply, CancellationToken cancellationToken)
    {
        var target = FolderOf(folder);
        if (target is null || string.IsNullOrWhiteSpace(oldFolder) || !Path.IsPathRooted(oldFolder) || PathSafety.IsUnder(Plugin.Instance!.GetNativeRoot(), oldFolder))
        {
            return BadRequest(new { message = "Choose the old media folder and one of the streaming folders." });
        }

        return Ok(await _migration.RunAsync(oldFolder, target, apply, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Reads a piece from the middle of one film, the way a player seeks.</summary>
    [HttpPost("SpeedTest")]
    public async Task<ActionResult<object>> SpeedTest(CancellationToken cancellationToken)
    {
        const int Length = 32 * 1024 * 1024;
        var plugin = Plugin.Instance;
        if (plugin is null || !await _bridge.EnsureRunningAsync(cancellationToken).ConfigureAwait(false))
        {
            return StatusCode(503, new { message = _bridge.LastError ?? "The bridge is not running." });
        }

        var candidates = Directory.Exists(plugin.GetNativeRoot())
            ? Directory.EnumerateFiles(plugin.GetNativeRoot(), "*.strm", SearchOption.AllDirectories).Take(500).ToList()
            : new List<string>();
        if (candidates.Count == 0)
        {
            return StatusCode(409, new { message = "Update the library first." });
        }

        var url = (await System.IO.File.ReadAllTextAsync(candidates[Random.Shared.Next(candidates.Count)], cancellationToken).ConfigureAwait(false)).Trim();
        if (!url.StartsWith(BridgeManager.BaseUrl(plugin.Configuration) + "/s/", StringComparison.Ordinal))
        {
            return StatusCode(409, new { message = "Update the library first." });
        }

        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
            using var probe = new HttpRequestMessage(HttpMethod.Head, url);
            using var head = await http.SendAsync(probe, cancellationToken).ConfigureAwait(false);
            head.EnsureSuccessStatusCode();
            var size = head.Content.Headers.ContentLength ?? 0;
            var start = size > Length ? Random.Shared.NextInt64(0, size - Length) : 0;

            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Range = new RangeHeaderValue(start, start + Length - 1);
            var clock = Stopwatch.StartNew();
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var buffer = new byte[1 << 16];
            long total = 0;
            double? first = null;
            int read;
            while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                first ??= clock.Elapsed.TotalSeconds;
                total += read;
            }

            var seconds = clock.Elapsed.TotalSeconds;
            return Ok(new { seekSeconds = Math.Round(first ?? seconds, 2), megabitPerSecond = Math.Round(total * 8 / seconds / 1e6), bytes = total });
        }
        catch (Exception ex) when (ex is HttpRequestException || ex is IOException)
        {
            return StatusCode(502, new { message = ex.Message });
        }
    }

    private static string? FolderOf(string? mapping)
    {
        var plugin = Plugin.Instance;
        var known = plugin?.Configuration.Mappings.FirstOrDefault(m => m.Enabled && string.Equals(m.Name, mapping, StringComparison.Ordinal));
        var name = known is null ? null : PathSafety.SanitizeName(known.Name);
        return name is null ? null : Path.Combine(plugin!.GetNativeRoot(), name);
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
