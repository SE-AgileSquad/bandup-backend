using BandUp.Api.Endpoints.Dashboard;
using BandUp.Api.Errors;
using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Exams.Mistakes;
using BandUp.Domain.Content;
using BandUp.Domain.Exams;
using Microsoft.AspNetCore.Mvc;

namespace BandUp.Api.Endpoints.Mistakes;

public sealed class MistakeEndpoints : IEndpointGroup
{
    public string Prefix => "me/mistakes";
    public bool RequiresDiagnostics => false;

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        RouteGroupBuilder mistakes = endpoints.MapGroup("").RequireAuthorization()
            .WithMetadata(new PrivateLearnerResponse()).ProducesProblem(StatusCodes.Status401Unauthorized);

        mistakes.MapGet("/", ListAsync).WithName("Mistakes_List").Produces<PagedResult<MistakeItem>>()
            .ProducesProblem(StatusCodes.Status400BadRequest);
        mistakes.MapGet("/{attemptId:guid}/{questionId:guid}", GetAsync).WithName("Mistakes_Get")
            .Produces<MistakeDetail>().ProducesProblem(StatusCodes.Status404NotFound);
        mistakes.MapPost("/{attemptId:guid}/{questionId:guid}/retry", RetryAsync).WithName("Mistakes_Retry")
            .Produces<MistakeRetryResult>().ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
    }

    private static async Task<IResult> ListAsync(
        IDispatcher dispatcher, HttpContext http, CancellationToken cancellationToken,
        QuestionType? questionType = null, ReadingErrorPattern? errorPattern = null,
        MistakePracticeStatus? practiceStatus = null, int page = 1, int pageSize = PageRequest.DefaultPageSize)
    {
        Result<PagedResult<MistakeItem>> result =
            await dispatcher.QueryAsync<ListMistakesQuery, PagedResult<MistakeItem>>(
                new(questionType, errorPattern, practiceStatus, page, pageSize), cancellationToken);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : result.ToProblem(http);
    }

    private static async Task<IResult> GetAsync(
        Guid attemptId, Guid questionId, IDispatcher dispatcher, HttpContext http, CancellationToken cancellationToken)
    {
        Result<MistakeDetail> result = await dispatcher.QueryAsync<GetMistakeQuery, MistakeDetail>(
            new(attemptId, questionId), cancellationToken);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : result.ToProblem(http);
    }

    private static async Task<IResult> RetryAsync(
        Guid attemptId, Guid questionId, RetryRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? key,
        IDispatcher dispatcher, HttpContext http, CancellationToken cancellationToken)
    {
        Result<MistakeRetryResult> result = await dispatcher.SendAsync<RetryMistakeCommand, MistakeRetryResult>(
            new(attemptId, questionId, request.SelectedAnswer ?? string.Empty, key ?? string.Empty), cancellationToken);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : result.ToProblem(http);
    }

    public sealed record RetryRequest(string? SelectedAnswer);
}
