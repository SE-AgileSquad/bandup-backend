namespace BandUp.Application.Features.Listening.Learner;

public sealed record ListeningRecordingDto(
    Guid RecordingId, Guid RecordingVersionId, int Version, string Title, int Part,
    string? Context, Guid? CoverImageId, int DurationMs, int QuestionCount,
    IReadOnlyList<ListeningQuestionDto> Questions)
{
    internal static ListeningRecordingDto From(ListeningRecordingDefinition source) => new(
        source.RecordingId, source.RecordingVersionId, source.Version, source.Title, source.Part,
        source.Context, source.CoverImageId, source.Audio.DurationMs, source.Questions.Count,
        source.Questions.OrderBy(question => question.Number).Select(ListeningQuestionDto.From).ToArray());
}

/// <summary>Explicit allowlist for the content visible before final submission.</summary>
public sealed record ListeningQuestionDto(
    Guid AnswerSlotId, int Number, ListeningQuestionType Type, string Prompt,
    IReadOnlyList<ListeningQuestionOption> Options, ListeningWordLimit? WordLimit, string Instruction)
{
    internal static ListeningQuestionDto From(ListeningQuestionDefinition source) => new(
        source.AnswerSlotId, source.Number, source.Type, source.Prompt, source.Options,
        source.WordLimit, InstructionFor(source));

    private static string InstructionFor(ListeningQuestionDefinition question)
    {
        if (question.Type == ListeningQuestionType.SingleChoice)
        {
            return "Choose one answer.";
        }

        ListeningWordLimit limit = question.WordLimit
            ?? throw new InvalidOperationException("A Sentence Completion question requires a word limit.");
        string words = limit.MaxWords switch
        {
            1 => "ONE WORD",
            2 => "TWO WORDS",
            3 => "THREE WORDS",
            _ => string.Empty,
        };

        if (limit.MaxWords == 0)
        {
            return "Write ONE NUMBER ONLY.";
        }

        return limit.MaxNumbers == 0
            ? $"Write NO MORE THAN {words}."
            : $"Write NO MORE THAN {words} AND/OR A NUMBER.";
    }
}
