using BandUp.Domain.Listening;
namespace BandUp.Application.Features.Listening.Admin;

public static class ListeningPublication
{
    public static IReadOnlyList<ListeningReadinessIssue> QuestionIssues(ListeningQuestionDefinition q, IReadOnlyList<ListeningTranscriptSegment> transcript, int duration)
    {
        var errors = new List<ListeningReadinessIssue>();
        void Add(string field, string message) => errors.Add(new($"questions.{q.AnswerSlotId}.{field}", message));
        if (string.IsNullOrWhiteSpace(q.Prompt))
        {
            Add("prompt", "Question text is required.");
        }

        if (string.IsNullOrWhiteSpace(q.Explanation))
        {
            Add("explanation", "An explanation is required.");
        }

        if (q.Type == ListeningQuestionType.SingleChoice)
        {
            if (q.Options.Count is < 3 or > 4 || q.Options.Any(o => o.Id == Guid.Empty || string.IsNullOrWhiteSpace(o.Text)) || q.Options.Select(o => o.Id).Distinct().Count() != q.Options.Count)
            {
                Add("options", "Supply three or four non-empty options with unique IDs.");
            }

            if (q.CorrectOptionId is null || q.Options.Count(o => o.Id == q.CorrectOptionId) != 1)
            {
                Add("correctOptionId", "Select one correct option belonging to this question.");
            }

            if (q.WordLimit is not null || q.AcceptedAnswers.Count != 0)
            {
                Add("type", "SingleChoice cannot contain text-answer keys or word limits.");
            }
        }
        else if (q.Type == ListeningQuestionType.SentenceCompletion)
        {
            if (!q.Prompt.Contains("___", StringComparison.Ordinal) || q.Prompt.IndexOf("___", StringComparison.Ordinal) != q.Prompt.LastIndexOf("___", StringComparison.Ordinal))
            {
                Add("prompt", "Include exactly one ___ blank.");
            }

            if (q.Options.Count != 0 || q.CorrectOptionId is not null)
            {
                Add("type", "SentenceCompletion cannot contain options.");
            }

            if (q.WordLimit is not { } limit || !ListeningAnswerText.IsValidLimit(limit.MaxWords, limit.MaxNumbers))
            {
                Add("wordLimit", "Specify 0–3 words and 0–1 numbers, with at least one positive limit.");
            }
            else if (q.AcceptedAnswers.Count == 0 || q.AcceptedAnswers.Any(a => !ListeningAnswerText.IsWithinLimit(a, limit.MaxWords, limit.MaxNumbers)))
            {
                Add("acceptedAnswers", "Every accepted answer must be non-empty and obey the same grading limits.");
            }

            if (q.AcceptedAnswers.Select(ListeningAnswerText.Normalize).Distinct(StringComparer.Ordinal).Count() != q.AcceptedAnswers.Count)
            {
                Add("acceptedAnswers", "Remove duplicate normalized answers.");
            }
        }
        else
        {
            Add("type", "Unsupported question type.");
        }

        if (q.Evidence.StartMs < 0 || q.Evidence.EndMs <= q.Evidence.StartMs || q.Evidence.EndMs > duration || !transcript.Any(s => s.StartMs < q.Evidence.EndMs && q.Evidence.StartMs < s.EndMs))
        {
            Add("evidence", "Provide an in-bounds audio interval intersecting the transcript.");
        }

        return errors;
    }
    public static ListeningReadiness Check(ListeningRecording row, ListeningAudioAsset? audio)
    {
        var issues = new List<ListeningReadinessIssue>();
        void Add(string field, string message) => issues.Add(new(field, message));
        if (audio is null || audio.Status != "Ready")
        {
            Add("audio", "A validated Ready audio asset is required.");
        }

        int duration = audio?.DurationMs ?? 0;
        var transcript = row.Transcript.OrderBy(s => s.Order).Select(ListeningContentProjection.Segment).ToArray();
        if (transcript.Length == 0 || transcript.Select(s => s.Order).Distinct().Count() != transcript.Length || transcript.Select(s => s.Id).Distinct().Count() != transcript.Length
            || transcript.Any(s => s.Order < 1 || string.IsNullOrWhiteSpace(s.Text) || s.StartMs < 0 || s.EndMs <= s.StartMs || s.EndMs > duration)
            || transcript.Zip(transcript.Skip(1)).Any(pair => pair.First.EndMs > pair.Second.StartMs))
        {
            Add("transcript", "Supply non-overlapping, ordered transcript segments within the audio duration.");
        }

        if (row.Questions.Count != ListeningAttempt.QuestionsPerPart || !row.Questions.Select(q => q.Number).Order().SequenceEqual(Enumerable.Range(1, ListeningAttempt.QuestionsPerPart)))
        {
            Add("questions", "Exactly ten scored slots numbered 1 through 10 are required.");
        }

        foreach (var question in row.Questions)
        {
            issues.AddRange(QuestionIssues(ListeningContentProjection.Question(question), transcript, duration));
            if (!question.IsVerified)
            {
                Add($"questions.{question.Id}.isVerified", "Verify the answer key, explanation and evidence.");
            }
        }
        if (string.IsNullOrWhiteSpace(row.SourceNote))
        {
            Add("sourceNote", "Record the source.");
        }

        if (string.IsNullOrWhiteSpace(row.UsageBasis))
        {
            Add("usageBasis", "Record permission or the usage basis.");
        }

        if (!row.FinalReviewConfirmed)
        {
            Add("finalReviewConfirmed", "Final administrator review is required.");
        }

        return new(issues.Count == 0, issues);
    }
}
