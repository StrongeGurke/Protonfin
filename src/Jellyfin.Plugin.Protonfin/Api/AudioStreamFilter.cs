using System.Net.Http.Headers;
using Jellyfin.Plugin.Protonfin.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Jellyfin.Plugin.Protonfin.Api;

/// <summary>
/// For audio, Jellyfin hands out the .strm file itself or redirects to its link, which only works on
/// the server. In both cases the sound is relayed from the bridge instead, bit for bit.
/// </summary>
public sealed class AudioStreamFilter : IAsyncResultFilter
{
    public async Task OnResultExecutionAsync(ResultExecutingContext context, ResultExecutionDelegate next)
    {
        var config = Plugin.Instance?.Configuration;
        if (config is { NativeEnabled: true } && context.HttpContext.Request.Path.Value?.Contains("/Audio/", StringComparison.OrdinalIgnoreCase) == true)
        {
            var prefix = BridgeManager.BaseUrl(config) + "/s/";
            var url = context.Result switch
            {
                RedirectResult redirect => redirect.Url,
                PhysicalFileResult file when file.FileName.EndsWith(".strm", StringComparison.OrdinalIgnoreCase)
                    && PathSafety.IsUnder(Plugin.Instance!.GetNativeRoot(), file.FileName)
                    => (await File.ReadAllTextAsync(file.FileName, context.HttpContext.RequestAborted).ConfigureAwait(false)).Trim(),
                _ => null,
            };
            if (url is not null && url.StartsWith(prefix, StringComparison.Ordinal))
            {
                context.Result = new RelayResult(url);
            }
        }

        await next().ConfigureAwait(false);
    }

    private sealed class RelayResult : IActionResult
    {
        private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };
        private readonly string _url;

        public RelayResult(string url)
        {
            _url = url;
        }

        public async Task ExecuteResultAsync(ActionContext context)
        {
            var incoming = context.HttpContext.Request;
            var outgoing = context.HttpContext.Response;
            var cancellation = context.HttpContext.RequestAborted;
            using var request = new HttpRequestMessage(HttpMethods.IsHead(incoming.Method) ? HttpMethod.Head : HttpMethod.Get, _url);
            if (RangeHeaderValue.TryParse(incoming.Headers.Range.ToString(), out var range))
            {
                request.Headers.Range = range;
            }

            try
            {
                using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
                outgoing.StatusCode = (int)response.StatusCode;
                outgoing.ContentType = response.Content.Headers.ContentType?.ToString();
                outgoing.ContentLength = response.Content.Headers.ContentLength;
                outgoing.Headers.AcceptRanges = "bytes";
                if (response.Content.Headers.ContentRange is { } contentRange)
                {
                    outgoing.Headers.ContentRange = contentRange.ToString();
                }

                await response.Content.CopyToAsync(outgoing.Body, cancellation).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException || ex is IOException || ex is HttpRequestException)
            {
                // The player stopped or skipped.
                if (!outgoing.HasStarted)
                {
                    outgoing.StatusCode = 502;
                }
            }
        }
    }
}
