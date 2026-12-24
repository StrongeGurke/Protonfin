using Jellyfin.Plugin.Protonfin.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Jellyfin.Plugin.Protonfin.Api;

/// <summary>
/// For music and downloads, Jellyfin hands out the .strm file itself or redirects to its link, which
/// only works on the server. In both cases the real file is relayed from the bridge instead, bit for
/// bit. This runs on Jellyfin's finished answer, so all of its permission checks have passed.
/// </summary>
public sealed class StreamFileFilter : IAsyncResultFilter
{
    public async Task OnResultExecutionAsync(ResultExecutingContext context, ResultExecutionDelegate next)
    {
        if (Plugin.Instance is { Configuration.NativeEnabled: true } plugin)
        {
            var url = context.Result switch
            {
                RedirectResult redirect when context.HttpContext.Request.Path.Value?.Contains("/Audio/", StringComparison.OrdinalIgnoreCase) == true => redirect.Url,
                PhysicalFileResult file when file.FileName.EndsWith(".strm", StringComparison.OrdinalIgnoreCase)
                    && PathSafety.IsUnder(plugin.GetNativeRoot(), file.FileName)
                    && File.Exists(file.FileName)
                    => (await File.ReadAllTextAsync(file.FileName, context.HttpContext.RequestAborted).ConfigureAwait(false)).Trim(),
                _ => null,
            };
            if (url is not null && url.StartsWith(BridgeManager.BaseUrl(plugin.Configuration) + "/s/", StringComparison.Ordinal))
            {
                var download = context.ActionDescriptor is ControllerActionDescriptor { ControllerName: "Library" };
                context.Result = new RelayResult(url, download);
            }
        }

        await next().ConfigureAwait(false);
    }
}
