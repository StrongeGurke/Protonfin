using Jellyfin.Plugin.Protonfin.Configuration;
using Jellyfin.Plugin.Protonfin.Services;
using Xunit;

namespace Unit;

public sealed class NativeSyncTests : IDisposable
{
    private readonly string _work = Directory.CreateTempSubdirectory("protonfin-unit").FullName;
    private readonly FakeDrive _drive = new();
    private readonly PluginConfiguration _config = new() { Mappings = { new FolderMapping { Name = "Movies", RemotePath = "/my-files/Movies" } } };

    private string Library => Path.Combine(_work, "library", "Movies");

    public void Dispose() => Directory.Delete(_work, true);

    [Fact]
    public async Task WritesLinksAndCopiesSmallFiles()
    {
        _drive.Add("Film (2020)/Film (2020).mkv");
        _drive.Add("Film (2020)/Film (2020).de.srt");
        _drive.Add("Film (2020)/notes.txt");
        var report = await RunAsync();

        Assert.Equal((2, 0, 0), (report.Downloaded, report.Failed, report.Deleted));
        Assert.Equal("link:Film (2020)/Film (2020).mkv", File.ReadAllText(Path.Combine(Library, "Film (2020)", "Film (2020).strm")).Trim());
        Assert.True(File.Exists(Path.Combine(Library, "Film (2020)", "Film (2020).de.srt")));
        Assert.Equal((0, 2), ((report = await RunAsync()).Downloaded, report.Skipped));
        Assert.Empty(Directory.EnumerateFiles(_work, "*.protonfin-part", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task AReplacedVideoIsNoticed()
    {
        _drive.Add("Film.mkv", 100);
        await RunAsync();
        var path = Path.Combine(Library, "Film.strm");
        File.SetLastWriteTimeUtc(path, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        Assert.Equal(0, (await RunAsync()).Replaced);

        _drive.Add("Film.mkv", 200);
        var report = await RunAsync();
        Assert.Equal((1, 0), (report.Replaced, report.Downloaded));
        Assert.Equal(new[] { path }, report.ChangedPaths);
        Assert.True(File.GetLastWriteTimeUtc(path) > DateTime.UtcNow.AddMinutes(-1));
        Assert.Equal(0, (await RunAsync()).Replaced);
    }

    [Fact]
    public async Task LargeRemovalsWaitForConfirmation()
    {
        for (var i = 0; i < 40; i++)
        {
            _drive.Add($"Film {i}/Film {i}.mkv");
        }

        await RunAsync();
        for (var i = 0; i < 30; i++)
        {
            _drive.Remove($"Film {i}/Film {i}.mkv");
        }

        var report = await RunAsync();
        Assert.Equal((30, 0), (report.HeldBack, report.Deleted));
        Assert.Equal(40, Count());

        report = await RunAsync(true);
        Assert.Equal((0, 30), (report.HeldBack, report.Deleted));
        Assert.Equal(10, Count());
    }

    [Fact]
    public async Task ChangedSettingsMayRemoveAtOnce()
    {
        for (var i = 0; i < 40; i++)
        {
            _drive.Add($"Trailers/Film {i}.mkv");
        }

        _drive.Add("Film.mkv");
        await RunAsync();
        _config.ExcludePatterns = "Trailers/**";
        Assert.Equal(40, (await RunAsync()).Deleted);
    }

    [Fact]
    public async Task NothingIsRemovedAfterAFailedListingOrFromAnEmptyAccount()
    {
        _drive.Add("A/A.mkv");
        _drive.Add("B/B.mkv");
        await RunAsync();
        _drive.Remove("A/A.mkv");
        _drive.Broken = "B";
        var report = await RunAsync();
        Assert.Equal((0, 1), (report.Deleted, report.Failed));

        _drive.Broken = null;
        Assert.Equal(1, (await RunAsync()).Deleted);
        _drive.Remove("B/B.mkv");
        report = await RunAsync();
        Assert.Equal((0, 1), (report.Deleted, report.HeldBack));
    }

    [Fact]
    public async Task ForeignFilesAreLeftAlone()
    {
        _drive.Add("Film.mkv");
        Directory.CreateDirectory(Library);
        File.WriteAllText(Path.Combine(Library, "Film.strm"), "mine");
        await RunAsync();
        Assert.Equal("mine", File.ReadAllText(Path.Combine(Library, "Film.strm")));
    }

    private int Count() => Directory.EnumerateFiles(Library, "*.strm", SearchOption.AllDirectories).Count();

    private Task<SyncReport> RunAsync(bool removeNow = false)
        => new NativeSync(_config, _drive, new ManifestStore(Path.Combine(_work, "data")), Path.Combine(_work, "library"), _ => { }, removeNow).RunAsync(null, default);

    private sealed class FakeDrive : INativeSource
    {
        private readonly SortedDictionary<string, long> _files = new(StringComparer.Ordinal);

        public string? Broken { get; set; }

        public void Add(string path, long size = 1000) => _files[path] = size;

        public void Remove(string path) => _files.Remove(path);

        public Task<List<BridgeEntry>> ListAsync(string? id, string path, CancellationToken cancellationToken)
        {
            if (Broken is not null && id == Broken)
            {
                throw new InvalidOperationException("listing failed");
            }

            var prefix = id is null ? string.Empty : id + "/";
            var inside = _files.Where(f => f.Key.StartsWith(prefix, StringComparison.Ordinal)).Select(f => (Name: f.Key[prefix.Length..], Size: f.Value)).ToList();
            var folders = inside.Where(f => f.Name.Contains('/')).Select(f => f.Name[..f.Name.IndexOf('/')]).Distinct().Select(n => new BridgeEntry(prefix + n, n, "folder", null, null));
            var files = inside.Where(f => !f.Name.Contains('/')).Select(f => new BridgeEntry(prefix + f.Name, f.Name, "file", f.Size, "2026-01-01"));
            return Task.FromResult(folders.Concat(files).ToList());
        }

        public string StreamUrl(string id, string name) => "link:" + id;

        public Task DownloadAsync(string url, string target, CancellationToken cancellationToken) => File.WriteAllTextAsync(target, url, cancellationToken);
    }
}
