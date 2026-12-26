using System.Text.Json.Serialization;
using BandUp.Api.Endpoints.Dashboard;
using BandUp.Api.Errors;
using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Listening.Learner;

namespace BandUp.Api.Endpoints.Listening;

public sealed class ListeningAttemptEndpoints : IEndpointGroup
{
    public string Prefix => "listening";
    public bool RequiresDiagnostics => false;

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var attempts = endpoints.MapGroup("/attempts").RequireAuthorization()
            .WithMetadata(new PrivateLearnerResponse());

        attempts.MapPost("", PrepareAsync).WithName("Listening_PrepareAttempt")
            .Produces<ListeningAttemptStateDto>(201).Produces<ListeningAttemptStateDto>()
            .ProducesProblem(400).ProducesProblem(401).ProducesProblem(409).ProducesProblem(502);
        attempts.MapGet("", ListHistoryAsync).WithName("Listening_ListAttemptHistory")
            .Produces<PagedResult<ListeningAttemptHistoryItemDto>>()
            .ProducesProblem(400).ProducesProblem(401).ProducesProblem(502);
        attempts.MapGet("/{id:guid}", GetAsync).WithName("Listening_GetAttempt")
            .Produces<ListeningAttemptStateDto>()
            .ProducesProblem(401).ProducesProblem(404).ProducesProblem(409).ProducesProblem(502);
        attempts.MapPost("/{id:guid}/start", StartAsync).WithName("Listening_StartAttempt")
            .Produces<ListeningAttemptStateDto>()
            .ProducesProblem(400).ProducesProblem(401).ProducesProblem(404).ProducesProblem(409).ProducesProblem(502);
        attempts.MapPut("/{id:guid}/answers/{answerSlotId:guid}", SaveAsync).WithName("Listening_SaveAnswer")
            .Produces<ListeningAttemptStateDto>()
            .ProducesProblem(400).ProducesProblem(401).ProducesProblem(404).ProducesProblem(409).ProducesProblem(502);
        attempts.MapPost("/{id:guid}/submit", SubmitAsync).WithName("Listening_SubmitAttempt")
            .Produces<ListeningResultDto>()
            .ProducesProblem(400).ProducesProblem(401).ProducesProblem(404).ProducesProblem(409).ProducesProblem(502);
        attempts.MapGet("/{id:guid}/result", GetResultAsync).WithName("Listening_GetResult")
            .Produces<ListeningResultDto>()
            .ProducesProblem(401).ProducesProblem(404).ProducesProblem(409).ProducesProblem(502);
        attempts.MapGet("/{id:guid}/review", GetReviewAsync).WithName("Listening_GetReview")
            .Produces<ListeningReviewDto>()
            .ProducesProblem(401).ProducesProblem(404).ProducesProblem(409).ProducesProblem(502);
        ListeningAudioEndpoints.Map(attempts);
    }

    private static async Task<IResult> PrepareAsync(
        PrepareListeningAttemptRequest request, IDispatcher dispatcher, HttpContext http, CancellationToken ct)
    {
        var result = await dispatcher.SendAsync<PrepareListeningAttemptCommand, PrepareListeningAttemptResult>(
            new(request.RecordingVersionId), ct);
        if (result.IsFailure)
        {
            return result.ToProblem(http);
        }

        var state = result.Value.Attempt;
        return result.Value.Created
            ? TypedResults.Created($"/api/listening/attempts/{state.AttemptId}", state)
            : TypedResults.Ok(state);
    }

    private static async Task<IResult> GetAsync(Guid id, IDispatcher dispatcher, HttpContext http, CancellationToken ct)
    {
        var result = await dispatcher.QueryAsync<GetListeningAttemptQuery, ListeningAttemptStateDto>(new(id), ct);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : result.ToProblem(http);
    }

    private static async Task<IResult> ListHistoryAsync(IDispatcher dispatcher, HttpContext http, CancellationToken ct,
        int page = 1, int pageSize = PageRequest.DefaultPageSize, Guid? recordingVersionId = null)
    {
        var result = await dispatcher.QueryAsync<ListListeningAttemptHistoryQuery, PagedResult<ListeningAttemptHistoryItemDto>>(
            new(page, pageSize, recordingVersionId), ct);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : result.ToProblem(http);
    }

    private static async Task<IResult> StartAsync(Guid id, StartListeningAttemptRequest _,
        IDispatcher dispatcher, HttpContext http, CancellationToken ct)
    {
        var result = await dispatcher.SendAsync<StartListeningAttemptCommand, ListeningAttemptStateDto>(new(id), ct);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : result.ToProblem(http);
    }

    private static async Task<IResult> SaveAsync(Guid id, Guid answerSlotId, SaveListeningAnswerRequest request,
        IDispatcher dispatcher, HttpContext http, CancellationToken ct)
    {
        var result = await dispatcher.SendAsync<SaveListeningAnswerCommand, ListeningAttemptStateDto>(
            new(id, answerSlotId, request.SelectedOptionId, request.Text), ct);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : result.ToProblem(http);
    }

    private static async Task<IResult> SubmitAsync(Guid id, SubmitListeningAttemptRequest _,
        IDispatcher dispatcher, HttpContext http, CancellationToken ct)
    {
        var result = await dispatcher.SendAsync<SubmitListeningAttemptCommand, ListeningResultDto>(new(id), ct);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : result.ToProblem(http);
    }

    private static async Task<IResult> GetResultAsync(Guid id, IDispatcher dispatcher, HttpContext http, CancellationToken ct)
    {
        var result = await dispatcher.QueryAsync<GetListeningResultQuery, ListeningResultDto>(new(id), ct);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : result.ToProblem(http);
    }

    private static async Task<IResult> GetReviewAsync(Guid id, IDispatcher dispatcher, HttpContext http, CancellationToken ct)
    {
        var result = await dispatcher.QueryAsync<GetListeningReviewQuery, ListeningReviewDto>(new(id), ct);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : result.ToProblem(http);
    }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record PrepareListeningAttemptRequest(Guid RecordingVersionId);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record StartListeningAttemptRequest;

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record SubmitListeningAttemptRequest;

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record SaveListeningAnswerRequest(Guid? SelectedOptionId, string? Text);
}
