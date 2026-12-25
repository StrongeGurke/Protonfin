using Jellyfin.Plugin.Protonfin.Configuration;
using Jellyfin.Plugin.Protonfin.Services;
using Xunit;

namespace Unit;

public class UpdateStateTests
{
    private static readonly DateTime Now = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
    private readonly PluginConfiguration _config = new() { Mappings = { new FolderMapping { Name = "Movies", RemotePath = "/my-files/Movies" } } };
    private readonly string _root = Path.GetTempPath();

    private bool Skips(BridgeChanges? changes, double hours = 1)
        => UpdateState.IsCurrent(_last, _config, _root, changes, Now.AddHours(hours));

    private readonly UpdateState _last;

    public UpdateStateTests() => _last = UpdateState.Of(_config, _root, new BridgeChanges(true, 3), Now);

    [Fact]
    public void AnUpdateIsSkippedOnlyWhileNothingChanged()
    {
        Assert.True(Skips(new BridgeChanges(true, 3)));
        Assert.False(Skips(new BridgeChanges(true, 4)));
        Assert.False(Skips(new BridgeChanges(false, 3)));
        Assert.False(Skips(null));
        Assert.False(Skips(new BridgeChanges(true, 3), 6));
        Assert.False(UpdateState.IsCurrent(null, _config, _root, new BridgeChanges(true, 3), Now));
        Assert.False(UpdateState.IsCurrent(_last, _config, Path.Combine(_root, "gone-" + Guid.NewGuid()), new BridgeChanges(true, 3), Now));
    }

    [Fact]
    public void ChangedSettingsAndOtherSourcesAreNeverSkipped()
    {
        var same = new BridgeChanges(true, 3);
        _config.ExcludePatterns = "Trailers/**";
        Assert.False(Skips(same));
        _config.ExcludePatterns = string.Empty;
        Assert.True(Skips(same));
        _config.FullCheckHours = 0;
        Assert.False(Skips(same));
        _config.FullCheckHours = 6;
        _config.AutoUpdate = false;
        Assert.False(Skips(same));
        _config.AutoUpdate = true;

        // What others share is not followed.
        _config.Mappings[0].RemotePath = "/shared-with-me/Movies";
        Assert.False(UpdateState.IsCurrent(UpdateState.Of(_config, _root, same, Now), _config, _root, same, Now));
    }
}
