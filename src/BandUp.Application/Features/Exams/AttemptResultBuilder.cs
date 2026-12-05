using BandUp.Application.Features.Learning;
using BandUp.Domain.Content;
using BandUp.Domain.Exams;

namespace BandUp.Application.Features.Exams;

/// <summary>
/// Builds the result for submit, retries and later reads using the attempt's stored scores and
/// the same immutable passage version. Lesson mappings and approved paraphrases are read live.
/// </summary>
internal sealed class AttemptResultBuilder(
    IAnswerKeyQueries answerKeyQueries,
    ILessonQueries lessonQueries,
    IAttemptQueries attemptQueries,
    TimeProvider clock)
{
    public async Task<AttemptResultDto> BuildAsync(Attempt attempt, CancellationToken cancellationToken)
    {
        IReadOnlyList<QuestionReview> review =
            await answerKeyQueries.GetReviewAsync(attempt.PassageId, cancellationToken);

        Guid[] questionIds = [.. review.Select(item => item.QuestionId)];

        IReadOnlyDictionary<Guid, IReadOnlyList<ParaphrasePairDto>> paraphrases =
            await attemptQueries.GetApprovedParaphrasePairsAsync(questionIds, cancellationToken);

        AttemptResultPassage passage =
            await attemptQueries.GetResultPassageAsync(attempt.PassageId, cancellationToken);

        AttemptResultDto result = AttemptResultDto.From(attempt, passage, review, paraphrases);
        var vocabulary = await attemptQueries.GetQuestionVocabularyAsync(attempt.UserId, questionIds, cancellationToken);
        result = result with { Questions = [.. result.Questions.Select(question => question with
        { Vocabulary = vocabulary is not null && vocabulary.TryGetValue(question.QuestionId, out var words) ? words : [] })] };
        var directLessons = await lessonQueries.GetQuestionLessonIdsAsync(questionIds, cancellationToken);
        result = result with { Questions = [.. result.Questions.Select(question => question with
        { RelatedLessonId = directLessons.GetValueOrDefault(question.QuestionId) is var id && id != Guid.Empty ? id : null })] };
        QuestionType[] mistakeTypes = [.. result.Questions.Where(question => !question.IsCorrect)
            .Select(question => question.Type).Distinct()];
        if (mistakeTypes.Length == 0)
        {
            return result;
        }

        IReadOnlyList<LessonDashboardMappingDto> mappings = await lessonQueries.GetQuestionRecommendationMappingsAsync(
            attempt.UserId, clock.GetUtcNow(), questionIds, cancellationToken);
        return result with
        {
            Questions = [.. result.Questions.Select(question =>
            {
                if (question.IsCorrect)
                {
                    return question;
                }

                var (lessonId, recommendation) = LessonRecommendationPolicy.ForMistake(
                    question.Type, question.ErrorPattern, result.SubmittedAt, mappings, question.QuestionId);
                return question with { RelatedLessonId = lessonId, Recommendation = recommendation };
            })],
        };
    }
}
