using BandUp.Domain.Common;

namespace BandUp.Domain.Exams;

public sealed class MistakeRetry : Entity
{
    public const int MaxIdempotencyKeyLength = 100;

    private MistakeRetry()
    {
    }

    public Guid AttemptId { get; private set; }
    public Guid QuestionId { get; private set; }
    public string SelectedAnswer { get; private set; } = null!;
    public bool IsCorrect { get; private set; }
    public DateTimeOffset RetriedAt { get; private set; }
    public string IdempotencyKey { get; private set; } = null!;

    public static MistakeRetry Grade(
        Guid attemptId, ScoringKey key, string selectedAnswer, string idempotencyKey, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (attemptId == Guid.Empty || key.QuestionId == Guid.Empty ||
            string.IsNullOrWhiteSpace(selectedAnswer) || selectedAnswer.Length > Attempt.MaxAnswerLength ||
            selectedAnswer.Contains('\0') ||
            string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > MaxIdempotencyKeyLength)
        {
            throw new DomainException("A mistake retry requires valid identifiers, an answer and an idempotency key.");
        }

        DateTimeOffset utc = now.ToUniversalTime();
        return new MistakeRetry
        {
            AttemptId = attemptId,
            QuestionId = key.QuestionId,
            SelectedAnswer = selectedAnswer,
            IsCorrect = AnswerMatcher.IsCorrect(selectedAnswer, key),
            RetriedAt = utc.AddTicks(-(utc.Ticks % 10)),
            IdempotencyKey = idempotencyKey,
        };
    }

    public bool MatchesAnswer(string answer) => string.Equals(SelectedAnswer, answer, StringComparison.Ordinal);
}
