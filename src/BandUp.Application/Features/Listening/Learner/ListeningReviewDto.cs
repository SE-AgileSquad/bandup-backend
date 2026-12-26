using BandUp.Domain.Listening;

namespace BandUp.Application.Features.Listening.Learner;

public sealed record ListeningReviewQuestionDto(
    ListeningQuestionDto Question, ListeningAnswerOutcome Outcome, Guid? SelectedOptionId, string? Text,
    Guid? CorrectOptionId, IReadOnlyList<string> AcceptedAnswers, string CanonicalAnswer,
    string Explanation, ListeningEvidenceRange Evidence, IReadOnlyList<Guid> TranscriptSegmentIds);

public sealed record ListeningReviewDto(
    ListeningResultDto Result, Guid RecordingId, int Version, string Title, int Part, string? Context, int DurationMs,
    IReadOnlyList<ListeningTranscriptSegment> Transcript, IReadOnlyList<ListeningReviewQuestionDto> Questions)
{
    internal static ListeningReviewDto From(ListeningAttempt attempt, ListeningRecordingDefinition recording)
    {
        var answers = attempt.Answers.ToDictionary(answer => answer.AnswerSlotId);
        var transcript = recording.Transcript.OrderBy(segment => segment.Order).ToArray();
        var questions = recording.Questions.OrderBy(question => question.Number).Select(question =>
        {
            var answer = answers[question.AnswerSlotId];
            string canonicalAnswer = question.Type == ListeningQuestionType.SingleChoice
                ? question.Options.Single(option => option.Id == question.CorrectOptionId).Text
                : question.AcceptedAnswers[0];
            Guid[] segmentIds = transcript.Where(segment => ListeningAttemptContent.Intersects(segment, question.Evidence))
                .Select(segment => segment.Id).ToArray();

            return new ListeningReviewQuestionDto(ListeningQuestionDto.From(question), answer.Outcome!.Value,
                answer.SelectedOptionId, answer.Text, question.CorrectOptionId, question.AcceptedAnswers, canonicalAnswer,
                question.Explanation, question.Evidence, segmentIds);
        }).ToArray();

        return new(ListeningResultDto.From(attempt, recording), recording.RecordingId, recording.Version, recording.Title,
            recording.Part, recording.Context, recording.Audio.DurationMs, transcript, questions);
    }
}
