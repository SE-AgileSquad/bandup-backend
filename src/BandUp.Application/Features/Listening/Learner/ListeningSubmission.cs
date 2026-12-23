using BandUp.Domain.Listening;

namespace BandUp.Application.Features.Listening.Learner;

internal static class ListeningSubmission
{
    internal static void Complete(ListeningAttempt attempt, ListeningRecordingDefinition recording, DateTimeOffset now)
    {
        var answers = attempt.Answers.ToDictionary(answer => answer.AnswerSlotId);
        ListeningAnswerGrade[] grades = recording.Questions.Select(question => new ListeningAnswerGrade(
            question.AnswerSlotId, Grade(question, answers.GetValueOrDefault(question.AnswerSlotId)),
            question.Type == ListeningQuestionType.SingleChoice)).ToArray();
        attempt.FinalizeSubmission(grades, now);
    }

    private static ListeningAnswerOutcome Grade(ListeningQuestionDefinition question, ListeningAttemptAnswer? answer)
    {
        if (answer is null)
        {
            return ListeningAnswerOutcome.Unanswered;
        }

        bool correct = question.Type switch
        {
            ListeningQuestionType.SingleChoice => answer.SelectedOptionId == question.CorrectOptionId,
            ListeningQuestionType.SentenceCompletion when question.WordLimit is { } limit =>
                ListeningAnswerText.MatchesAcceptedAnswer(answer.Text, question.AcceptedAnswers, limit.MaxWords, limit.MaxNumbers),
            _ => false,
        };

        return correct ? ListeningAnswerOutcome.Correct : ListeningAnswerOutcome.Incorrect;
    }
}
