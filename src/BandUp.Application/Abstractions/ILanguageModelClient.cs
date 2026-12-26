using System.Text.Json;

namespace BandUp.Application.Abstractions;

public interface ILanguageModelClient
{
    Task<LanguageModelResult> GenerateAsync(LanguageModelRequest request, TimeSpan budget, CancellationToken ct);
}

public sealed class LanguageModelRequest(string instructions, string inputJson, string schemaName, JsonElement schema)
{
    public string Instructions { get; } = instructions;
    public string InputJson { get; } = inputJson;
    public string SchemaName { get; } = schemaName;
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

internal enum LanguageModelResponseRejection
{
    BodyLimit,
    Envelope,
    FinishLength,
    FinishContentFilter,
    FinishToolCall,
    FinishOther,
    ProviderRefusal,
    DraftJson,
    Normalization
}

public sealed class LanguageModelResult
{
    private LanguageModelResult(string? json, LanguageModelFailure? failure, TimeSpan? retryAfter, int? totalTokens,
        LanguageModelResponseRejection? rejection = null)
    {
        Json = json;
        Failure = failure;
        RetryAfter = retryAfter;
        TotalTokens = totalTokens;
        Rejection = rejection;
    }

    public string? Json { get; }
    public LanguageModelFailure? Failure { get; }
    public TimeSpan? RetryAfter { get; }
    public int? TotalTokens { get; }
    internal LanguageModelResponseRejection? Rejection { get; }

    public static LanguageModelResult Success(string json, int? totalTokens = null) => new(json, null, null, totalTokens);
    public static LanguageModelResult Failed(LanguageModelFailure failure, TimeSpan? retryAfter = null, int? totalTokens = null) =>
        new(null, failure, retryAfter, totalTokens);

    internal static LanguageModelResult Rejected(LanguageModelResponseRejection rejection, int? totalTokens = null) =>
        new(null, LanguageModelFailure.InvalidFeedback, null, totalTokens, rejection);
}
