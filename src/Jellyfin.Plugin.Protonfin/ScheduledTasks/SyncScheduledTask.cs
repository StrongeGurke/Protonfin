using Jellyfin.Plugin.Protonfin.Services;
using MediaBrowser.Model.Tasks;

namespace Jellyfin.Plugin.Protonfin.ScheduledTasks;

public class SyncScheduledTask : IScheduledTask
{
    private readonly SyncCoordinator _coordinator;

    public SyncScheduledTask(SyncCoordinator coordinator)
    {
        _coordinator = coordinator;
    }

    public string Name => "Sync Proton Drive folders";

    public string Key => "ProtonfinSync";

    public string Description => "Downloads new and changed files from the configured Proton Drive folders into the local mirror.";

    public string Category => "Protonfin";

    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        // Where only streaming is used, the mirror sync must not report a failure every night.
        var config = Plugin.Instance?.Configuration;
        if (config is { NativeEnabled: true } && !CliRunner.Exists(config.CliPath))
        {
            return;
        }

        await _coordinator.RunAsync(false, progress, cancellationToken).ConfigureAwait(false);
    }

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        yield return new TaskTriggerInfo
        {
            Type = TaskTriggerInfoType.DailyTrigger,
            TimeOfDayTicks = TimeSpan.FromHours(3).Ticks,
        };
    }
}
