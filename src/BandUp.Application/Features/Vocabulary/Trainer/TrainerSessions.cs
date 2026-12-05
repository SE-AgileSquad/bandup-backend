using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Exams;
using BandUp.Application.Features.Learning;
using BandUp.Domain.Exams;
using BandUp.Domain.Vocabulary;
using FluentValidation;

namespace BandUp.Application.Features.Vocabulary.Trainer;

public sealed record StartTrainerSessionCommand(
    ParaphraseTrainerMode? Mode, Guid? AttemptId, string? TimeZone, Guid? LessonId = null)
    : ICommand<TrainerSessionDto>;
public sealed record GetTrainerSessionQuery(Guid SessionId) : IQuery<TrainerSessionDto>;

public sealed class StartTrainerSessionValidator : AbstractValidator<StartTrainerSessionCommand>
{
    public StartTrainerSessionValidator()
    {
        RuleFor(command => command.Mode).NotNull().IsInEnum().OverridePropertyName("mode");
        RuleFor(command => command.AttemptId)
            .Must((command, id) => command.Mode == ParaphraseTrainerMode.ReadingMistakes
                ? id.HasValue && id != Guid.Empty : id is null)
            .WithMessage("Supply an attempt ID only in ReadingMistakes mode.").OverridePropertyName("attemptId");
        RuleFor(command => command.LessonId)
            .Must((command, id) => command.Mode == ParaphraseTrainerMode.LessonPractice
                ? id.HasValue && id != Guid.Empty : id is null)
            .WithMessage("Supply a lesson ID only in LessonPractice mode.").OverridePropertyName("lessonId");
    }
}

public sealed class StartTrainerSessionHandler(
    ICurrentUser currentUser, IParaphraseTrainerStore store, IAnswerKeyQueries answerKeys, ILessonQueries lessons,
    TimeProvider clock) : ICommandHandler<StartTrainerSessionCommand, TrainerSessionDto>
{
    public async Task<Result<TrainerSessionDto>> HandleAsync(StartTrainerSessionCommand command, CancellationToken ct)
    {
        if (!currentUser.IsAuthenticated || currentUser.UserId is not { } owner || owner == Guid.Empty)
        {
            return Result<TrainerSessionDto>.Failure(TrainerErrors.Unauthorized());
        }

        Result<TimeZoneInfo> requestedZone = LearnerTimeZone.Resolve(command.TimeZone);
        if (requestedZone.IsFailure)
        {
            return Result<TrainerSessionDto>.Failure(requestedZone.Error!);
        }

        ParaphraseTrainerMode mode = command.Mode!.Value;
        DateTimeOffset now = clock.GetUtcNow();
        string timeZone = command.TimeZone ?? "UTC";
        IReadOnlyList<TrainerCandidate> candidates;
        if (mode == ParaphraseTrainerMode.ReadingMistakes)
        {
            Attempt? attempt = await store.FindGradedAttemptAsync(owner, command.AttemptId!.Value, ct);
            if (attempt is null)
            {
                return Result<TrainerSessionDto>.Failure(Error.NotFound("The graded Reading attempt was not found."));
            }

            candidates = await SelectMistakesAsync(attempt, now, ct);
        }
        else if (mode == ParaphraseTrainerMode.LessonPractice)
        {
            var lessonCandidates = await store.SelectLessonAsync(owner, command.LessonId!.Value, ct);
            if (lessonCandidates is null)
            {
                return Result<TrainerSessionDto>.Failure(Error.NotFound("The lesson does not exist or is not available."));
            }

            candidates = lessonCandidates;
        }
        else
        {
            candidates = mode == ParaphraseTrainerMode.DueReviews
                ? await store.SelectDueAsync(owner, ParaphraseReviewCalendar.DateAt(now), ct)
                : await store.SelectGeneralAsync(owner, ct);
        }

        if (candidates.Count == 0)
        {
            return Empty(mode, command.AttemptId, timeZone, command.LessonId);
        }

        var session = ParaphraseTrainerSession.Create(owner, command.AttemptId, mode, timeZone, now, command.LessonId);
        foreach (TrainerCandidate candidate in candidates)
        {
            session.AddExercise(candidate.PairId, initialReview: candidate.ReviewDueDate is null,
                expectedDueDate: mode == ParaphraseTrainerMode.DueReviews ? candidate.ReviewDueDate : null);
        }

        TrainerSessionDto view = await TrainerSessionView.ReadAsync(store, session, clock, ct);
        if (view.Progress.Available == 0)
        {
            return Empty(mode, command.AttemptId, timeZone, command.LessonId);
        }

        store.AddSession(session);
        return Result<TrainerSessionDto>.Success(view);
    }

    private static Result<TrainerSessionDto> Empty(
        ParaphraseTrainerMode mode, Guid? attemptId, string timeZone, Guid? lessonId) =>
        Result<TrainerSessionDto>.Success(new(null, mode, attemptId, timeZone,
            null, null, TrainerSessionStatus.Empty, [], new(0, 0, 0, 0, 0)) { LessonId = lessonId });

    private async Task<IReadOnlyList<TrainerCandidate>> SelectMistakesAsync(
        Attempt attempt, DateTimeOffset now, CancellationToken ct)
    {
        var answers = attempt.Answers.ToDictionary(answer => answer.QuestionId);
        IReadOnlyList<QuestionReview> review = await answerKeys.GetReviewAsync(attempt.PassageId, ct);
        QuestionReview[] mistakes = [.. review.Where(question =>
            !answers.TryGetValue(question.QuestionId, out AttemptAnswer? answer) || answer.IsCorrect == false)];
        if (mistakes.Length == 0)
        {
            return [];
        }

        IReadOnlyList<LessonDashboardMappingDto> mappings = await lessons.GetQuestionRecommendationMappingsAsync(
            attempt.UserId, now, [.. mistakes.Select(question => question.QuestionId)], ct);
        Guid[] lessonIds = [.. mistakes.Select(question =>
        {
            ReadingErrorPattern? pattern = ReadingErrorClassifier.Classify(question.Type, question.CorrectAnswer,
                answers.GetValueOrDefault(question.QuestionId)?.SelectedAnswer, false);
            return LessonRecommendationPolicy.ForMistake(question.Type, pattern, attempt.SubmittedAt!.Value, mappings, question.QuestionId)
                .RelatedLessonId;
        }).Where(id => id.HasValue).Select(id => id.GetValueOrDefault()).Distinct()];
        return await store.SelectContextualAsync(attempt.UserId, [.. mistakes.Select(question => question.QuestionId)], lessonIds, ct);
    }
}

public sealed class GetTrainerSessionHandler(ICurrentUser currentUser, IParaphraseTrainerStore store, TimeProvider clock)
    : IQueryHandler<GetTrainerSessionQuery, TrainerSessionDto>
{
    public async Task<Result<TrainerSessionDto>> HandleAsync(GetTrainerSessionQuery query, CancellationToken ct)
    {
        if (!currentUser.IsAuthenticated || currentUser.UserId is not { } owner || owner == Guid.Empty)
        {
            return Result<TrainerSessionDto>.Failure(TrainerErrors.Unauthorized());
        }

        DateTimeOffset now = clock.GetUtcNow();
        var snapshot = await store.RecoverSessionAsync(owner, query.SessionId, ct);
        return snapshot is { } recovered
            ? Result<TrainerSessionDto>.Success(TrainerSessionView.From(recovered.Session, recovered.Content, now))
            : Result<TrainerSessionDto>.Failure(TrainerErrors.SessionNotFound());
    }
}
