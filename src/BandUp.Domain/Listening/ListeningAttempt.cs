using BandUp.Domain.Common;

namespace BandUp.Domain.Listening;

/// <summary>A learner's sitting of one immutable Listening recording version.</summary>
public sealed class ListeningAttempt : Entity
{
    public const int QuestionsPerPart = 10;
    public const int MaxAnswerLength = 500;
    public const int MaxAudioDurationMs = 15 * 60 * 1000;

    private readonly List<ListeningAttemptAnswer> _answers = [];

    private ListeningAttempt() { }

    public Guid UserId { get; private set; }
    public Guid RecordingId { get; private set; }
    public Guid RecordingVersionId { get; private set; }
    public string Title { get; private set; } = null!;
    public int Part { get; private set; }
    public Guid AudioAssetId { get; private set; }
    public int DurationMs { get; private set; }
    public DateTimeOffset PreparedAt { get; private set; }
    public DateTimeOffset? StartedAt { get; private set; }
    public DateTimeOffset? DeadlineAt { get; private set; }
    public ListeningAttemptStatus Status { get; private set; } = ListeningAttemptStatus.Ready;
    public IReadOnlyList<ListeningAttemptAnswer> Answers => _answers.AsReadOnly();

    public static ListeningAttempt Prepare(
        Guid userId, Guid recordingId, Guid recordingVersionId, string title, int part,
        Guid audioAssetId, int durationMs, DateTimeOffset now)
    {
        if (userId == Guid.Empty || recordingId == Guid.Empty || recordingVersionId == Guid.Empty || audioAssetId == Guid.Empty)
        {
            throw new DomainException("A Listening attempt requires an owner, recording version and audio asset.");
        }

        if (string.IsNullOrWhiteSpace(title) || part is < 1 or > 4 || durationMs is <= 0 or > MaxAudioDurationMs)
        {
            throw new DomainException("A Listening attempt requires valid published recording metadata.");
        }

        return new ListeningAttempt
        {
            UserId = userId,
            RecordingId = recordingId,
            RecordingVersionId = recordingVersionId,
            Title = title,
            Part = part,
            AudioAssetId = audioAssetId,
            DurationMs = durationMs,
            PreparedAt = AtDatabasePrecision(now),
        };
    }

    public void Start(DateTimeOffset now, int finalAnswerSeconds)
    {
        if (Status == ListeningAttemptStatus.InProgress)
        {
            return;
        }

        if (Status != ListeningAttemptStatus.Ready || finalAnswerSeconds < 0)
        {
            throw new DomainException("This Listening attempt cannot start.");
        }

        var startedAt = AtDatabasePrecision(now);
        if (startedAt < PreparedAt)
        {
            throw new DomainException("An attempt cannot start before it was prepared.");
        }

        var deadlineAt = startedAt.AddMilliseconds(DurationMs).AddSeconds(finalAnswerSeconds);
        StartedAt = startedAt;
        DeadlineAt = deadlineAt;
        Status = ListeningAttemptStatus.InProgress;
    }

    public bool IsExpired(DateTimeOffset now) =>
        Status == ListeningAttemptStatus.InProgress && now >= DeadlineAt;

    public bool CanAcceptAnswers(DateTimeOffset now) =>
        Status == ListeningAttemptStatus.InProgress && now >= StartedAt && now < DeadlineAt;

    public long? RemainingMs(DateTimeOffset now) => Status switch
    {
        ListeningAttemptStatus.Ready => null,
        ListeningAttemptStatus.InProgress when DeadlineAt is { } deadline =>
            Math.Max(0L, (long)Math.Ceiling((deadline - now).TotalMilliseconds)),
        _ => 0L,
    };

    public int PlaybackPositionMs(DateTimeOffset now) => StartedAt is { } start
        ? (int)Math.Clamp((now - start).TotalMilliseconds, 0, DurationMs)
        : 0;

    public void SaveAnswer(Guid answerSlotId, Guid? selectedOptionId, string? text, DateTimeOffset now)
    {
        if (!CanAcceptAnswers(now))
        {
            throw new DomainException("This Listening attempt no longer accepts answers.");
        }

        if (answerSlotId == Guid.Empty || selectedOptionId == Guid.Empty ||
            (selectedOptionId is not null && text is not null) || text?.Length > MaxAnswerLength)
        {
            throw new DomainException("The Listening answer has an invalid shape.");
        }

        var existing = _answers.SingleOrDefault(answer => answer.AnswerSlotId == answerSlotId);
        if (selectedOptionId is null && string.IsNullOrWhiteSpace(text))
        {
            if (existing is not null)
            {
                _answers.Remove(existing);
            }
            return;
        }

        if (existing is null)
        {
            _answers.Add(new ListeningAttemptAnswer(Id, answerSlotId, selectedOptionId, text));
        }
        else
        {
            existing.Change(selectedOptionId, text);
        }
    }

    private static DateTimeOffset AtDatabasePrecision(DateTimeOffset value)
    {
        DateTimeOffset utc = value.ToUniversalTime();
        return utc.AddTicks(-(utc.Ticks % 10));
    }
}
