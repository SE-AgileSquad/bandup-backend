using BandUp.Api.Errors;
using BandUp.Api.Endpoints.Dashboard;
using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Vocabulary;
using BandUp.Application.Features.Vocabulary.ListDueReviews;
using BandUp.Application.Features.Vocabulary.RecordVocabularyReview;
using BandUp.Application.Features.Vocabulary.SaveVocabCard;
using Microsoft.AspNetCore.Mvc;

namespace BandUp.Api.Endpoints.Vocabulary;

public sealed class VocabularyEndpoints : IEndpointGroup
{
    public string Prefix => "vocabulary";
    public bool RequiresDiagnostics => false;

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        RouteGroupBuilder vocabulary = endpoints.MapGroup("").RequireAuthorization()
            .WithMetadata(new PrivateLearnerResponse())
            .WithMetadata(new ProducesResponseTypeMetadata(StatusCodes.Status401Unauthorized, typeof(void), []));

        vocabulary.MapGet("/catalog", ListCatalogAsync)
            .WithName("Vocabulary_ListCatalog").Produces<PagedResult<CatalogVocabularyDto>>();
        vocabulary.MapGet("/summary", SummaryAsync).WithName("Vocabulary_GetSummary").Produces<VocabularySummaryDto>().ProducesProblem(400);

