using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BandUp.Application.Abstractions;
using BandUp.Infrastructure.Configuration;
using Microsoft.Extensions.Options;

namespace BandUp.Infrastructure.AI;

internal sealed class AvalAiLanguageModelClient(HttpClient http, IOptions<AvalAiSettings> options,
    TimeSpan requestTimeout, TimeProvider clock, bool enabled = true) : ILanguageModelClient
{
    internal const int MaxResponseBytes = 128 * 1024;
    private static readonly JsonDocumentOptions StrictJson = new() { AllowDuplicateProperties = false };

    public Task<LanguageModelResult> GenerateAsync(LanguageModelRequest request, TimeSpan budget, CancellationToken ct) =>
        GenerateAsync(request, budget, ct, static json => json.GetRawText());

    internal async Task<LanguageModelResult> GenerateAsync(LanguageModelRequest request, TimeSpan budget,
        CancellationToken ct, Func<JsonElement, string> normalize)
    {
        if (ct.IsCancellationRequested)
        {
            return LanguageModelResult.Failed(LanguageModelFailure.Cancelled);
        }
        if (budget <= TimeSpan.Zero)
        {
            return LanguageModelResult.Failed(LanguageModelFailure.Timeout);
        }

        try
        {
            var settings = options.Value;
            var endpoint = settings.Endpoint();
            if (!enabled || endpoint is null || !settings.HasValidModelSettings() ||
                request.Schema.ValueKind != JsonValueKind.Object || !IsSchemaName(request.SchemaName))
            {
                return LanguageModelResult.Failed(LanguageModelFailure.Terminal);
            }

            using var timeout = new CancellationTokenSource(
                budget < requestTimeout ? budget : requestTimeout, clock);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
            using var outbound = new HttpRequestMessage(HttpMethod.Post, endpoint);
            outbound.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey);
            outbound.Content = JsonContent.Create(new
            {
                model = settings.Model,
                stream = false,
                max_completion_tokens = settings.MaxOutputTokens,
                messages = new[]
                {
                    new { role = "system", content = request.Instructions },
                    new { role = "user", content = request.InputJson }
                },
                response_format = new
                {
                    type = "json_schema",
                    json_schema = new { name = request.SchemaName, strict = true, schema = request.Schema }
                }
            });

            using var response = await http.SendAsync(outbound, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            deadline.Token.ThrowIfCancellationRequested();
            var result = response.IsSuccessStatusCode
                ? await ReadStructuredResponseAsync(response.Content, deadline.Token, normalize)
                : ClassifyStatus(response);
            deadline.Token.ThrowIfCancellationRequested();
            return result;
        }
        catch (OperationCanceledException)
        {
            return LanguageModelResult.Failed(ct.IsCancellationRequested
                ? LanguageModelFailure.Cancelled : LanguageModelFailure.Timeout);
        }
        catch (HttpRequestException exception) when (exception.HttpRequestError == HttpRequestError.SecureConnectionError)
        {
            return LanguageModelResult.Failed(LanguageModelFailure.Terminal);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException)
        {
            return LanguageModelResult.Failed(LanguageModelFailure.Retryable);
        }
        catch (Exception exception) when (exception is InvalidOperationException or FormatException or ArgumentException)
        {
            return LanguageModelResult.Failed(LanguageModelFailure.Terminal);
        }
    }

    private static bool IsSchemaName(string name) =>
        name.Length is > 0 and <= 64 && name.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_');

    private static async Task<LanguageModelResult> ReadStructuredResponseAsync(HttpContent content, CancellationToken ct,
        Func<JsonElement, string> normalize)
    {
        if (content.Headers.ContentLength > MaxResponseBytes)
        {
            return LanguageModelResult.Rejected(LanguageModelResponseRejection.BodyLimit);
        }
        using var stream = await content.ReadAsStreamAsync(ct);
        var buffer = new byte[MaxResponseBytes + 1];
        int length = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken: ct);
        if (length > MaxResponseBytes)
        {
            return LanguageModelResult.Rejected(LanguageModelResponseRejection.BodyLimit);
        }

        int? totalTokens = null;
        var rejection = LanguageModelResponseRejection.Envelope;
        try
        {
            using var envelope = JsonDocument.Parse(buffer.AsMemory(0, length), StrictJson);
            totalTokens = envelope.RootElement.TryGetProperty("usage", out var usage) &&
                usage.ValueKind == JsonValueKind.Object && usage.TryGetProperty("total_tokens", out var total) &&
                total.ValueKind == JsonValueKind.Number && total.TryGetInt32(out int tokens) && tokens >= 0
                ? tokens : null;
            if (!envelope.RootElement.TryGetProperty("choices", out var choices) || choices.GetArrayLength() != 1)
            {
                return LanguageModelResult.Rejected(rejection, totalTokens);
            }
            var choice = choices[0];
            if (!choice.TryGetProperty("finish_reason", out var finish) || finish.ValueKind != JsonValueKind.String)
            {
                return LanguageModelResult.Rejected(rejection, totalTokens);
            }
            if (!finish.ValueEquals("stop"))
            {
                var finishRejection = finish.GetString() switch
                {
                    "length" => LanguageModelResponseRejection.FinishLength,
                    "content_filter" => LanguageModelResponseRejection.FinishContentFilter,
                    "tool_calls" or "function_call" => LanguageModelResponseRejection.FinishToolCall,
                    _ => LanguageModelResponseRejection.FinishOther,
                };
                return LanguageModelResult.Rejected(finishRejection, totalTokens);
            }
            if (!choice.TryGetProperty("message", out var message) ||
                !message.TryGetProperty("role", out var role) || !role.ValueEquals("assistant"))
            {
                return LanguageModelResult.Rejected(rejection, totalTokens);
            }
            if (message.TryGetProperty("refusal", out var refusal) && refusal.ValueKind != JsonValueKind.Null)
            {
                return LanguageModelResult.Rejected(LanguageModelResponseRejection.ProviderRefusal, totalTokens);
            }
            if (!message.TryGetProperty("content", out var output) || string.IsNullOrWhiteSpace(output.GetString()))
            {
                return LanguageModelResult.Rejected(rejection, totalTokens);
            }

            rejection = LanguageModelResponseRejection.DraftJson;
            using var modelJson = JsonDocument.Parse(output.GetString()!, StrictJson);
            if (modelJson.RootElement.ValueKind != JsonValueKind.Object)
            {
                return LanguageModelResult.Rejected(rejection, totalTokens);
            }
            rejection = LanguageModelResponseRejection.Normalization;
            return LanguageModelResult.Success(normalize(modelJson.RootElement), totalTokens);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or ArgumentException)
        {
            return LanguageModelResult.Rejected(rejection, totalTokens);
        }
    }

    private LanguageModelResult ClassifyStatus(HttpResponseMessage response)
    {
        if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
        {
            var header = response.Headers.RetryAfter;
            var delay = header?.Delta ?? (header?.Date - clock.GetUtcNow());
            var failure = response.StatusCode == HttpStatusCode.TooManyRequests
                ? LanguageModelFailure.RateLimited : LanguageModelFailure.Retryable;
            return LanguageModelResult.Failed(failure,
                delay < TimeSpan.Zero ? TimeSpan.Zero : delay);
        }
        return LanguageModelResult.Failed(response.StatusCode == HttpStatusCode.RequestTimeout ||
            (int)response.StatusCode >= 500 ? LanguageModelFailure.Retryable : LanguageModelFailure.Terminal);
    }
}
