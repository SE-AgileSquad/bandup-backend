using BandUp.Api.Endpoints.Dashboard;
using BandUp.Api.Errors;
using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Vocabulary.Trainer;
using BandUp.Domain.Vocabulary;
using Microsoft.AspNetCore.Mvc;

namespace BandUp.Api.Endpoints.Trainer;

public sealed class ParaphraseTrainerEndpoints : IEndpointGroup
{
    private const string SessionsPath = "/api/me/paraphrase-trainer/sessions";
    public string Prefix => "me/paraphrase-trainer";
    public bool RequiresDiagnostics => false;

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        RouteGroupBuilder sessions = endpoints.MapGroup("/sessions").RequireAuthorization()
            .WithMetadata(new PrivateLearnerResponse()).ProducesProblem(StatusCodes.Status401Unauthorized);
        sessions.MapPost("", StartAsync).WithName("ParaphraseTrainer_Start")
            .Produces<TrainerSessionDto>(StatusCodes.Status201Created).Produces<TrainerSessionDto>()
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status404NotFound);
        sessions.MapGet("/{sessionId:guid}", GetAsync).WithName("ParaphraseTrainer_Get").Produces<TrainerSessionDto>()
            .ProducesProblem(StatusCodes.Status404NotFound);
        sessions.MapPost("/{sessionId:guid}/answers", AnswerAsync).WithName("ParaphraseTrainer_Answer")
            .Produces<SubmitTrainerAnswerDto>().ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
    }

    private static async Task<IResult> StartAsync(
        StartRequest request, IDispatcher dispatcher, HttpContext http, CancellationToken ct)
    {
        Result<TrainerSessionDto> result = await dispatcher.SendAsync<StartTrainerSessionCommand, TrainerSessionDto>(
            new(request.Mode, request.AttemptId, request.TimeZone, request.LessonId), ct);
        if (result.IsFailure)
        {
            return result.ToProblem(http);
        }

        return result.Value.Id is { } id
            ? TypedResults.Created($"{SessionsPath}/{id}", result.Value)
            : TypedResults.Ok(result.Value);
    }

    private static async Task<IResult> GetAsync(Guid sessionId, IDispatcher dispatcher, HttpContext http, CancellationToken ct)
    {
        Result<TrainerSessionDto> result = await dispatcher.QueryAsync<GetTrainerSessionQuery, TrainerSessionDto>(
            new(sessionId), ct);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : result.ToProblem(http);
    }

    private static async Task<IResult> AnswerAsync(
        Guid sessionId, AnswerRequest request, [FromHeader(Name = "Idempotency-Key")] string? key,
        IDispatcher dispatcher, HttpContext http, CancellationToken ct)
    {
        Result<SubmitTrainerAnswerDto> result = await dispatcher.SendAsync<SubmitTrainerAnswerCommand, SubmitTrainerAnswerDto>(
            new(sessionId, request.ExerciseId, request.OptionId, key ?? string.Empty), ct);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : result.ToProblem(http);
    }

    public sealed record StartRequest(
        ParaphraseTrainerMode? Mode, Guid? AttemptId, string? TimeZone, Guid? LessonId = null);
    public sealed record AnswerRequest(Guid ExerciseId, Guid OptionId);
}