        vocabulary.MapGet("/recommendations", RecommendationsAsync)
            .WithName("Vocabulary_GetRecommendations")
            .WithSummary("Get agent-selected vocabulary cards to study next.")
            .Produces<VocabularyRecommendationsResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest);

        vocabulary.MapPost("/cards", SaveCardAsync)
            .WithName("Vocabulary_SaveCard").Produces<SavedVocabCardDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);

        vocabulary.MapGet("/reviews/due", ListDueAsync)
            .WithName("Vocabulary_ListDueReviews").Produces<PagedResult<DueVocabularyReviewDto>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        vocabulary.MapPost("/reviews/{reviewId:guid}/complete", CompleteReviewAsync)
            .WithName("Vocabulary_CompleteReview").Produces<VocabularyReviewDto>()
            .WithDescription("Optionally send one nonblank Idempotency-Key up to 100 characters. Reuse it with the same review, outcome and timezone to replay the original response without changing the schedule or weekly count. A different request with the same key returns 409. Without a key, each due completion records a new event.")
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        vocabulary.MapGet("/cards", ListCardsAsync)
            .WithName("Vocabulary_ListCards").Produces<PagedResult<VocabCardDto>>();

        vocabulary.MapDelete("/cards/{cardId:guid}", DeleteCardAsync)
            .WithName("Vocabulary_DeleteCard").Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status404NotFound)
            .WithDescription("Send {} as application/json with X-Requested-With: bandup for cookie sessions.");
    }

    private static async Task<IResult> ListCatalogAsync(int? page, int? pageSize, string? search,
        IDispatcher dispatcher, HttpContext http)
    {
        var query = new ListVocabularyCatalogQuery(new PageRequest(page ?? 1, pageSize ?? PageRequest.DefaultPageSize), search);
        var result = await dispatcher.QueryAsync<ListVocabularyCatalogQuery, PagedResult<CatalogVocabularyDto>>(query, http.RequestAborted);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : result.ToProblem(http);
    }

    private static async Task<IResult> SummaryAsync([FromQuery] string? timeZone, IDispatcher dispatcher, HttpContext http)
    {
        var zone = TimeZoneQueryParameter.Read(http.Request, timeZone);
        if (zone.IsFailure)
        {
            return zone.ToProblem(http);
        }
        var result = await dispatcher.QueryAsync<GetVocabularySummaryQuery, VocabularySummaryDto>(new(zone.Value), http.RequestAborted);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : result.ToProblem(http);
    }

    private static async Task<IResult> RecommendationsAsync(
        [FromQuery] string? timeZone, IDispatcher dispatcher, HttpContext http)
    {
        Result<VocabularyRecommendationsResponse> result = await dispatcher.QueryAsync<
            GetVocabularyRecommendationsQuery, VocabularyRecommendationsResponse>(
                new(timeZone), http.RequestAborted);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : result.ToProblem(http);
    }

    private static async Task<IResult> SaveCardAsync(
        SaveVocabCardInput input, [FromQuery] string? timeZone, IDispatcher dispatcher, HttpContext http)
    {
        Result<string?> zone = TimeZoneQueryParameter.Read(http.Request, timeZone);
        if (zone.IsFailure)
        {
            return zone.ToProblem(http);
        }
        Result<SavedVocabCardDto> result = await dispatcher.SendAsync<SaveVocabCardCommand, SavedVocabCardDto>(
            new(input.VocabularyId, input.SourceQuestionId, zone.Value), http.RequestAborted);
        return result.IsSuccess ? TypedResults.Created((string?)null, result.Value) : result.ToProblem(http);
    }

    private static async Task<IResult> ListCardsAsync(
        int? page, int? pageSize, IDispatcher dispatcher, HttpContext http)
    {
        ListVocabCardsQuery query = new(new PageRequest(page ?? 1, pageSize ?? PageRequest.DefaultPageSize));
        Result<PagedResult<VocabCardDto>> result = await dispatcher
            .QueryAsync<ListVocabCardsQuery, PagedResult<VocabCardDto>>(query, http.RequestAborted);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : result.ToProblem(http);
    }

    private static async Task<IResult> DeleteCardAsync(Guid cardId, IDispatcher dispatcher, HttpContext http)
    {
        Result<bool> result = await dispatcher.SendAsync<DeleteVocabCardCommand, bool>(
            new(cardId), http.RequestAborted);
        return result.IsSuccess ? TypedResults.NoContent() : result.ToProblem(http);
    }

    private static async Task<IResult> ListDueAsync(
        int? page, int? pageSize, [FromQuery] string? timeZone, IDispatcher dispatcher, HttpContext http)
    {
        Result<string?> zone = TimeZoneQueryParameter.Read(http.Request, timeZone);
        if (zone.IsFailure)
        {
            return zone.ToProblem(http);
        }
        ListDueReviewsQuery query = new(new PageRequest(page ?? 1, pageSize ?? PageRequest.DefaultPageSize), zone.Value);
        Result<PagedResult<DueVocabularyReviewDto>> result = await dispatcher
            .QueryAsync<ListDueReviewsQuery, PagedResult<DueVocabularyReviewDto>>(query, http.RequestAborted);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : result.ToProblem(http);
    }

    private static async Task<IResult> CompleteReviewAsync(
        Guid reviewId, ReviewOutcomeInput input, [FromQuery] string? timeZone,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey, IDispatcher dispatcher, HttpContext http)
    {
        if (http.Request.Headers.TryGetValue("Idempotency-Key", out var keys)
            && (keys.Count != 1 || string.IsNullOrWhiteSpace(keys[0]) || keys[0]!.Length > 100))
        {
            return Error.Validation(new Dictionary<string, string[]>
                { ["Idempotency-Key"] = ["Send one nonblank Idempotency-Key up to 100 characters, or omit the header."] }).ToProblem(http);
        }
        Result<string?> zone = TimeZoneQueryParameter.Read(http.Request, timeZone);
        if (zone.IsFailure)
        {
            return zone.ToProblem(http);
        }
        Result<VocabularyReviewDto> result = await dispatcher
            .SendAsync<RecordVocabularyReviewCommand, VocabularyReviewDto>(
                new RecordVocabularyReviewCommand(reviewId, input.IsCorrect, zone.Value, idempotencyKey), http.RequestAborted);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : result.ToProblem(http);
    }

    public sealed record SaveVocabCardInput(Guid VocabularyId, Guid? SourceQuestionId = null);
    public sealed record ReviewOutcomeInput(bool? IsCorrect);
}
