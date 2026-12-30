using BandUp.Application.Abstractions;
using BandUp.Domain.Content;
using BandUp.Domain.Exams;

namespace BandUp.Application.Features.Content.Admin.CreateQuestion;

public sealed record CreateQuestionCommand(Guid PassageId, QuestionInput Input) : ICommand<Guid>;

public sealed record QuestionInput(
    QuestionType? Type, string Prompt, int SortOrder, string? CorrectAnswer = null,
    string[]? AcceptedVariants = null, string? Explanation = null, string? EvidenceSentence = null,
    string? MisleadingSentence = null, string? UnspecifiedPart = null, bool IsVerified = false, Guid[]? VocabularyIds = null,
    Guid? LessonId = null, QuestionOption[]? Options = null, Guid? CorrectOptionId = null, AnswerWordLimit? WordLimit = null,
    Guid? HeadingGroupId = null, Guid? ParagraphId = null)
    : IQuestionContentInput;
