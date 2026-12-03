namespace BandUp.Domain.Learning;

public enum StudyArea { Reading, Lesson, Vocabulary }

public sealed class StudyActivityHeartbeat
{
    private static readonly TimeSpan MinimumGap = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MaximumGap = TimeSpan.FromSeconds(25);

    private StudyActivityHeartbeat() { }

    public Guid UserId { get; private set; }
    public Guid SessionId { get; private set; }
    public int Sequence { get; private set; }
    public StudyArea Area { get; private set; }
    public DateTimeOffset ObservedAt { get; private set; }
    public DateTimeOffset? ActiveFrom { get; private set; }

    public static StudyActivityHeartbeat Observe(Guid userId, Guid sessionId, int sequence, StudyArea area,
        DateTimeOffset now, StudyActivityHeartbeat? previous)
    {
        DateTimeOffset? activeFrom = null;
        if (previous is not null && sequence - 1 == previous.Sequence)
        {
            TimeSpan gap = now - previous.ObservedAt;
            if (gap >= MinimumGap && gap <= MaximumGap)
            {
                activeFrom = previous.ObservedAt;
            }
        }

        return new()
        {
            UserId = userId,
            SessionId = sessionId,
            Sequence = sequence,
            Area = area,
            ObservedAt = now.ToUniversalTime(),
            ActiveFrom = activeFrom,
        };
    }
}
