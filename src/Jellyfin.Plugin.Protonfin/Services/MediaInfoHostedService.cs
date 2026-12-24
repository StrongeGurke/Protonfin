using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Hosting;

namespace Jellyfin.Plugin.Protonfin.Services;

/// <summary>Reads the media info of new entries as soon as a library scan has added them.</summary>
public sealed class MediaInfoHostedService : IHostedService
{
    private readonly ITaskManager _tasks;
    private readonly NativeLibrary _library;
    private readonly CancellationTokenSource _stopping = new();

    private readonly ILibraryManager _libraryManager;
    private int _scheduled;

    public MediaInfoHostedService(ITaskManager tasks, NativeLibrary library, ILibraryManager libraryManager)
    {
        _libraryManager = libraryManager;
        _tasks = tasks;
        _library = library;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _tasks.TaskCompleted += OnTaskCompleted;
        _libraryManager.ItemAdded += OnItemAdded;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _tasks.TaskCompleted -= OnTaskCompleted;
        _libraryManager.ItemAdded -= OnItemAdded;
        _stopping.Cancel();
        return Task.CompletedTask;
    }

    /// <summary>An update looks only at the new files, so no library scan finishes afterwards.</summary>
    private void OnItemAdded(object? sender, ItemChangeEventArgs e)
    {
        var plugin = Plugin.Instance;
        if (plugin?.Configuration.NativeEnabled != true
            || e.Item.Path?.StartsWith(plugin.GetNativeRoot(), StringComparison.Ordinal) != true
            || Interlocked.Exchange(ref _scheduled, 1) == 1)
        {
            return;
        }

        var root = plugin.GetNativeRoot();
        _ = Task.Run(async () =>
        {
            try
            {
                // Items arrive one by one, read them together.
                await Task.Delay(TimeSpan.FromSeconds(30), _stopping.Token).ConfigureAwait(false);
                Interlocked.Exchange(ref _scheduled, 0);
                await _library.ReadMediaInfoAsync(root, null, _stopping.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        });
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
