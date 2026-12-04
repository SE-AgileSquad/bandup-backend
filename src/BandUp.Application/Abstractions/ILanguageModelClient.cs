using System.Text.Json;

namespace BandUp.Application.Abstractions;

public interface ILanguageModelClient
{
    Task<LanguageModelResult> GenerateAsync(LanguageModelRequest request, TimeSpan budget, CancellationToken ct);
}

public sealed class LanguageModelRequest(string instructions, string inputJson, JsonElement schema)
{
    public string Instructions { get; } = instructions;
    public string InputJson { get; } = inputJson;
    public JsonElement Schema { get; } = schema;
}

public enum LanguageModelFailure
{
    Retryable,
    RateLimited,
    Timeout,
    InvalidFeedback,
    Terminal,
    Cancelled
}

public sealed class LanguageModelResult
{
    private LanguageModelResult(string? json, LanguageModelFailure? failure, TimeSpan? retryAfter)
    {
        Json = json;
        Failure = failure;
        RetryAfter = retryAfter;
    }

    public string? Json { get; }
    public LanguageModelFailure? Failure { get; }
    public TimeSpan? RetryAfter { get; }

    public static LanguageModelResult Success(string json) => new(json, null, null);
    public static LanguageModelResult Failed(LanguageModelFailure failure, TimeSpan? retryAfter = null) =>
        new(null, failure, retryAfter);
}
