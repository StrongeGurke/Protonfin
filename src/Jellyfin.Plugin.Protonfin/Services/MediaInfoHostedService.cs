using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Hosting;

namespace Jellyfin.Plugin.Protonfin.Services;

/// <summary>Reads the media info of new entries as soon as a library scan has added them.</summary>
public sealed class MediaInfoHostedService : IHostedService
{
    private readonly ITaskManager _tasks;
    private readonly NativeLibrary _library;
    private readonly CancellationTokenSource _stopping = new();

    public MediaInfoHostedService(ITaskManager tasks, NativeLibrary library)
    {
        _tasks = tasks;
        _library = library;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _tasks.TaskCompleted += OnTaskCompleted;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _tasks.TaskCompleted -= OnTaskCompleted;
        _stopping.Cancel();
        return Task.CompletedTask;
    }

    private void OnTaskCompleted(object? sender, TaskCompletionEventArgs e)
    {
        var plugin = Plugin.Instance;
        if (e.Result.Key == "RefreshLibrary" && plugin?.Configuration.NativeEnabled == true)
        {
            var root = plugin.GetNativeRoot();
            _ = Task.Run(() => _library.ReadMediaInfoAsync(root, null, _stopping.Token));
        }
    }
}
