using Jellyfin.Plugin.Protonfin.Services;
using MediaBrowser.Model.Tasks;

namespace Jellyfin.Plugin.Protonfin.ScheduledTasks;

public class MediaInfoTask : IScheduledTask
{
    private readonly NativeLibrary _library;

    public MediaInfoTask(NativeLibrary library)
    {
        _library = library;
    }

    public string Name => "Read media info of Proton Drive files";

    public string Key => "ProtonfinMediaInfo";

    public string Description => "Reads duration, resolution and tracks of new streaming entries, so they show quality and can be resumed.";

    public string Category => "Protonfin";

    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var plugin = Plugin.Instance;
        if (plugin?.Configuration.NativeEnabled == true)
        {
            await _library.ReadMediaInfoAsync(plugin.GetNativeRoot(), progress, cancellationToken).ConfigureAwait(false);
        }
    }

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        yield return new TaskTriggerInfo
        {
            Type = TaskTriggerInfoType.DailyTrigger,
            TimeOfDayTicks = TimeSpan.FromHours(4).Ticks,
        };
    }
}
