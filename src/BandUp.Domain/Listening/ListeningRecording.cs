using BandUp.Domain.Common;
namespace BandUp.Domain.Listening;

public sealed class ListeningRecording : Entity
{
    private ListeningRecording() { }
    public Guid RecordingId { get; private set; }
    public int Version { get; private set; }
    public string Title { get; private set; } = "";
    public int Part { get; private set; }
    public string? Context { get; private set; }
    public string SourceNote { get; private set; } = "";
    public string? UsageBasis { get; private set; }
    public Guid? CoverImageId { get; private set; }
    public Guid? AudioAssetId { get; private set; }
    public string Status { get; private set; } = "Draft";
    public Guid CreatedBy { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public DateTimeOffset? PublishedAt { get; private set; }
    public bool FinalReviewConfirmed { get; private set; }
    public List<ListeningContentQuestion> Questions { get; private set; } = [];
    public List<ListeningContentSegment> Transcript { get; private set; } = [];

    public static ListeningRecording Create(Guid author, DateTimeOffset now, Guid? recordingId = null, int version = 1)
    {
        if (author == Guid.Empty || recordingId == Guid.Empty || version < 1)
        {
            throw new DomainException("A recording requires an author and valid version identity.");
        }
        return new() { RecordingId = recordingId ?? Guid.CreateVersion7(), Version = version, CreatedBy = author, CreatedAt = now, UpdatedAt = now };
    }
    public void Edit(string title, int part, string? context, string sourceNote, string? usageBasis, Guid? coverImageId, DateTimeOffset now)
    {
        RequireDraft();
        if (string.IsNullOrWhiteSpace(title) || title.Length > 200 || part is < 1 or > 4 || sourceNote.Length > 2000 || context?.Length > 10000 || usageBasis?.Length > 2000)
        {
            throw new DomainException("Invalid Listening recording details.");
        }

        Title = title.Trim(); Part = part; Context = context?.Trim(); SourceNote = sourceNote.Trim(); UsageBasis = usageBasis?.Trim(); CoverImageId = coverImageId;
        Touch(now);
    }
    public void RequireDraft()
    {
        if (Status != "Draft")
        {
            throw new DomainException("Only a Draft recording can be changed.");
        }
    }
    public void Touch(DateTimeOffset now) { RequireDraft(); FinalReviewConfirmed = false; UpdatedAt = now; }
    public void InvalidateQuestions(DateTimeOffset now)
    {
        Touch(now); foreach (var question in Questions)
        {
            question.Verify(false);
        }
    }
    public void SetCover(Guid? id, DateTimeOffset now) { RequireDraft(); CoverImageId = id; Touch(now); }
    public void SetAudio(Guid? id, DateTimeOffset now) { RequireDraft(); AudioAssetId = id; InvalidateQuestions(now); }
    public void ConfirmReview(bool confirmed) { RequireDraft(); FinalReviewConfirmed = confirmed; }
    public void Publish(DateTimeOffset now)
    {
        RequireDraft();
        if (!FinalReviewConfirmed)
        {
            throw new DomainException("Final administrator review is required.");
        }

        Status = "Published"; PublishedAt = now; UpdatedAt = now;
    }
    public void Archive(DateTimeOffset now)
    {
        if (Status != "Published")
        {
            throw new DomainException("Only published content can be archived.");
        }

        Status = "Archived"; UpdatedAt = now;
    }
}

public sealed class ListeningContentQuestion : Entity
{
    private ListeningContentQuestion() { }
    public Guid RecordingVersionId { get; private set; }
    public int Number { get; private set; }
    public string DefinitionJson { get; private set; } = "{}";
    public bool IsVerified { get; private set; }
    public static ListeningContentQuestion Create(Guid versionId) => new() { RecordingVersionId = versionId };
    public void Edit(int number, string json) { Number = number; DefinitionJson = json; IsVerified = false; }
    public void Verify(bool verified) => IsVerified = verified;
}

public sealed class ListeningContentSegment : Entity
{
    private ListeningContentSegment() { }
    public Guid RecordingVersionId { get; private set; }
    public int Order { get; private set; }
    public string Text { get; private set; } = "";
    public int StartMs { get; private set; }
    public int EndMs { get; private set; }
    public void Edit(int order, string text, int startMs, int endMs) { Order = order; Text = text; StartMs = startMs; EndMs = endMs; }
    public static ListeningContentSegment Create(Guid versionId, Guid? id, int order, string text, int startMs, int endMs) => new()
    { Id = id ?? Guid.CreateVersion7(), RecordingVersionId = versionId, Order = order, Text = text, StartMs = startMs, EndMs = endMs };
}
