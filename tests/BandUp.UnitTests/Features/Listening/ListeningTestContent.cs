using BandUp.Application.Features.Listening;

namespace BandUp.UnitTests.Features.Listening;

internal static class ListeningTestContent
{
    internal static ListeningRecordingDefinition Create()
    {
        var questions = new List<ListeningQuestionDefinition>();
        var transcript = new List<ListeningTranscriptSegment>();
        for (int i = 1; i <= 10; i++)
        {
            var evidence = new ListeningEvidenceRange(i * 1000, (i + 1) * 1000);
            bool choice = i % 2 != 0;
            ListeningQuestionOption[] options = choice
                ? [new(Guid.NewGuid(), "9 AM"), new(Guid.NewGuid(), "10 AM"), new(Guid.NewGuid(), "11 AM")]
                : [];

            questions.Add(new(Guid.NewGuid(), i, choice ? ListeningQuestionType.SingleChoice : ListeningQuestionType.SentenceCompletion,
                choice ? "What time does the festival start?" : "Parking costs £___ for the whole day.",
                options, choice ? options[1].Id : null, choice ? null : new(0, 1),
                choice ? [] : ["3"], choice ? "The festival starts at ten." : "Parking costs three pounds.",
                evidence, true));
            transcript.Add(new(Guid.NewGuid(), i, questions[^1].Explanation, evidence.StartMs, evidence.EndMs));
        }

        return new(Guid.NewGuid(), Guid.NewGuid(), 1, "Community radio announcement", 2,
            "Listen to a local announcement.", "Original exercise", "Team-created content", Guid.NewGuid(),
            ListeningRecordingStatus.Published, DateTimeOffset.UnixEpoch,
            new(Guid.NewGuid(), "audio/mpeg", 4_200_000, 310_000, ListeningAudioStatus.Ready), transcript, questions);
    }
}
