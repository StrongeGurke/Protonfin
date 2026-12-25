using Jellyfin.Plugin.Protonfin.Services;
using MediaBrowser.Model.Tasks;

namespace Jellyfin.Plugin.Protonfin.ScheduledTasks;

public class NativeSyncTask : IScheduledTask
{
    private readonly NativeSyncCoordinator _coordinator;

    public NativeSyncTask(NativeSyncCoordinator coordinator)
    {
        _coordinator = coordinator;
    }

    public string Name => "Update Proton Drive streaming library";

    public string Key => "ProtonfinNativeSync";

    public string Description => "Adds and removes streaming entries for the configured Proton Drive folders. Videos are not downloaded. Skipped while Proton Drive reports no changes, see the Protonfin settings.";

    public string Category => "Protonfin";

    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        await _coordinator.RunIfNeededAsync(progress, cancellationToken).ConfigureAwait(false);
    }

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        // The bridge follows Proton Drive events, so unchanged folders are answered from its cache.
        yield return new TaskTriggerInfo
        {
            Type = TaskTriggerInfoType.IntervalTrigger,
            IntervalTicks = TimeSpan.FromHours(1).Ticks,
        };
    }
}
