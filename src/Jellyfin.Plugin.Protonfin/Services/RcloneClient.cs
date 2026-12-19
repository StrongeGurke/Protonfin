using System.Text.Json;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.Protonfin.Configuration;

namespace Jellyfin.Plugin.Protonfin.Services;

public sealed class RcloneClient
{
    private static readonly Regex VersionPattern = new(@"rclone\s+v?(\d+\.\d+(?:\.\d+)?(?:[-+][0-9A-Za-z.\-]+)?)", RegexOptions.Compiled);

    private readonly PluginConfiguration _config;
    private readonly CliRunner _runner;

    public RcloneClient(PluginConfiguration config)
    {
        _config = config;
        _runner = new CliRunner(config, MountArguments.CreateStartInfo);
    }

    public async Task<string?> GetVersionAsync(CancellationToken cancellationToken)
    {
        var result = await _runner.RunAsync(new[] { "version" }, TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            return null;
        }

        var match = VersionPattern.Match(result.StdOut);
        return match.Success ? match.Groups[1].Value : result.StdOut.Split('\n').FirstOrDefault()?.Trim();
    }

    public async Task<IReadOnlyList<string>> ListRemotesAsync(CancellationToken cancellationToken)
    {
        var args = new List<string> { "listremotes" };
        AddConfig(args);
        var result = await _runner.RunAsync(args, TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            return Array.Empty<string>();
        }

        return result.StdOut
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => line.EndsWith(':'))
            .ToList();
    }

    public async Task<IReadOnlyList<(string Name, bool IsDirectory)>> ListAsync(string remote, CancellationToken cancellationToken)
    {
        if (!MountArguments.IsValidRemote(remote))
        {
            throw new InvalidOperationException("The rclone remote is not valid.");
        }

        var args = new List<string> { "lsjson", remote.Trim(), "--no-modtime", "--no-mimetype" };
        AddConfig(args);
        var result = await _runner.RunAsync(args, TimeSpan.FromMinutes(3), cancellationToken).ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException(ProtonDriveClient.Describe(result, "rclone could not list the remote"));
        }

        var items = new List<(string, bool)>();
        var start = result.StdOut.IndexOf('[');
        if (start < 0)
        {
            return items;
        }

        try
        {
            using var document = JsonDocument.Parse(result.StdOut.Substring(start));
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return items;
            }

            foreach (var element in document.RootElement.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty("Name", out var name) || name.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                var isDir = element.TryGetProperty("IsDir", out var dir) && dir.ValueKind == JsonValueKind.True;
                items.Add((name.GetString() ?? string.Empty, isDir));
            }
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException("rclone returned a listing that could not be read: " + ex.Message);
        }

        return items;
    }

    private void AddConfig(List<string> args)
    {
        if (!string.IsNullOrWhiteSpace(_config.RcloneConfigPath))
        {
            args.Add("--config");
            args.Add(_config.RcloneConfigPath.Trim());
        }
    }
}
