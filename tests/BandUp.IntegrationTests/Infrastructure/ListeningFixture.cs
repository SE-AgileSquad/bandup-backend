using System.Text.Json;
using BandUp.Domain.Listening;
using BandUp.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using BandUp.Application.Common;
using BandUp.Application.Features.Listening;

namespace BandUp.IntegrationTests.Infrastructure;

/// <summary>Helps exercise the learner's real persistence and HTTP flow before the Admin reader is merged.</summary>
internal sealed class ListeningFixture : IListeningContentReader, IListeningAudioReader
{
    private readonly ListeningRecordingDefinition _recording;
    private volatile ListeningRecordingStatus _status = ListeningRecordingStatus.Published;

    internal byte[] AudioBytes { get; } = Enumerable.Range(0, 128).Select(value => (byte)value).ToArray();
    internal ListeningRecordingDefinition Recording => _recording with { Status = _status };

    internal ListeningFixture()
    {
        var questions = new List<ListeningQuestionDefinition>();
        var transcript = new List<ListeningTranscriptSegment>();
        for (int number = 1; number <= 10; number++)
        {
            bool choice = number % 2 == 1;
            ListeningQuestionOption[] options = choice
                ? [new(Guid.NewGuid(), "9 AM"), new(Guid.NewGuid(), "10 AM"), new(Guid.NewGuid(), "11 AM")]
                : [];
            string explanation = choice ? $"Session {number} starts at ten in the morning." : $"Session {number} costs three pounds.";
            var evidence = new ListeningEvidenceRange(number * 1000, (number + 1) * 1000);
            questions.Add(new(Guid.NewGuid(), number, choice ? ListeningQuestionType.SingleChoice : ListeningQuestionType.SentenceCompletion,
                choice ? $"What time does session {number} start?" : $"Session {number} costs £___ .",
                options, choice ? options[1].Id : null, choice ? null : new(0, 1), choice ? [] : ["3"], explanation, evidence, true));
            transcript.Add(new(Guid.NewGuid(), number, explanation, evidence.StartMs, evidence.EndMs));
        }

        _recording = new(Guid.NewGuid(), Guid.NewGuid(), 1, "Community radio announcement", 2, "Listen to the event announcements.",
            "Learner integration fixture", "Team-created test content", null, ListeningRecordingStatus.Published,
            DateTimeOffset.UnixEpoch, new(Guid.NewGuid(), "audio/mpeg", AudioBytes.Length, 120_000, ListeningAudioStatus.Ready), transcript, questions);
    }

    internal Task SeedAsync(string connection, Guid author) => SeedAsync(connection, author, Recording);
    internal static async Task SeedAsync(string connection, Guid author, ListeningRecordingDefinition definition)
    {
        await using var db = BandUpTestEnvironment.CreateContext(connection);
        if (await db.ListeningRecordings.AnyAsync(r => r.Id == definition.RecordingVersionId))
        {
            return;
        }

        var audio = ListeningAudioAsset.Reserve("mp3", definition.RecordingVersionId, author, DateTimeOffset.UtcNow);
        db.Entry(audio).Property(a => a.Id).CurrentValue = definition.Audio.AudioAssetId;
        audio.Ready("mp3", definition.Audio.SizeBytes, definition.Audio.DurationMs, DateTimeOffset.UtcNow);
        db.ListeningAudioAssets.Add(audio);
        var row = ListeningRecording.Create(author, DateTimeOffset.UtcNow, definition.RecordingId, definition.Version);
        db.Entry(row).Property(r => r.Id).CurrentValue = definition.RecordingVersionId;
        row.Edit(definition.Title, definition.Part, definition.Context, definition.SourceNote, definition.UsageBasis, null, DateTimeOffset.UtcNow);
        row.SetAudio(audio.Id, DateTimeOffset.UtcNow);
        foreach (var item in definition.Questions)
        {
            var question = ListeningContentQuestion.Create(row.Id);
            db.Entry(question).Property(q => q.Id).CurrentValue = item.AnswerSlotId;
            question.Edit(item.Number, JsonSerializer.Serialize(item)); question.Verify(true); row.Questions.Add(question);
        }
        foreach (var item in definition.Transcript)
        {
            row.Transcript.Add(ListeningContentSegment.Create(row.Id, item.Id, item.Order, item.Text, item.StartMs, item.EndMs));
        }

        row.ConfirmReview(true); row.Publish(definition.PublishedAt);
        db.ListeningRecordings.Add(row); await db.SaveChangesAsync();
    }

    internal void Archive() => _status = ListeningRecordingStatus.Archived;

    public Task<PagedResult<ListeningRecordingSummary>> ListPublishedAsync(PageRequest page, int? part, CancellationToken cancellationToken)
    {
        var recording = Recording;
        bool visible = recording.Status == ListeningRecordingStatus.Published && (part is null || part == recording.Part);
        ListeningRecordingSummary[] items = visible && page.Page == 1
            ? [new(recording.RecordingId, recording.RecordingVersionId, recording.Title, recording.Part, recording.CoverImageId,
                recording.Audio.DurationMs, recording.Questions.Count)] : [];
        return Task.FromResult(PagedResult<ListeningRecordingSummary>.Create(items, page, visible ? 1 : 0));
    }

    public Task<ListeningRecordingDefinition?> GetPublishedAsync(Guid versionId, CancellationToken cancellationToken) =>
        Task.FromResult<ListeningRecordingDefinition?>(versionId == _recording.RecordingVersionId && _status == ListeningRecordingStatus.Published
            ? Recording : null);

    public Task<ListeningRecordingDefinition?> GetPublishedForStartAsync(Guid versionId, CancellationToken cancellationToken) =>
        GetPublishedAsync(versionId, cancellationToken);

    public Task<ListeningRecordingDefinition?> GetVersionAsync(Guid versionId, CancellationToken cancellationToken) =>
        Task.FromResult<ListeningRecordingDefinition?>(versionId == _recording.RecordingVersionId ? Recording : null);

    public Task<ListeningAudioMetadata?> GetMetadataAsync(Guid audioAssetId, CancellationToken cancellationToken) =>
        Task.FromResult<ListeningAudioMetadata?>(audioAssetId == _recording.Audio.AudioAssetId ? _recording.Audio : null);

    public Task<Stream> OpenReadAsync(Guid audioAssetId, long byteOffset, long byteLength, CancellationToken cancellationToken)
    {
        if (audioAssetId != _recording.Audio.AudioAssetId)
        {
            throw new FileNotFoundException("Fixture asset not found.");
        }
        return Task.FromResult<Stream>(new MemoryStream(AudioBytes.AsSpan((int)byteOffset, (int)byteLength).ToArray(), writable: false));
    }
}
