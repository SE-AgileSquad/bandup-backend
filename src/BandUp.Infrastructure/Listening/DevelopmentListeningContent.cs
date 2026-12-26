using System.Globalization;
using BandUp.Application.Common;
using BandUp.Application.Features.Listening;

namespace BandUp.Infrastructure.Listening;

/// <summary>One immutable, original practice recording for local learner integration.</summary>
internal sealed class DevelopmentListeningContent : IListeningContentReader, IListeningAudioReader
{
    private const string AudioResourceName = "BandUp.Infrastructure.Listening.community-radio-announcement.mp3";
    private const int DurationMs = 74_031;
    private readonly byte[] _audio;
    private readonly ListeningRecordingDefinition _recording;

    public DevelopmentListeningContent()
    {
        using Stream source = typeof(DevelopmentListeningContent).Assembly.GetManifestResourceStream(AudioResourceName)
            ?? throw new InvalidOperationException("The bundled Listening development recording is missing.");
        using var buffer = new MemoryStream();
        source.CopyTo(buffer);
        _audio = buffer.ToArray();

        ListeningTranscriptSegment[] transcript =
        [
            Segment(1, 0, 8500, "Good morning, and welcome to Willowbrook Community Radio. The Harvest Festival opens this Saturday at ten in the morning."),
            Segment(2, 8500, 15500, "When you visit, please bring your own bag. We are trying to reduce waste at the festival."),
            Segment(3, 15500, 22500, "If you're driving, all-day parking costs three pounds. You can pay at the entrance."),
            Segment(4, 22500, 30500, "This year, the live music takes place on the main stage, near the entrance to the park."),
            Segment(5, 30500, 37500, "The craft stalls are in the hall. Local makers will be selling pottery and handmade gifts."),
            Segment(6, 37500, 44500, "All the money raised from the raffle goes to the hospital, to help buy new equipment."),
            Segment(7, 44500, 52000, "Free parking is available at the library, a short walk from the main entrance."),
            Segment(8, 52000, 59500, "If it starts raining, please go to the hall. The organisers will direct you from there."),
            Segment(9, 59500, 66000, "Remember that the gates close at six in the evening, so please finish your visit before then."),
            Segment(10, 66000, DurationMs, "Finally, to volunteer at the festival, send us an email. We look forward to seeing you there."),
        ];

        ListeningQuestionDefinition[] questions =
        [
            Choice(transcript[0], "What time does the Harvest Festival start?", 1, ["9:00", "10:00", "11:00"],
                "The announcer says the festival opens at ten in the morning."),
            Completion(transcript[1], "Visitors are asked to bring their own ___.", ["bag"], 1, 0,
                "Visitors should bring their own bag to reduce waste."),
            Completion(transcript[2], "Parking costs £___ for the whole day.", ["3"], 0, 1,
                "All-day paid parking costs three pounds."),
            Choice(transcript[3], "The live music will be on the...", 1, ["riverside stage", "main stage", "library steps"],
                "The live music is on the main stage near the park entrance."),
            Completion(transcript[4], "The craft stalls are in the ___.", ["hall"], 1, 0,
                "The announcement places the craft stalls in the hall."),
            Choice(transcript[5], "Which charity receives the money?", 1, ["The school", "The hospital", "The library"],
                "Money from the raffle will help the hospital buy new equipment."),
            Completion(transcript[6], "Free parking is available at the ___.", ["library"], 2, 0,
                "The library offers free parking a short walk from the entrance."),
            Choice(transcript[7], "What should visitors do if it rains?", 0, ["Go to the hall", "Go home", "Wait outside"],
                "Visitors are asked to go to the hall if it rains."),
            Completion(transcript[8], "The gates close at ___ pm.", ["6"], 0, 1,
                "The gates close at six in the evening."),
            Choice(transcript[9], "How can people volunteer?", 1, ["Phone", "Email", "In person"],
                "The announcer asks volunteers to send an email."),
        ];

        _recording = new(DemoId(1), DemoId(2), 1, "Community radio announcement", 2,
            "Listen to a local radio announcement about a festival.", "Original BandUp development practice",
            "Original educational fixture", null, ListeningRecordingStatus.Published, DateTimeOffset.UnixEpoch,
            new(DemoId(3), "audio/mpeg", _audio.LongLength, DurationMs, ListeningAudioStatus.Ready), transcript, questions);
    }

    public Task<PagedResult<ListeningRecordingSummary>> ListPublishedAsync(PageRequest page, int? part, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        bool matches = part is null || part == _recording.Part;
        ListeningRecordingSummary[] items = matches && page.Page == 1
            ? [new(_recording.RecordingId, _recording.RecordingVersionId, _recording.Title, _recording.Part,
                _recording.CoverImageId, _recording.Audio.DurationMs, _recording.Questions.Count)] : [];
        return Task.FromResult(PagedResult<ListeningRecordingSummary>.Create(items, page, matches ? 1 : 0));
    }

    public Task<ListeningRecordingDefinition?> GetPublishedAsync(Guid versionId, CancellationToken cancellationToken) =>
        GetVersionAsync(versionId, cancellationToken);

    // This immutable development version cannot be edited or archived, so no publication lock is needed.
    public Task<ListeningRecordingDefinition?> GetPublishedForStartAsync(Guid versionId, CancellationToken cancellationToken) =>
        GetVersionAsync(versionId, cancellationToken);

    public Task<ListeningRecordingDefinition?> GetVersionAsync(Guid versionId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<ListeningRecordingDefinition?>(versionId == _recording.RecordingVersionId ? _recording : null);
    }

    public Task<ListeningAudioMetadata?> GetMetadataAsync(Guid audioAssetId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<ListeningAudioMetadata?>(audioAssetId == _recording.Audio.AudioAssetId ? _recording.Audio : null);
    }

    public Task<Stream> OpenReadAsync(Guid audioAssetId, long byteOffset, long byteLength, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (audioAssetId != _recording.Audio.AudioAssetId || byteOffset < 0 || byteLength <= 0 ||
            byteOffset >= _audio.LongLength || byteLength > _audio.LongLength - byteOffset)
        {
            throw new IOException("The requested development audio range does not exist.");
        }

        return Task.FromResult<Stream>(new MemoryStream(_audio, (int)byteOffset, (int)byteLength, writable: false));
    }

    private static Guid DemoId(int number) => Guid.Parse("d32bec66-984b-4bfc-a5d1-" + number.ToString("D12", CultureInfo.InvariantCulture));

    private static ListeningTranscriptSegment Segment(int number, int startMs, int endMs, string text) =>
        new(DemoId(500 + number), number, text, startMs, endMs);

    private static ListeningQuestionDefinition Choice(ListeningTranscriptSegment segment, string prompt, int correctIndex,
        string[] labels, string explanation)
    {
        var options = labels.Select((label, index) => new ListeningQuestionOption(DemoId(200 + segment.Order * 10 + index), label)).ToArray();
        return new(DemoId(100 + segment.Order), segment.Order, ListeningQuestionType.SingleChoice, prompt,
            options, options[correctIndex].Id, null, [], explanation, new(segment.StartMs, segment.EndMs), true);
    }

    private static ListeningQuestionDefinition Completion(ListeningTranscriptSegment segment, string prompt,
        string[] acceptedAnswers, int maxWords, int maxNumbers, string explanation) =>
        new(DemoId(100 + segment.Order), segment.Order, ListeningQuestionType.SentenceCompletion, prompt,
            [], null, new(maxWords, maxNumbers), acceptedAnswers, explanation, new(segment.StartMs, segment.EndMs), true);
}
