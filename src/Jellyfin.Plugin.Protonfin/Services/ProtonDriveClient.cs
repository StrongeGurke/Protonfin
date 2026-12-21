using System.Text.RegularExpressions;
using Jellyfin.Plugin.Protonfin.Configuration;

namespace Jellyfin.Plugin.Protonfin.Services;

public sealed class ProtonDriveClient
{
    private static readonly Regex VersionPattern = new(@"\d+\.\d+\.\d+(?:[-+][0-9A-Za-z.\-]+)?", RegexOptions.Compiled);

    private readonly CliRunner _runner;

    public ProtonDriveClient(PluginConfiguration config)
    {
        _runner = new CliRunner(config);
        Config = config;
    }

    public PluginConfiguration Config { get; }

    public async Task<string?> GetVersionAsync(CancellationToken cancellationToken)
    {
        foreach (var args in new[] { new[] { "version" }, new[] { "--version" } })
        {
            var result = await _runner.RunAsync(args, TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false);
            if (result.ExitCode == 0)
            {
                var match = VersionPattern.Match(result.StdOut + " " + result.StdErr);
                if (match.Success)
                {
                    return match.Value;
                }

                var text = result.StdOut.Trim();
                if (text.Length > 0)
                {
                    return text.Length > 80 ? text.Substring(0, 80) : text;
                }
            }
        }

        return null;
    }

    public async Task<IReadOnlyList<RemoteNode>> ListAsync(string remotePath, CancellationToken cancellationToken)
    {
        var result = await _runner
            .RunAsync(new[] { "filesystem", "list", "-j", remotePath }, TimeSpan.FromMinutes(5), cancellationToken)
            .ConfigureAwait(false);

        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException(Describe(result, $"Listing {remotePath} failed"));
        }

        return ListingParser.Parse(result.StdOut);
    }

    public async Task<bool> IsAuthenticatedAsync(CancellationToken cancellationToken)
    {
        var result = await _runner
            .RunAsync(new[] { "filesystem", "list", "-j", "/" }, TimeSpan.FromMinutes(2), cancellationToken)
            .ConfigureAwait(false);
        return result.ExitCode == 0;
    }

    public async Task<string> LogoutAsync(CancellationToken cancellationToken)
    {
        var result = await _runner
            .RunAsync(new[] { "auth", "logout" }, TimeSpan.FromSeconds(60), cancellationToken)
            .ConfigureAwait(false);
        return result.ExitCode == 0 ? "Signed out." : Describe(result, "Sign-out failed");
    }

    public async Task DownloadFileAsync(
        string remoteFile,
        string targetDirectory,
        TimeSpan stallTimeout,
        CancellationToken cancellationToken)
    {
        var result = await _runner
            .RunAsync(
                new[] { "filesystem", "download", remoteFile, targetDirectory },
                TimeSpan.FromHours(24),
                cancellationToken,
                () => DirectorySize(targetDirectory),
                stallTimeout)
            .ConfigureAwait(false);

        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException(Describe(result, $"Download of {remoteFile} failed"));
        }
    }

    public async Task DownloadBatchAsync(
        IReadOnlyList<string> remoteFiles,
        string targetDirectory,
        TimeSpan stallTimeout,
        CancellationToken cancellationToken)
    {
        var arguments = new List<string> { "filesystem", "download", "-j" };
        arguments.AddRange(remoteFiles);
        arguments.Add(targetDirectory);

        var result = await _runner
            .RunAsync(arguments, TimeSpan.FromHours(24), cancellationToken, () => DirectorySize(targetDirectory), stallTimeout)
            .ConfigureAwait(false);

        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException(Describe(result, "Batch download reported failures"));
        }
    }

    public static string Describe(CliResult result, string prefix)
    {
        var detail = (result.StdErr + "\n" + result.StdOut).Trim();
        if (detail.Length > 600)
        {
            detail = detail.Substring(0, 600) + "...";
        }

        return detail.Length == 0
            ? $"{prefix} (exit code {result.ExitCode})."
            : $"{prefix} (exit code {result.ExitCode}): {detail}";
    }

    private static long DirectorySize(string directory)
    {
        try
        {
            long total = 0;
            foreach (var file in new DirectoryInfo(directory).EnumerateFiles("*", SearchOption.AllDirectories))
            {
                total += file.Length;
            }

            return total;
        }
        catch (IOException)
        {
            return 0;
        }
        catch (UnauthorizedAccessException)
        {
            return 0;
        }
    }
}
