using BandUp.Application.Features.Listening.Admin;
using BandUp.Infrastructure.Configuration;
using CloudinaryDotNet;
using CloudinaryDotNet.Actions;
using Microsoft.Extensions.Options;
using Newtonsoft.Json.Linq;
using System.Net;
namespace BandUp.Infrastructure.Listening;

public sealed class CloudinaryListeningAudioStorage(IOptions<CloudinarySettings> settings, IHttpClientFactory clients) : IListeningAudioStorage
{
    private Cloudinary Client()
    {
        var c = settings.Value;
        if (string.IsNullOrWhiteSpace(c.CloudName) || string.IsNullOrWhiteSpace(c.ApiKey) || string.IsNullOrWhiteSpace(c.ApiSecret))
        {
            throw new ListeningStorageException("Private audio storage is not configured.");
        }

        var client = new Cloudinary(new Account(c.CloudName, c.ApiKey, c.ApiSecret)); client.Api.Secure = true; client.Api.Timeout = 120000; return client;
    }
    public async Task<ListeningAudioInspection> UploadAsync(string key, string format, Stream bytes, CancellationToken ct)
    {
        try
        {
            var result = await Client().UploadAsync(new VideoUploadParams
            { PublicId = key, File = new FileDescription($"audio.{format}", bytes), Type = "authenticated", Overwrite = false }, ct);
            if (result.Error is not null || result.PublicId != key || !result.IsAudio)
            {
                throw new ListeningStorageException("The file must contain audio without video.");
            }

            return Checked(result.Format, result.Bytes, result.Duration);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        { throw new ListeningStorageException("Audio upload or validation failed. Retry or upload another file."); }
    }
    public async Task<ListeningAudioInspection> InspectAsync(string key, CancellationToken ct)
    {
        try
        {
            var result = await Client().GetResourceAsync(new ListeningAudioResourceParams(key), ct);
            if (result.Error is not null || result.PublicId != key)
            {
                throw new ListeningStorageException("Audio validation failed.");
            }
            return ReadInspection(result.JsonObj);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        { throw new ListeningStorageException("Audio metadata is unavailable. Re-upload if no file reached storage."); }
    }
    internal static ListeningAudioInspection ReadInspection(JToken metadata)
    {
        // Audio resources may contain an empty video object. Require decoded audio metadata,
        // and reject an actual video track rather than treating object presence as video.
        if (metadata["audio"] is not JObject { HasValues: true }
            || metadata["video"] is JObject { HasValues: true }
            || metadata["is_audio"]?.Value<bool>() == false)
        {
            throw new ListeningStorageException("The asset is not an audio-only recording.");
        }
        return Checked(metadata["format"]?.Value<string>() ?? "", metadata["bytes"]?.Value<long>() ?? 0,
            metadata["duration"]?.Value<double>() ?? metadata["video_duration"]?.Value<double>() ?? 0);
    }
    private static ListeningAudioInspection Checked(string format, long bytes, double seconds)
    {
        if (format is not ("mp3" or "m4a") || bytes is <= 0 or > 30000000 || !double.IsFinite(seconds) || seconds is <= 0 or > 900)
        {
            throw new ListeningStorageException("Audio must be MP3/M4A, at most 30 MB and 15 minutes.");
        }

        return new(format, bytes, checked((int)Math.Ceiling(seconds * 1000)));
    }
    public async Task<Stream> OpenReadAsync(string key, string format, long offset, long length, CancellationToken ct)
    {
        try
        {
            var client = Client();
            string url = client.Api.UrlVideoUp.Secure(true).Signed(true).Type("authenticated").Format(format).BuildUrl(key);
            using var request = new HttpRequestMessage(System.Net.Http.HttpMethod.Get, url);
            request.Headers.Range = new(offset, checked(offset + length - 1));
            using var response = await clients.CreateClient("ListeningAudio").SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();
            if (length is <= 0 or > 30000000 || offset < 0)
            {
                throw new IOException("Invalid audio range.");
            }

            if (response.StatusCode == HttpStatusCode.PartialContent && (response.Content.Headers.ContentRange?.From != offset || response.Content.Headers.ContentRange?.To != offset + length - 1))
            {
                throw new IOException("Storage returned an unexpected audio range.");
            }

            await using var source = await response.Content.ReadAsStreamAsync(ct);
            byte[] buffer = new byte[65536];
            long skip = response.StatusCode == HttpStatusCode.PartialContent ? 0 : offset;
            while (skip > 0) { int read = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(skip, buffer.Length)), ct); if (read == 0) { throw new EndOfStreamException(); } skip -= read; }
            var result = new MemoryStream(checked((int)length));
            try
            {
                long remaining = length;
                while (remaining > 0)
                {
                    int read = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(remaining, buffer.Length)), ct);
                    if (read == 0)
                    {
                        throw new EndOfStreamException();
                    }

                    result.Write(buffer, 0, read); remaining -= read;
                }
                result.Position = 0; return result;
            }
            catch { result.Dispose(); throw; }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        { throw new ListeningStorageException("Audio download failed."); }
    }
    public async Task DeleteAsync(string key, CancellationToken ct)
    {
        try
        {
            var result = await Client().DestroyAsync(new DeletionParams(key) { Type = "authenticated", ResourceType = ResourceType.Video, Invalidate = true }).WaitAsync(ct);
            if (result.Error is not null || result.Result is not ("ok" or "not found"))
            {
                throw new IOException();
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        { throw new ListeningStorageException("Audio deletion failed."); }
    }
}

// CloudinaryDotNet 1.29 exposes the deprecated ImageMetadata alias only. Send the current
// provider parameter explicitly so retries receive actual duration and codec metadata.
internal sealed class ListeningAudioResourceParams : GetResourceParams
{
    public ListeningAudioResourceParams(string key) : base(key)
    {
        ResourceType = ResourceType.Video;
        Type = "authenticated";
    }
    public override SortedDictionary<string, object> ToParamsDictionary()
    {
        var parameters = base.ToParamsDictionary();
        parameters["media_metadata"] = true;
        return parameters;
    }
}
