using BandUp.Domain.Common;

namespace BandUp.Domain.Vocabulary;

public sealed class ParaphraseTrainerExercise : Entity
{
    public const int MaxIdempotencyKeyLength = 100;

    private ParaphraseTrainerExercise()
    {
    }

    internal ParaphraseTrainerExercise(
        Guid sessionId, Guid pairId, int position, bool initialReview, DateOnly? expectedDueDate)
    {
        SessionId = sessionId;
        ParaphrasePairId = pairId;
        Position = position;
        InitialReview = initialReview;
        ExpectedDueDate = expectedDueDate;
        CorrectOptionId = Guid.NewGuid();
        FirstDistractorId = Guid.NewGuid();
        SecondDistractorId = Guid.NewGuid();
    }

    public Guid SessionId { get; private set; }
    public Guid ParaphrasePairId { get; private set; }
    public int Position { get; private set; }
    public Guid CorrectOptionId { get; private set; }
    public Guid FirstDistractorId { get; private set; }
    public Guid SecondDistractorId { get; private set; }
    public bool InitialReview { get; private set; }
    public DateOnly? ExpectedDueDate { get; private set; }
    public Guid? SelectedOptionId { get; private set; }
    public string? IdempotencyKey { get; private set; }
    public DateTimeOffset? AnsweredAt { get; private set; }
    public DateOnly? NextDueDate { get; private set; }
    public int? LeitnerBoxAfter { get; private set; }
    public int? StreakCorrectAfter { get; private set; }

    public bool HasOption(Guid optionId) =>
        optionId == CorrectOptionId || optionId == FirstDistractorId || optionId == SecondDistractorId;

    public bool MatchesScheduledReview(DateOnly? dueDate, DateOnly today) =>
        ExpectedDueDate is { } expected && dueDate == expected && expected <= today;

    public void RecordAnswer(Guid optionId, string key, DateTimeOffset now, ReviewItem? appliedReview)
    {
        if (AnsweredAt.HasValue || !HasOption(optionId) ||
            string.IsNullOrWhiteSpace(key) || key.Length > MaxIdempotencyKeyLength)
        {
            throw new DomainException("The Trainer exercise cannot accept this answer.");
        }

        SelectedOptionId = optionId;
        IdempotencyKey = key;
        AnsweredAt = ParaphraseTrainerSession.DatabaseTime(now);
        NextDueDate = appliedReview?.DueDate;
        LeitnerBoxAfter = appliedReview?.LeitnerBox;
        StreakCorrectAfter = appliedReview?.StreakCorrect;
    }
}
