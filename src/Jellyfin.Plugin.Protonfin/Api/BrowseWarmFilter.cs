using Jellyfin.Plugin.Protonfin.Services;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Jellyfin.Plugin.Protonfin.Api;

/// <summary>When somebody opens a film or episode, its start is loaded before they press play.</summary>
public sealed class BrowseWarmFilter : IResultFilter
{
    private readonly ILibraryManager _libraryManager;
    private readonly InstantStartService _instantStart;

    public BrowseWarmFilter(ILibraryManager libraryManager, InstantStartService instantStart)
    {
        _libraryManager = libraryManager;
        _instantStart = instantStart;
    }

    public void OnResultExecuting(ResultExecutingContext context)
    {
    }

    public void OnResultExecuted(ResultExecutedContext context)
    {
        if (Plugin.Instance?.Configuration is not { NativeEnabled: true, InstantStart: true }
            || context.Result is not ObjectResult { Value: BaseItemDto dto }
            || dto.RunTimeTicks is not > 0)
        {
            return;
        }

        var item = _libraryManager.GetItemById(dto.Id);
        if (item?.Path is null || !item.Path.EndsWith(".strm", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var position = dto.UserData?.PlaybackPositionTicks ?? 0;
        double? fraction = position > 0 ? (double)position / dto.RunTimeTicks.Value : null;
        _ = Task.Run(() => _instantStart.PrepareAsync(item, fraction));
    }
}
