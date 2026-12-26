using BandUp.Domain.Listening;

namespace BandUp.Application.Features.Listening.Learner;

internal static class ListeningAttemptContent
{
    internal static bool IsUsable(ListeningRecordingDefinition recording, Guid versionId)
    {
        if (recording.RecordingVersionId != versionId || versionId == Guid.Empty || recording.RecordingId == Guid.Empty ||
            recording.Version < 1 ||
            recording.Status is not (ListeningRecordingStatus.Published or ListeningRecordingStatus.Archived) ||
            string.IsNullOrWhiteSpace(recording.Title) || recording.Part is < 1 or > 4 ||
            recording.Audio.AudioAssetId == Guid.Empty || recording.Audio.Status != ListeningAudioStatus.Ready ||
            recording.Audio.SizeBytes is <= 0 or > ListeningAttempt.MaxAudioSizeBytes ||
            recording.Audio.DurationMs is <= 0 or > ListeningAttempt.MaxAudioDurationMs ||
            !HasValidTranscript(recording.Transcript, recording.Audio.DurationMs))
        {
            return false;
        }

        var questions = recording.Questions;
        return questions.Count == ListeningAttempt.QuestionsPerPart && questions.All(question =>
                HasQuestionShape(question) && question.IsVerified && !string.IsNullOrWhiteSpace(question.Explanation) &&
                ValidRange(question.Evidence.StartMs, question.Evidence.EndMs, recording.Audio.DurationMs) &&
                recording.Transcript.Any(segment => Intersects(segment, question.Evidence))) &&
            questions.Select(question => question.AnswerSlotId).Distinct().Count() == ListeningAttempt.QuestionsPerPart &&
            questions.Select(question => question.Number).Order().SequenceEqual(Enumerable.Range(1, ListeningAttempt.QuestionsPerPart));
    }

    private static bool HasQuestionShape(ListeningQuestionDefinition question) =>
        question.AnswerSlotId != Guid.Empty && !string.IsNullOrWhiteSpace(question.Prompt) &&
        (question.Type switch
        {
            ListeningQuestionType.SingleChoice => question.Options.Count is 3 or 4 &&
                question.Options.All(option => option.Id != Guid.Empty && !string.IsNullOrWhiteSpace(option.Text)) &&
                question.Options.Select(option => option.Id).Distinct().Count() == question.Options.Count &&
                question.Options.Any(option => option.Id == question.CorrectOptionId) && question.WordLimit is null &&
                question.AcceptedAnswers.Count == 0,
            ListeningQuestionType.SentenceCompletion => question.WordLimit is { } limit &&
                question.CorrectOptionId is null && question.Options.Count == 0 &&
                question.Prompt.Contains("___", StringComparison.Ordinal) &&
                question.Prompt.IndexOf("___", StringComparison.Ordinal) == question.Prompt.LastIndexOf("___", StringComparison.Ordinal) &&
                question.AcceptedAnswers.Count > 0 && question.AcceptedAnswers.All(answer =>
                    ListeningAnswerText.IsWithinLimit(answer, limit.MaxWords, limit.MaxNumbers)),
            _ => false,
        });

    private static bool HasValidTranscript(IReadOnlyList<ListeningTranscriptSegment> transcript, int durationMs)
    {
        if (transcript.Count == 0 || transcript.Select(segment => segment.Id).Distinct().Count() != transcript.Count ||
            transcript.Select(segment => segment.Order).Distinct().Count() != transcript.Count)
        {
            return false;
        }

        int previousEnd = 0;
        foreach (var segment in transcript.OrderBy(segment => segment.Order))
        {
            if (segment.Id == Guid.Empty || string.IsNullOrWhiteSpace(segment.Text) ||
                !ValidRange(segment.StartMs, segment.EndMs, durationMs) || segment.StartMs < previousEnd)
            {
                return false;
            }
            previousEnd = segment.EndMs;
        }
        return true;
    }

    private static bool ValidRange(int startMs, int endMs, int durationMs) =>
        startMs >= 0 && startMs < endMs && endMs <= durationMs;

    internal static bool Intersects(ListeningTranscriptSegment segment, ListeningEvidenceRange evidence) =>
        segment.StartMs < evidence.EndMs && evidence.StartMs < segment.EndMs;

    internal static bool Matches(ListeningRecordingDefinition recording, ListeningAttempt attempt) =>
        IsUsable(recording, attempt.RecordingVersionId) && recording.RecordingId == attempt.RecordingId &&
        recording.Audio.AudioAssetId == attempt.AudioAssetId && recording.Audio.DurationMs == attempt.DurationMs &&
        recording.Part == attempt.Part && string.Equals(recording.Title, attempt.Title, StringComparison.Ordinal);

    internal static bool MatchesSubmitted(ListeningRecordingDefinition recording, ListeningAttempt attempt) =>
        Matches(recording, attempt) && attempt.Status == ListeningAttemptStatus.Submitted &&
        attempt.Answers.Count == ListeningAttempt.QuestionsPerPart && attempt.Answers.All(answer => answer.Outcome is not null) &&
        attempt.Answers.Select(answer => answer.AnswerSlotId).ToHashSet().SetEquals(recording.Questions.Select(question => question.AnswerSlotId));
}
