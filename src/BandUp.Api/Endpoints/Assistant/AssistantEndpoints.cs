using System.Text.Json;
using System.Threading.RateLimiting;
using BandUp.Api.Errors;
using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Assistant;
using Microsoft.Net.Http.Headers;

namespace BandUp.Api.Endpoints.Assistant;

internal sealed class AssistantRequestMetadata;

public sealed class AssistantEndpoints : IEndpointGroup
{
    internal const string Route = "/api/assistant/ask";
    internal const string RateLimitPolicy = "assistant";
    internal const int MaxBodyBytes = 8192;
    private static readonly JsonSerializerOptions RequestJson = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false,
        PropertyNameCaseInsensitive = false,
    };

    public string Prefix => "assistant";
    public bool RequiresDiagnostics => false;

    public void MapEndpoints(IEndpointRouteBuilder endpoints) =>
        endpoints.MapPost("/ask", AskAsync)
            .WithName("Assistant_Ask")
            .WithMetadata(new AssistantRequestMetadata())
            .RequireAuthorization()
            .RequireRateLimiting(RateLimitPolicy)
            .Produces<AssistantAskResponse>()
            .ProducesProblem(400)
            .ProducesProblem(401)
            .ProducesProblem(413)
            .ProducesProblem(415)
            .ProducesProblem(429)
            .ProducesProblem(503)
            .WithSummary("Ask an English educational question using approved BandUp sources.");

    private static async Task<IResult> AskAsync(HttpContext http, IDispatcher dispatcher,
        AssistantExecutionOptions options, TimeProvider clock,
        [FromKeyedServices(RateLimitPolicy)] ConcurrencyLimiter concurrency, CancellationToken ct)
    {
        if (!options.Enabled)
        {
            return Unavailable(AssistantErrors.Unavailable(), http);
        }
        var request = http.Request;
        if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var mediaType) ||
            !string.Equals(mediaType.MediaType.Value, "application/json", StringComparison.OrdinalIgnoreCase) ||
            (mediaType.Charset.HasValue &&
                !string.Equals(HeaderUtilities.RemoveQuotes(mediaType.Charset).Value, "utf-8", StringComparison.OrdinalIgnoreCase)))
        {
            return new ProblemResult(ProblemDetailsFactory.ForBadHttpRequest(http, StatusCodes.Status415UnsupportedMediaType));
        }
        if (request.ContentLength > MaxBodyBytes)
        {
            return TooLarge(http);
        }

        ct.ThrowIfCancellationRequested();
        using var lease = concurrency.AttemptAcquire();
        if (!lease.IsAcquired)
        {
            return Unavailable(new Error("ASSISTANT_BUSY", "The Assistant is busy. Try again later.", ErrorType.Unavailable), http);
        }

        long start = clock.GetTimestamp();
        AssistantAskRequest? input;
        using (var deadline = new CancellationTokenSource(options.RequestTimeout, clock))
        using (var binding = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token))
        {
            var bytes = new byte[MaxBodyBytes + 1];
            try
            {
                int length = await request.Body.ReadAtLeastAsync(bytes, bytes.Length, false, binding.Token);
                binding.Token.ThrowIfCancellationRequested();
                if (length > MaxBodyBytes)
                {
                    return TooLarge(http);
                }
                input = JsonSerializer.Deserialize<AssistantAskRequest>(bytes.AsSpan(0, length), RequestJson);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested && deadline.IsCancellationRequested)
            {
                return Unavailable(AssistantErrors.Timeout(), http);
            }
            catch (JsonException)
            {
                return new ProblemResult(ProblemDetailsFactory.ForBadHttpRequest(http, StatusCodes.Status400BadRequest));
            }
        }

        if (input?.Question is null)
        {
            return Error.Validation(new Dictionary<string, string[]> { ["question"] = ["Enter a question."] }).ToProblem(http);
        }
        ct.ThrowIfCancellationRequested();
        var result = await dispatcher.QueryAsync<AskAssistantQuery, AssistantAnswer>(new(input.Question, start), ct);
        return result.IsSuccess ? TypedResults.Ok(AssistantAskResponse.From(result.Value)) :
            result.Error!.Type == ErrorType.Unavailable ? Unavailable(result.Error, http) : result.ToProblem(http);
    }

    private static ProblemResult TooLarge(HttpContext http) =>
        new(ProblemDetailsFactory.ForBadHttpRequest(http, StatusCodes.Status413PayloadTooLarge));

    private static ProblemResult Unavailable(Error error, HttpContext http)
    {
        var problem = ProblemDetailsFactory.ForError(error, http);
        problem.Status = StatusCodes.Status503ServiceUnavailable;
        problem.Title = ErrorHttpMapper.TitleFor(StatusCodes.Status503ServiceUnavailable);
        return new(problem);
    }
}
