using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Content.Admin.DeletePassage;
using BandUp.Application.Features.Content.Admin.PublishPassage;
using BandUp.Application.Features.Learning.Admin.ArchiveLesson;
using BandUp.Application.Features.Learning.Admin.CreateLessonExample;
using BandUp.Application.Features.Learning.Admin.DeleteLesson;
using BandUp.Application.Features.Learning.Admin.DeleteLessonExample;
using BandUp.Application.Features.Learning.Admin.EditLesson;
using BandUp.Application.Features.Learning.Admin.EditLessonExample;
using BandUp.Application.Features.Learning.Admin.PublishLesson;
using BandUp.Application.Features.Learning.Admin.ReorderLessonExamples;

namespace BandUp.Application.Features.Search;

/// <summary>Records source signals inside the command transaction after a successful handler result.</summary>
internal sealed class SearchMutationBehavior<TRequest, TResponse>(ISearchMutationNotifier? notifier = null)
    : IPipelineBehavior<TRequest, TResponse>, ICommandOnlyPipelineBehavior
{
    public async Task<Result<TResponse>> HandleAsync(TRequest request, CancellationToken cancellationToken,
        RequestHandlerDelegate<TResponse> next)
    {
        var result = await next();
        if (result.IsSuccess && notifier is not null && SourceOf(request) is { } source)
        {
            notifier.Schedule(source);
        }
        return result;
    }

    private static SearchSourceKey? SourceOf(TRequest request) => request switch
    {
        PublishPassageCommand command => new(SearchSourceKind.ReadingPassage, command.PassageId),
        DeletePassageCommand command => new(SearchSourceKind.ReadingPassage, command.PassageId),
        PublishLessonCommand command => Lesson(command.LessonId),
        ArchiveLessonCommand command => Lesson(command.LessonId),
        DeleteLessonCommand command => Lesson(command.LessonId),
        EditLessonCommand command => Lesson(command.LessonId),
        CreateLessonExampleCommand command => Lesson(command.LessonId),
        EditLessonExampleCommand command => Lesson(command.LessonId),
        DeleteLessonExampleCommand command => Lesson(command.LessonId),
        ReorderLessonExamplesCommand command => Lesson(command.LessonId),
        _ => null
    };

    private static SearchSourceKey Lesson(Guid id) => new(SearchSourceKind.Lesson, id);
}
