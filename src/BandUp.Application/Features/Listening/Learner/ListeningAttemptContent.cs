using BandUp.Domain.Listening;

namespace BandUp.Application.Features.Listening.Learner;

internal static class ListeningAttemptContent
{
    internal static bool IsUsable(ListeningRecordingDefinition recording, Guid versionId)
    {
        if (recording.RecordingVersionId != versionId || recording.RecordingId == Guid.Empty ||
            recording.Status is not (ListeningRecordingStatus.Published or ListeningRecordingStatus.Archived) ||
            string.IsNullOrWhiteSpace(recording.Title) || recording.Part is < 1 or > 4 ||
            recording.Audio.AudioAssetId == Guid.Empty || recording.Audio.Status != ListeningAudioStatus.Ready ||
            recording.Audio.SizeBytes <= 0 || recording.Audio.DurationMs is <= 0 or > ListeningAttempt.MaxAudioDurationMs)
        {
            return false;
        }

        var questions = recording.Questions;
        return questions.Count == ListeningAttempt.QuestionsPerPart && questions.All(HasQuestionShape) &&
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
                question.Options.Any(option => option.Id == question.CorrectOptionId) && question.WordLimit is null,
            ListeningQuestionType.SentenceCompletion => question.WordLimit is { } limit &&
                ListeningAnswerText.IsValidLimit(limit.MaxWords, limit.MaxNumbers) && question.AcceptedAnswers.Count > 0,
            _ => false,
        });

    internal static bool Matches(ListeningRecordingDefinition recording, ListeningAttempt attempt) =>
        IsUsable(recording, attempt.RecordingVersionId) && recording.RecordingId == attempt.RecordingId &&
        recording.Audio.AudioAssetId == attempt.AudioAssetId && recording.Audio.DurationMs == attempt.DurationMs &&
        recording.Part == attempt.Part && string.Equals(recording.Title, attempt.Title, StringComparison.Ordinal);
}
