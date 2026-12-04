using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using BandUp.Application.Abstractions;
using BandUp.Application.Features.Writing.Finalization;
using BandUp.Infrastructure.Configuration;
using BandUp.Infrastructure.Logging;
using Microsoft.Extensions.Options;
using Serilog.Context;

namespace BandUp.Infrastructure.AI;

internal sealed class AvalAiLanguageModelClient(HttpClient http, IOptions<AvalAiSettings> options,
    WritingProcessingOptions processing, TimeProvider clock) : ILanguageModelClient
{
    internal const int MaxResponseBytes = 128 * 1024;
    private static readonly JsonDocumentOptions StrictJson = new() { AllowDuplicateProperties = false };

    public async Task<LanguageModelResult> GenerateAsync(LanguageModelRequest request, TimeSpan budget, CancellationToken ct)
    {
        using var privacy = WritingTelemetryBoundary.Enter();
        using var logScope = LogContext.PushProperty(BandUpLogProperties.PrivateWritingEvaluation, true);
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
            if (endpoint is null || string.IsNullOrWhiteSpace(settings.Model) || settings.MaxOutputTokens <= 0 ||
                !IsBearerToken(settings.ApiKey))
            {
                return LanguageModelResult.Failed(LanguageModelFailure.Terminal);
            }

            using var timeout = new CancellationTokenSource(
                budget < processing.RequestTimeout ? budget : processing.RequestTimeout, clock);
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
                    json_schema = new { name = "writing_feedback_v1", strict = true, schema = ProviderSchema(request.Schema) }
                }
            });

            using var response = await http.SendAsync(outbound, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            deadline.Token.ThrowIfCancellationRequested();
            var result = response.IsSuccessStatusCode
                ? await ReadFeedbackAsync(response.Content, deadline.Token)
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

    private static bool IsBearerToken(string? token) =>
        !string.IsNullOrEmpty(token) &&
        token.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '.' or '_' or '~' or '+' or '/' or '=');

    private static LanguageModelResult InvalidFeedback() => LanguageModelResult.Failed(LanguageModelFailure.InvalidFeedback);

    private static async Task<LanguageModelResult> ReadFeedbackAsync(HttpContent content, CancellationToken ct)
    {
        if (content.Headers.ContentLength > MaxResponseBytes)
        {
            return InvalidFeedback();
        }
        using var stream = await content.ReadAsStreamAsync(ct);
        var buffer = new byte[MaxResponseBytes + 1];
        int length = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken: ct);
        if (length > MaxResponseBytes)
        {
            return InvalidFeedback();
        }

        try
        {
            using var envelope = JsonDocument.Parse(buffer.AsMemory(0, length), StrictJson);
            if (!envelope.RootElement.TryGetProperty("choices", out var choices) || choices.GetArrayLength() != 1)
            {
                return InvalidFeedback();
            }
            var choice = choices[0];
            if (!choice.TryGetProperty("finish_reason", out var finish) || !finish.ValueEquals("stop") ||
                !choice.TryGetProperty("message", out var message) ||
                !message.TryGetProperty("role", out var role) || !role.ValueEquals("assistant") ||
                (message.TryGetProperty("refusal", out var refusal) && refusal.ValueKind != JsonValueKind.Null) ||
                !message.TryGetProperty("content", out var output) || string.IsNullOrWhiteSpace(output.GetString()))
            {
                return InvalidFeedback();
            }

            using var modelJson = JsonDocument.Parse(output.GetString()!, StrictJson);
            if (modelJson.RootElement.ValueKind != JsonValueKind.Object)
            {
                return InvalidFeedback();
            }
            return LanguageModelResult.Success(NormalizeEvidence(modelJson.RootElement));
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or ArgumentException)
        {
            return InvalidFeedback();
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

    private static JsonObject ProviderSchema(JsonElement canonical)
    {
        var schema = JsonNode.Parse(canonical.GetRawText())!.AsObject();
        schema.Remove("$schema");
        schema.Remove("$id");
        var definitions = schema["$defs"]!.AsObject();
        var text = definitions["text"]!.AsObject();
        text.Remove("minLength");
        text.Remove("maxLength");
        text.Remove("pattern");
        definitions["list"]!.AsObject().Remove("maxItems");
        var criterion = definitions["criterion"]!.AsObject();
        criterion["required"]!.AsArray().Add("evidence");
        var properties = criterion["properties"]!.AsObject();
        var recommendations = properties["recommendations"]!.AsObject();
        recommendations.Remove("minItems");
        recommendations.Remove("maxItems");
        var evidence = properties["evidence"]!.DeepClone().AsObject();
        evidence.Remove("minItems");
        evidence.Remove("maxItems");
        var excerpt = evidence["items"]!["properties"]!["excerpt"]!.AsObject();
        excerpt.Remove("maxLength");
        excerpt.Remove("pattern");
        properties["evidence"] = new JsonObject
        {
            ["anyOf"] = new JsonArray(evidence, new JsonObject { ["type"] = "null" })
        };
        return schema;
    }

    private static string NormalizeEvidence(JsonElement modelJson)
    {
        var root = JsonNode.Parse(modelJson.GetRawText());
        if (root is JsonObject obj && obj["criteria"] is JsonObject criteria)
        {
            foreach (var name in new[] { "tr", "cc", "lr", "gra" })
            {
                if (criteria[name] is JsonObject criterion && criterion["evidence"] is null)
                {
                    criterion.Remove("evidence");
                }
            }
        }
        return root?.ToJsonString() ?? "null";
    }
}
