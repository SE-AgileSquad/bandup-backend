using System.Text.Json;
using BandUp.Application.Common;
using BandUp.Domain.Listening;
namespace BandUp.Application.Features.Listening.Admin;

public sealed record ListeningDetailsInput(string Title, int Part, string? Context = null, string SourceNote = "", string? UsageBasis = null, Guid? CoverImageId = null);
public sealed record ListeningQuestionInput(int Number, ListeningQuestionType Type, string Prompt = "",
    IReadOnlyList<ListeningQuestionOption>? Options = null, Guid? CorrectOptionId = null, ListeningWordLimit? WordLimit = null,
    IReadOnlyList<string>? AcceptedAnswers = null, string Explanation = "", ListeningEvidenceRange? Evidence = null);
public sealed record ListeningTranscriptInput(Guid? Id, int Order, string Text, int StartMs, int EndMs);
public sealed record ListeningReadinessIssue(string Field, string Message);
public sealed record ListeningReadiness(bool CanPublish, IReadOnlyList<ListeningReadinessIssue> Issues);
public sealed record AdminListeningDetails(Guid RecordingId, Guid RecordingVersionId, int Version, string Title, int Part,
    string? Context, string SourceNote, string? UsageBasis, Guid? CoverImageId, string Status, DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt, DateTimeOffset? PublishedAt, bool FinalReviewConfirmed, ListeningAudioMetadata? Audio,
    IReadOnlyList<ListeningTranscriptSegment> Transcript, IReadOnlyList<ListeningQuestionDefinition> Questions, ListeningReadiness Readiness);
public sealed record AdminListeningSummary(Guid RecordingId, Guid RecordingVersionId, int Version, string Title, int Part,
    string Status, int QuestionCount, int? DurationMs, DateTimeOffset UpdatedAt);

public interface IAdminListeningStore
{
    Task<ListeningRecording?> GetAsync(Guid versionId, CancellationToken ct);
    Task<ListeningRecording?> LockAsync(Guid versionId, CancellationToken ct);
    Task<PagedResult<AdminListeningSummary>> ListAsync(PageRequest page, string? search, string? status, int? part, CancellationToken ct);
    Task<IReadOnlyList<ListeningRecording>> VersionsForUpdateAsync(Guid recordingId, CancellationToken ct);
    void Add(ListeningRecording recording);
    void Remove(ListeningRecording recording);
    void RemoveQuestion(ListeningContentQuestion question);
    void ReplaceTranscript(ListeningRecording recording, IReadOnlyList<ListeningContentSegment> segments);
    Task<bool> CoverExistsAsync(Guid id, CancellationToken ct);
    Task<ListeningAudioAsset?> AudioAsync(Guid id, CancellationToken ct);
    Task<ListeningAudioAsset> ReserveAudioAsync(string format, Guid versionId, Guid actor, DateTimeOffset now, CancellationToken ct);
    Task PersistAudioAsync(ListeningAudioAsset asset, CancellationToken ct);
}
public sealed record ListeningAudioInspection(string Format, long SizeBytes, int DurationMs);
public sealed class ListeningStorageException(string message) : IOException(message);
public interface IListeningAudioStorage
{
    Task<ListeningAudioInspection> UploadAsync(string key, string format, Stream bytes, CancellationToken ct);
    Task<ListeningAudioInspection> InspectAsync(string key, CancellationToken ct);
    Task<Stream> OpenReadAsync(string key, string format, long offset, long length, CancellationToken ct);
    Task DeleteAsync(string key, CancellationToken ct);
}

public static class ListeningContentProjection
{
    public static ListeningQuestionDefinition Question(ListeningContentQuestion row) =>
        JsonSerializer.Deserialize<ListeningQuestionDefinition>(row.DefinitionJson)!
        with
        { AnswerSlotId = row.Id, Number = row.Number, IsVerified = row.IsVerified };
    public static ListeningTranscriptSegment Segment(ListeningContentSegment row) => new(row.Id, row.Order, row.Text, row.StartMs, row.EndMs);
    public static ListeningAudioMetadata Audio(ListeningAudioAsset row) => new(row.Id, row.ContentType, row.SizeBytes, row.DurationMs, Enum.Parse<ListeningAudioStatus>(row.Status));
    public static ListeningRecordingDefinition Definition(ListeningRecording row, ListeningAudioAsset audio) => new(
        row.RecordingId, row.Id, row.Version, row.Title, row.Part, row.Context, row.SourceNote, row.UsageBasis!, row.CoverImageId,
        Enum.Parse<ListeningRecordingStatus>(row.Status), row.PublishedAt!.Value, Audio(audio),
        row.Transcript.OrderBy(s => s.Order).Select(Segment).ToArray(), row.Questions.OrderBy(q => q.Number).Select(Question).ToArray());
}
