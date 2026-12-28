using Jellyfin.Plugin.Protonfin.Services;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.MediaInfo;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Jellyfin.Plugin.Protonfin.Api;

/// <summary>
/// The bridge only listens on the server itself, so players must not be told to open its links
/// directly. Jellyfin then relays the stream, still without transcoding.
/// </summary>
public sealed class PlaybackInfoFilter : IAsyncResultFilter
{
    /// <summary>Longer than reading an index usually takes, shorter than anybody would notice.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(2);

    private readonly SeekIndexService _seekIndex;

    public PlaybackInfoFilter(SeekIndexService seekIndex)
    {
        _seekIndex = seekIndex;
    }

    /// <summary>
    /// Keeps players away from the local address. A source that needs no repackaging is described
    /// like a file on the server, so every player asks Jellyfin's stream address for it. Android TV
    /// cannot start a source that allows neither direct play nor comes with a TranscodingUrl.
    /// </summary>
    public static void ServeThroughJellyfin(MediaSourceInfo source)
    {
        source.IsRemote = false;
        if (source.TranscodingUrl is null)
        {
            source.Protocol = MediaProtocol.File;
        }
        else
        {
            source.SupportsDirectPlay = false;
        }
    }

    public async Task OnResultExecutionAsync(ResultExecutingContext context, ResultExecutionDelegate next)
    {
        if (Plugin.Instance?.Configuration is { NativeEnabled: true } config && context.Result is ObjectResult { Value: PlaybackInfoResponse response })
        {
            var prefix = BridgeManager.BaseUrl(config) + "/s/";
            var indexes = new List<Task>();
            foreach (var source in response.MediaSources)
            {
                if (source.Path is null || !source.Path.StartsWith(prefix, StringComparison.Ordinal))
                {
                    continue;
                }

                ServeThroughJellyfin(source);

                // Jellyfin needs the index only when it repackages the video for this player.
                if (source.TranscodingUrl is not null && Guid.TryParse(source.Id, out var id))
                {
                    indexes.Add(_seekIndex.EnsureAsync(id, source.Path));
                }
            }

            if (indexes.Count > 0)
            {
                await Task.WhenAny(Task.WhenAll(indexes), Task.Delay(Patience, context.HttpContext.RequestAborted)).ConfigureAwait(false);
            }
        }

        await next().ConfigureAwait(false);
    }
}
