using Jellyfin.Plugin.Protonfin.Services;
using MediaBrowser.Model.MediaInfo;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Jellyfin.Plugin.Protonfin.Api;

/// <summary>
/// The bridge only listens on the server itself, so players must not be told to open its links
/// directly. Jellyfin then relays the stream, still without transcoding.
/// </summary>
public sealed class PlaybackInfoFilter : IResultFilter
{
    public void OnResultExecuting(ResultExecutingContext context)
    {
        var config = Plugin.Instance?.Configuration;
        if (config is null || !config.NativeEnabled || context.Result is not ObjectResult { Value: PlaybackInfoResponse response })
        {
            return;
        }

        var prefix = BridgeManager.BaseUrl(config) + "/s/";
        foreach (var source in response.MediaSources)
        {
            if (source.Path is not null && source.Path.StartsWith(prefix, StringComparison.Ordinal))
            {
                source.SupportsDirectPlay = false;
                source.IsRemote = false;
            }
        }
    }

    public void OnResultExecuted(ResultExecutedContext context)
    {
    }
}
