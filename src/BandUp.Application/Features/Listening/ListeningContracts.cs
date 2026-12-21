namespace BandUp.Application.Features.Listening;

public enum ListeningRecordingStatus { Draft, Published, Archived }
public enum ListeningQuestionType { SingleChoice, SentenceCompletion }
public enum ListeningAudioStatus { Processing, Ready, Failed }

public sealed record ListeningRecordingSummary(
    Guid RecordingId, Guid RecordingVersionId, string Title, int Part,
    Guid? CoverImageId, int DurationMs, int QuestionCount);

/// <summary>The full assessment definition is for server-side grading and review.</summary>
public sealed record ListeningRecordingDefinition(
    Guid RecordingId, Guid RecordingVersionId, int Version,
    string Title, int Part, string? Context, string SourceNote,
    string UsageBasis, Guid? CoverImageId, ListeningRecordingStatus Status,
    DateTimeOffset PublishedAt, ListeningAudioMetadata Audio,
    IReadOnlyList<ListeningTranscriptSegment> Transcript,
    IReadOnlyList<ListeningQuestionDefinition> Questions);

public sealed record ListeningAudioMetadata(
    Guid AudioAssetId, string ContentType, long SizeBytes,
    int DurationMs, ListeningAudioStatus Status);

public sealed record ListeningTranscriptSegment(
    Guid Id, int Order, string Text, int StartMs, int EndMs);

public sealed record ListeningEvidenceRange(int StartMs, int EndMs);
public sealed record ListeningQuestionOption(Guid Id, string Text);
public sealed record ListeningWordLimit(int MaxWords, int MaxNumbers);

public sealed record ListeningQuestionDefinition(
    Guid AnswerSlotId, int Number, ListeningQuestionType Type,
    string Prompt, IReadOnlyList<ListeningQuestionOption> Options,
    Guid? CorrectOptionId, ListeningWordLimit? WordLimit,
    IReadOnlyList<string> AcceptedAnswers, string Explanation,
    ListeningEvidenceRange Evidence, bool IsVerified);
