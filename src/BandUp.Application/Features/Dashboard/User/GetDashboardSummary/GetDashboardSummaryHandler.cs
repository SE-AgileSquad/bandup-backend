using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Exams;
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
    DashboardFeatures features) : IQueryHandler<GetDashboardSummaryQuery, DashboardSummaryDto>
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
        VocabularyDashboardActivityDto cards = await vocabulary.GetDashboardActivityAsync(
            userId, query.Calendar.Context.Today, now, cancellationToken);
        bool hasWriting = await writing.HasSubmissionsAsync(userId, now, cancellationToken);
        bool hasProgress = await lessons.HasRecordedProgressAsync(userId, now, cancellationToken);
        bool hasActivity = exams.HasStartedAttempts || cards.HasCards || hasWriting || hasProgress;

        List<DashboardNextActionDto> actions = [];
        if (exams.ResumeAttempt is { } running)
        {
            actions.Add(new(DashboardActionKind.ResumeReading, running.PassageTitle, running.AttemptId));
        }
        if (cards.HasDueReviews)
        {
            actions.Add(new(DashboardActionKind.ReviewVocabulary, "Review due vocabulary"));
        }
        if (exams.LatestResultWithMistakes is { } result)
        {
            actions.Add(new(DashboardActionKind.ReviewReadingResult, result.PassageTitle, result.AttemptId));
        }
        if (actions.Count < DashboardMetricRules.NextActionLimit)
        {
            PagedResult<LessonSummaryDto> page = await lessons.ListPublishedLessonsAsync(
                null, new PageRequest(1, 1), cancellationToken);
            if (page.Items.FirstOrDefault() is { } lesson)
            {
                actions.Add(new(DashboardActionKind.StartLesson, lesson.Title, lesson.Id));
            }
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
            hasActivity ? DashboardExperienceState.Active : DashboardExperienceState.NewLearner,
            new(false, false, false, false, features.WritingSubmissionEnabled),
            actions));
    }

    private static Result<DashboardSummaryDto> Unauthorized() =>
        Result<DashboardSummaryDto>.Failure(Error.Unauthorized("Sign in to access this resource."));
}
