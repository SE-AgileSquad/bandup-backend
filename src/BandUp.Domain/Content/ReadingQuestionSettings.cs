using BandUp.Domain.Exams;

namespace BandUp.Domain.Content;

public sealed record QuestionOption(Guid Id, string Text)
{
    public static QuestionOption? Find(IReadOnlyList<QuestionOption>? options, string? answer) =>
        Guid.TryParseExact(answer?.Trim(), "D", out Guid id)
            ? options?.FirstOrDefault(option => option.Id == id)
            : null;
}

public sealed class ReadingQuestionSettings
{
    public ReadingQuestionSettings(IReadOnlyList<QuestionOption>? options, AnswerWordLimit? wordLimit,
        Guid? headingGroupId = null, Guid? paragraphId = null)
    {
        Options = options is null ? null : Array.AsReadOnly(options.ToArray());
        WordLimit = wordLimit;
        HeadingGroupId = headingGroupId;
        ParagraphId = paragraphId;
    }

    public IReadOnlyList<QuestionOption>? Options { get; }
    public AnswerWordLimit? WordLimit { get; }
    public Guid? HeadingGroupId { get; }
    public Guid? ParagraphId { get; }
}
