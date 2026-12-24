using System.Net.Http.Headers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.Protonfin.Services;

/// <summary>Passes a file from the bridge on to the player byte for byte, with seeking.</summary>
public sealed class RelayResult : IActionResult
{
    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private readonly string _url;
    private readonly bool _download;

    public RelayResult(string url, bool download)
    {
        _url = url;
        _download = download;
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

            if (_download && response.IsSuccessStatusCode)
            {
                var disposition = new Microsoft.Net.Http.Headers.ContentDispositionHeaderValue("attachment");
                disposition.SetHttpFileName(Uri.UnescapeDataString(_url[(_url.LastIndexOf('/') + 1)..]));
                outgoing.Headers.ContentDisposition = disposition.ToString();
            }

            await response.Content.CopyToAsync(outgoing.Body, cancellation).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException || ex is IOException || ex is HttpRequestException)
        {
            // Usually the player stopped or skipped.
            if (!outgoing.HasStarted)
            {
                outgoing.Clear();
                outgoing.StatusCode = StatusCodes.Status502BadGateway;
            }
            else if (!cancellation.IsCancellationRequested)
            {
                // Closing the connection tells the player that something is missing, so that it asks again.
                context.HttpContext.Abort();
            }
        }
    }
}
