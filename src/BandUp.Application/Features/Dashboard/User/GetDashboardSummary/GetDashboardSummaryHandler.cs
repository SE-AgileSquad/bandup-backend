using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Exams;
using BandUp.Application.Features.Exams.Mistakes;
using BandUp.Application.Features.Identity;
using BandUp.Application.Features.Learning;
using BandUp.Application.Features.Reading;
using BandUp.Application.Features.Vocabulary;
using BandUp.Application.Features.Writing;
using UserEntity = BandUp.Domain.Identity.User;

namespace BandUp.Application.Features.Dashboard.User.GetDashboardSummary;

public sealed class GetDashboardSummaryHandler(
    ICurrentUser currentUser,
    IUserRepository users,
    ICreditService credits,
    IAttemptQueries attempts,
    ILessonQueries lessons,
    IReadingQueries reading,
    IVocabularyStore vocabulary,
    IWritingSubmissionQueries writing,
    DashboardFeatures features,
    IVocabularyDashboardQueries? vocabularyReviews = null,
    IMistakeStore? mistakes = null) : IQueryHandler<GetDashboardSummaryQuery, DashboardSummaryDto>
{
    public async Task<Result<DashboardSummaryDto>> HandleAsync(
        GetDashboardSummaryQuery query, CancellationToken cancellationToken)
    {
        if (!currentUser.IsAuthenticated || currentUser.UserId is not { } userId || userId == Guid.Empty)
        {
            return Unauthorized();
        }

        UserEntity? user = await users.GetByIdAsync(userId, cancellationToken);
        if (user is null || !user.IsActive)
        {
            return Unauthorized();
        }

        int balance = await credits.GetBalanceAsync(userId, cancellationToken)
            ?? throw new InvalidOperationException("An active dashboard learner is missing a credit account.");
        DateTimeOffset now = query.Calendar.Context.GeneratedAt;
        AttemptDashboardSummaryDto exams = await attempts.GetDashboardSummaryAsync(userId, now, cancellationToken);
        VocabularyDashboardActivityDto reviews = await vocabulary.GetDashboardActivityAsync(
            userId, query.Calendar.Context.Today, now, cancellationToken);
        int dueParaphrases = vocabularyReviews is null ? 0 :
            await vocabularyReviews.CountDueParaphrasesAsync(userId, now, cancellationToken);
        int mistakesNeedingPractice = mistakes is null ? 0 :
            await mistakes.CountNeedingPracticeAsync(userId, cancellationToken);
        bool hasWriting = await writing.HasSubmissionsAsync(userId, now, cancellationToken);
        LessonDashboardProgressDto progress = await lessons.GetDashboardProgressAsync(
            userId, now, [.. exams.QuestionTypePerformance.Select(type => type.QuestionType)], cancellationToken);
        DashboardSuggestedLessonDto? suggestedLesson = null;
        if (LessonRecommendationPolicy.ForDashboard(exams, progress) is { } decision)
        {
            bool isStarter = decision.Recommendation.ReasonCode == LessonRecommendationReason.StarterFallback;
            suggestedLesson = new(decision.Recommendation.LessonId, decision.Title,
                isStarter ? DashboardLessonReason.Starter : DashboardLessonReason.ReadingMistakes,
                isStarter ? null : decision.Recommendation.QuestionType)
            {
                Recommendation = decision.Recommendation,
            };
        }
        bool hasActivity = exams.HasStartedAttempts || reviews.HasActivity || dueParaphrases > 0
            || hasWriting || progress.CompletedLessons > 0;

        List<DashboardNextActionDto> actions = [];
        if (exams.ResumeAttempt is { } running)
        {
            actions.Add(new(DashboardActionKind.ResumeReading, running.PassageTitle, running.AttemptId));
        }
        if (dueParaphrases > 0)
        {
            actions.Add(new(DashboardActionKind.ReviewParaphrases, "Review due paraphrases"));
        }
        if (reviews.HasDueReviews)
        {
            actions.Add(new(DashboardActionKind.ReviewVocabulary, "Review due vocabulary"));
        }
        if (actions.Count < DashboardMetricRules.NextActionLimit && exams.LatestResultWithMistakes is { } result)
        {
            actions.Add(new(DashboardActionKind.ReviewReadingResult, result.PassageTitle, result.AttemptId));
        }
        if (actions.Count < DashboardMetricRules.NextActionLimit && mistakesNeedingPractice > 0)
        {
            actions.Add(new(DashboardActionKind.PracticeMistakes, "Practice Reading mistakes"));
        }
        if (actions.Count < DashboardMetricRules.NextActionLimit && suggestedLesson is not null)
        {
            actions.Add(new(DashboardActionKind.StartLesson, suggestedLesson.Title, suggestedLesson.LessonId)
            {
                Recommendation = suggestedLesson.Recommendation,
            });
        }
        if (actions.Count < DashboardMetricRules.NextActionLimit &&
            await reading.FindRecommendedPassageAsync(now, cancellationToken) is { } passage)
        {
            actions.Add(new(DashboardActionKind.StartReading, passage.Title, passage.Id));
        }

        return Result<DashboardSummaryDto>.Success(new(
            query.Calendar.Context,
            new(user.Id, user.DisplayName),
            new(balance),
            exams.CompletedAttempts,
            progress.CompletedLessons,
            hasActivity ? DashboardExperienceState.Active : DashboardExperienceState.NewLearner,
            new(true, vocabularyReviews?.HasReviewHistory == true, features.StudyTimeTrackingEnabled,
                vocabularyReviews is not null, features.WritingSubmissionEnabled)
            {
                ReviewSummary = vocabularyReviews is not null,
            },
            actions,
            suggestedLesson)
        {
            MistakesNeedingPracticeCount = mistakesNeedingPractice,
        });
    }

    private static Result<DashboardSummaryDto> Unauthorized() =>
        Result<DashboardSummaryDto>.Failure(Error.Unauthorized("Sign in to access this resource."));
}
