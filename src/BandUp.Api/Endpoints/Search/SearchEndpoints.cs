using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using BandUp.Api.Auth;
using BandUp.Api.Endpoints.Writing;
using BandUp.Api.Errors;
using BandUp.Application.Common;
using BandUp.Application.Features.Search;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace BandUp.Api.Endpoints.Search;

public sealed class SearchEndpoints : IEndpointGroup
{
    internal const string EndpointName = "Search_Query";
    internal const string RateLimitPolicy = "search";

    public string Prefix => "search";
    public bool RequiresDiagnostics => false;

    public void MapEndpoints(IEndpointRouteBuilder endpoints) =>
        endpoints.MapPost("", RetrieveAsync)
            .WithName(EndpointName)
            .RequireAuthorization()
            .RequireRateLimiting(RateLimitPolicy)
            .Produces<SearchResponse>()
            .ProducesProblem(400)
            .ProducesProblem(401)
            .ProducesProblem(415)
            .ProducesProblem(429)
            .ProducesProblem(503)
            .WithSummary("Search approved English-language lessons and reading passages.")
            .WithDescription("Send a natural-language English query within 1,024 UTF-16 code units and 220 model tokens including special tokens. TopK defaults to 5 and accepts 1 through 10.");

    private static async Task<IResult> RetrieveAsync(SearchRequest input, ISearchRetrieval search, HttpContext http, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        try
        {
            var result = await search.RetrieveAsync(input.Query ?? string.Empty, input.TopK ?? 5, ct);
            return result.Status switch
            {
                SearchRetrievalStatus.Completed => TypedResults.Ok(new SearchResponse(result.Hits.Select(ToItem).ToArray())),
                SearchRetrievalStatus.Unauthorized => TypedResults.Challenge(),
                SearchRetrievalStatus.Disabled or SearchRetrievalStatus.VersionUnavailable =>
                    Unavailable("SEARCH_UNAVAILABLE", "Search is temporarily unavailable.", http),
                _ => throw new InvalidOperationException("Unknown search retrieval status."),
            };
        }
        catch (InferenceInputLimitException error)
        {
            var message = error.Kind == InferenceInputLimit.Tokens
                ? $"Query must fit within {error.Limit} model tokens including special tokens."
                : $"Query must fit within {error.Limit} UTF-16 code units.";
            return InvalidInput("query", message, http);
        }
        catch (ArgumentException error) when (error.ParamName is "query" or "topK")
        {
            return error.ParamName == "topK"
                ? InvalidInput("topK", "TopK must be between 1 and 10.", http)
                : InvalidInput("query", "Enter a valid, non-empty search query.", http);
        }
        catch (InferenceCapacityExceededException)
        {
            return Unavailable("SEARCH_BUSY", "Search is busy. Try again later.", http);
        }
    }

    private static SearchItem ToItem(SearchHit hit)
    {
        var candidate = hit.Candidate;
        var chunk = candidate.Chunk;
        return new(JsonNamingPolicy.CamelCase.ConvertName(chunk.Source.Kind.ToString()), chunk.Source.Id,
            candidate.SourceRevision, chunk.Text, new(JsonNamingPolicy.CamelCase.ConvertName(chunk.Citation.Field.ToString()),
                chunk.Citation.ExampleId, chunk.Citation.Start, chunk.Citation.Length));
    }

    private static IResult InvalidInput(string field, string message, HttpContext http) =>
        Error.Validation(new Dictionary<string, string[]> { [field] = [message] }).ToProblem(http);

    private static IResult Unavailable(string code, string message, HttpContext http)
    {
        var problem = ProblemDetailsFactory.ForError(new Error(code, message, ErrorType.Unavailable), http);
        problem.Status = StatusCodes.Status503ServiceUnavailable;
        problem.Title = ErrorHttpMapper.TitleFor(StatusCodes.Status503ServiceUnavailable);
        return new ProblemResult(problem);
    }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record SearchRequest(string? Query, int? TopK);

    public sealed record SearchResponse(IReadOnlyList<SearchItem> Items);
    public sealed record SearchItem(string SourceKind, Guid SourceId, int? SourceRevision, string Text, CitationDto Citation);
    public sealed record CitationDto(string Field, Guid? ExampleId, int Start, int Length);
}

internal sealed class SearchRateLimitPolicy : IRateLimiterPolicy<string>
{
    public RateLimitPartition<string> GetPartition(HttpContext http) =>
        RateLimitPartition.GetFixedWindowLimiter(AccessTokenClaims.Read(http.User)?.UserId.ToString() ?? "anonymous",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 20, Window = TimeSpan.FromMinutes(1), QueueLimit = 0, AutoReplenishment = true,
            });

    public Func<OnRejectedContext, CancellationToken, ValueTask>? OnRejected => async (context, _) =>
    {
        var http = context.HttpContext;
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retry))
        {
            http.Response.Headers.RetryAfter = Math.Ceiling(retry.TotalSeconds).ToString(CultureInfo.InvariantCulture);
        }

        await new Error("SEARCH_RATE_LIMITED", "Too many search requests. Try again later.",
            ErrorType.TooManyRequests).ToProblem(http).ExecuteAsync(http);
    };
}

internal sealed class SearchOpenApiFilter : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        if (!context.ApiDescription.ActionDescriptor.EndpointMetadata.OfType<IEndpointNameMetadata>()
            .Any(endpoint => endpoint.EndpointName == SearchEndpoints.EndpointName))
        {
            return;
        }

        operation.Security ??= [];
        operation.Security.Add(new OpenApiSecurityRequirement
        {
            [new OpenApiSecuritySchemeReference(WritingOpenApiFilter.SessionScheme, context.Document)] = [],
        });
        operation.Parameters ??= [];
        operation.Parameters.Add(new OpenApiParameter
        {
            In = ParameterLocation.Header, Name = "X-Requested-With", Required = true,
            Description = "Send bandup with the authenticated session cookie.",
            Schema = new OpenApiSchema { Type = JsonSchemaType.String },
        });
    }
}
