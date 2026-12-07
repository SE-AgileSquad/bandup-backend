using BandUp.Api.Endpoints.Media;
using BandUp.Application.Features.Media.Admin;
using BandUp.Api.Endpoints.Dashboard;
using BandUp.Api.Errors;
using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Learning;
using BandUp.Application.Features.Learning.CompleteLesson;
using BandUp.Application.Features.Learning.GetLesson;
using BandUp.Application.Features.Learning.ListLessons;
using BandUp.Domain.Content;

namespace BandUp.Api.Endpoints.Lessons;

/// <summary>
/// Published lessons for signed-in learners, optionally narrowed to one question type.
/// </summary>
public sealed class LessonEndpoints : IEndpointGroup
{
    public string Prefix => "lessons";

    public bool RequiresDiagnostics => false;

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapLearnerPhoto("/{lessonId:guid}/photo", PhotoOwner.Lesson, "Lessons_GetPhoto");

        endpoints.MapGet("/", ListLessonsAsync)
            .WithName("Lessons_List")
            .WithMetadata(new PrivateLearnerResponse())
            .RequireAuthorization()
            .Produces<PagedResult<LessonSummaryDto>>()
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        endpoints.MapGet("/{lessonId:guid}", GetLessonAsync)
            .WithName("Lessons_Get")
            .WithSummary("Read a published lesson and your completion status.")
            .WithMetadata(new PrivateLearnerResponse())
            .RequireAuthorization()
            .Produces<LessonDto>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        endpoints.MapPut("/{lessonId:guid}/completion", CompleteLessonAsync)
            .WithName("Lessons_Complete")
            .WithSummary("Mark a published lesson complete.")
            .WithDescription("Send {} as application/json with X-Requested-With: bandup. Repeat requests return the original completion timestamp.")
            .WithMetadata(new PrivateLearnerResponse())
            .RequireAuthorization()
            .Produces<LessonCompletionDto>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status500InternalServerError);
    }

    private static async Task<IResult> ListLessonsAsync(
        IDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken,
        QuestionType? questionType = null,
        int page = 1,
        int pageSize = PageRequest.DefaultPageSize)
    {
        Result<PagedResult<LessonSummaryDto>> result =
            await dispatcher.QueryAsync<ListLessonsQuery, PagedResult<LessonSummaryDto>>(
                new ListLessonsQuery(questionType, page, pageSize),
                cancellationToken);

        return result.IsSuccess
            ? TypedResults.Ok(result.Value)
            : result.ToProblem(httpContext);
    }

    private static async Task<IResult> GetLessonAsync(
        Guid lessonId,
        IDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        Result<LessonDto> result = await dispatcher.QueryAsync<GetLessonQuery, LessonDto>(
            new GetLessonQuery(lessonId),
            cancellationToken);

        return result.IsSuccess
            ? TypedResults.Ok(result.Value)
            : result.ToProblem(httpContext);
    }

    private static async Task<IResult> CompleteLessonAsync(
        Guid lessonId,
        IDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        Result<LessonCompletionDto> result = await dispatcher.SendAsync<CompleteLessonCommand, LessonCompletionDto>(
            new CompleteLessonCommand(lessonId), cancellationToken);

        return result.IsSuccess
            ? TypedResults.Ok(result.Value)
            : result.ToProblem(httpContext);
    }
}
