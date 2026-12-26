using System.Buffers;
using BandUp.Api.Errors;
using BandUp.Application.Abstractions;
using BandUp.Application.Features.Listening.Learner;
using Microsoft.Net.Http.Headers;

namespace BandUp.Api.Endpoints.Listening;

internal static class ListeningAudioEndpoints
{
    internal static void Map(RouteGroupBuilder attempts)
    {
        attempts.MapMethods("/{id:guid}/audio", [HttpMethods.Head], ServeAsync)
            .WithName("Listening_HeadAudio")
            .Produces(200).ProducesProblem(401).ProducesProblem(404).ProducesProblem(409).ProducesProblem(502);
        attempts.MapGet("/{id:guid}/audio", ServeAsync)
            .WithName("Listening_GetAudio")
            .Produces(200, contentType: "audio/mpeg", additionalContentTypes: ["audio/mp4", "audio/x-m4a", "audio/m4a"])
            .Produces(206, contentType: "audio/mpeg", additionalContentTypes: ["audio/mp4", "audio/x-m4a", "audio/m4a"])
            .Produces(416).ProducesProblem(401).ProducesProblem(404).ProducesProblem(409).ProducesProblem(502);
    }

    private static async Task<IResult> ServeAsync(Guid id, IDispatcher dispatcher, HttpContext http, CancellationToken ct)
    {
        bool metadataOnly = HttpMethods.IsHead(http.Request.Method);
        var result = await dispatcher.QueryAsync<GetListeningAudioQuery, ListeningAudioAccess>(new(id, metadataOnly), ct);
        if (result.IsFailure)
        {
            return result.ToProblem(http);
        }

        var access = result.Value;
        if (metadataOnly)
        {
            SetAudioHeaders(http.Response, access, access.SizeBytes);
            return TypedResults.Empty;
        }

        var range = ParseRange(http.Request.Headers, access.SizeBytes);
        if (range is null)
        {
            http.Response.StatusCode = StatusCodes.Status416RangeNotSatisfiable;
            http.Response.Headers.AcceptRanges = "bytes";
            http.Response.Headers.ContentRange = new ContentRangeHeaderValue(access.SizeBytes).ToString();
            http.Response.ContentLength = 0;
            return TypedResults.Empty;
        }

        var (offset, length, partial) = range.Value;
        var opened = await access.OpenReadAsync(offset, length, ct);
        if (opened.IsFailure)
        {
            return opened.ToProblem(http);
        }

        await using Stream stream = opened.Value;
        SetAudioHeaders(http.Response, access, length);
        if (partial)
        {
            http.Response.StatusCode = StatusCodes.Status206PartialContent;
            http.Response.Headers.ContentRange = new ContentRangeHeaderValue(offset, offset + length - 1, access.SizeBytes).ToString();
        }

        await CopyExactlyAsync(stream, http.Response.Body, length, ct);
        return TypedResults.Empty;
    }

    private static void SetAudioHeaders(HttpResponse response, ListeningAudioAccess access, long length)
    {
        response.ContentType = access.ContentType;
        response.ContentLength = length;
        response.Headers.AcceptRanges = "bytes";
        response.Headers.XContentTypeOptions = "nosniff";
    }

    private static (long Offset, long Length, bool Partial)? ParseRange(IHeaderDictionary headers, long size)
    {
        // This resource emits no validators, so a conditional range falls back to a full response.
        if (!headers.ContainsKey(HeaderNames.Range) || headers.ContainsKey(HeaderNames.IfRange))
        {
            return (0, size, false);
        }

        if (!RangeHeaderValue.TryParse(headers.Range.ToString(), out var parsed) ||
            !string.Equals(parsed.Unit.Value, "bytes", StringComparison.OrdinalIgnoreCase) || parsed.Ranges.Count != 1)
        {
            return null;
        }

        var range = parsed.Ranges.Single();
        if (range.From is long start)
        {
            long end = Math.Min(range.To ?? size - 1, size - 1);
            return start >= 0 && start < size && end >= start ? (start, end - start + 1, true) : null;
        }

        if (range.To is not long suffixLength || suffixLength <= 0)
        {
            return null;
        }
        long length = Math.Min(suffixLength, size);
        return (size - length, length, true);
    }

    private static async Task CopyExactlyAsync(Stream source, Stream destination, long length, CancellationToken ct)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            while (length > 0)
            {
                int read = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, length)), ct);
                if (read == 0)
                {
                    throw new EndOfStreamException("The Listening audio ended before the requested range was read.");
                }
                await destination.WriteAsync(buffer.AsMemory(0, read), ct);
                length -= read;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
