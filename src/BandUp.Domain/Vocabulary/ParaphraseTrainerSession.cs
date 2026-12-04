using BandUp.Domain.Common;

namespace BandUp.Domain.Vocabulary;

public enum ParaphraseTrainerMode { DueReviews, ReadingMistakes, GeneralPractice, LessonPractice }

public sealed class ParaphraseTrainerSession : Entity
{
    public const int MaxExercises = 5;
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);

    private readonly List<ParaphraseTrainerExercise> _exercises = [];

    private ParaphraseTrainerSession()
    {
    }

    public Guid UserId { get; private set; }
    public Guid? AttemptId { get; private set; }
    public Guid? LessonId { get; private set; }
    public ParaphraseTrainerMode Mode { get; private set; }
    public string TimeZone { get; private set; } = null!;
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }
    public IReadOnlyList<ParaphraseTrainerExercise> Exercises => _exercises.AsReadOnly();

    public static ParaphraseTrainerSession Create(
        Guid userId, Guid? attemptId, ParaphraseTrainerMode mode, string timeZone, DateTimeOffset now,
        Guid? lessonId = null)
    {
        if (userId == Guid.Empty || attemptId == Guid.Empty || lessonId == Guid.Empty || !Enum.IsDefined(mode) ||
            (mode == ParaphraseTrainerMode.ReadingMistakes) != attemptId.HasValue ||
            (mode == ParaphraseTrainerMode.LessonPractice) != lessonId.HasValue)
        {
            throw new DomainException("The Trainer session has invalid ownership or mode.");
        }

        DateTimeOffset created = DatabaseTime(now);
        return new ParaphraseTrainerSession
        {
            UserId = userId,
            AttemptId = attemptId,
            LessonId = lessonId,
            Mode = mode,
            TimeZone = timeZone,
            CreatedAt = created,
            ExpiresAt = created + Lifetime,
        };
    }

    public void AddExercise(Guid pairId, bool initialReview, DateOnly? expectedDueDate)
    {
        if (pairId == Guid.Empty || _exercises.Count >= MaxExercises ||
            _exercises.Any(exercise => exercise.ParaphrasePairId == pairId) ||
            (Mode == ParaphraseTrainerMode.DueReviews) != expectedDueDate.HasValue ||
            (initialReview && expectedDueDate.HasValue))
        {
            throw new DomainException("The Trainer exercise is invalid or duplicates another exercise in this session.");
        }

        _exercises.Add(new(Id, pairId, _exercises.Count + 1, initialReview, expectedDueDate));
    }

    public bool IsExpired(DateTimeOffset now) => now >= ExpiresAt;

    internal static DateTimeOffset DatabaseTime(DateTimeOffset time)
    {
        DateTimeOffset utc = time.ToUniversalTime();
        return utc.AddTicks(-(utc.Ticks % 10));
    }
}
