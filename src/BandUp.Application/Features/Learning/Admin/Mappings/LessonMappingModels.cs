using BandUp.Domain.Content;
using BandUp.Domain.Exams;
using BandUp.Domain.Learning;

namespace BandUp.Application.Features.Learning.Admin.Mappings;

public sealed record LessonMappingSelection(
    QuestionType? QuestionType, Guid? LessonId, ReadingErrorPattern? ErrorPattern = null);
public sealed record SaveLessonMappingsInput(
    LessonMappingSelection[]? Mappings = null, LessonMappingSelection[]? PatternMappings = null);
public sealed record LessonMappingOption(Guid Id, string Title);
public sealed record MappedLesson(Guid Id, string Title, LessonStatus Status);
public sealed record PatternLessonMapping(ReadingErrorPattern ErrorPattern, MappedLesson SelectedLesson)
{
    public bool IsEnabled => SelectedLesson.Status == LessonStatus.Published;
}

public sealed record LessonMappingRow(
    QuestionType QuestionType, MappedLesson? SelectedLesson, IReadOnlyList<LessonMappingOption> Options)
{
    public bool IsEnabled => SelectedLesson?.Status == LessonStatus.Published;

    public IReadOnlyList<ReadingErrorPattern> SupportedErrorPatterns { get; init; } = [];

    public IReadOnlyList<PatternLessonMapping> PatternMappings { get; init; } = [];
}
