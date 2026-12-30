using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Learning;

namespace BandUp.Application.Features.Reading.GetPassage;

/// <summary>
/// Returns a published passage with its questions and, for each question, the lesson mapped to
/// its ID. The mapping belongs to the learning module, so it is read through
/// <see cref="ILessonQueries"/> rather than from that module's tables (ADR 0015).
/// </summary>
public sealed class GetPassageHandler(IReadingQueries readingQueries, ILessonQueries lessonQueries)
    : IQueryHandler<GetPassageQuery, PassageDto>
{
    public async Task<Result<PassageDto>> HandleAsync(
        GetPassageQuery query,
        CancellationToken cancellationToken)
    {
        PassageDto? passage = await readingQueries.GetPublishedPassageAsync(query.PassageId, cancellationToken);

        if (passage is null)
        {
            return Result<PassageDto>.Failure(Error.NotFound("The passage does not exist or is not available."));
        }

        return Result<PassageDto>.Success(await WithLessonLinksAsync(passage, lessonQueries, cancellationToken));
    }

    internal static async Task<PassageDto> WithLessonLinksAsync(PassageDto passage, ILessonQueries lessons,
        CancellationToken cancellationToken)
    {
        var lessonsByQuestion = await lessons.GetQuestionLessonIdsAsync(
            passage.Questions.Select(question => question.Id).ToArray(), cancellationToken);
        QuestionDto[] questions = [.. passage.Questions.Select(question => question with
        { RelatedLessonId = lessonsByQuestion.GetValueOrDefault(question.Id) is var id && id != Guid.Empty ? id : null })];

        return passage with { Questions = questions };
    }
}
