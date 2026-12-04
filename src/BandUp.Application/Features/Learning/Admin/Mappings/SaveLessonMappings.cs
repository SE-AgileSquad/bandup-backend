using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Domain.Content;
using BandUp.Domain.Learning;
using FluentValidation;

namespace BandUp.Application.Features.Learning.Admin.Mappings;

public sealed record SaveLessonMappingsCommand(SaveLessonMappingsInput Input) : ICommand<bool>;

public sealed class SaveLessonMappingsValidator : AbstractValidator<SaveLessonMappingsCommand>
{
    public SaveLessonMappingsValidator()
    {
        RuleFor(command => command.Input.Mappings)
            .Must(items => items is not null && items.Length == Enum.GetValues<QuestionType>().Length
                && items.All(item => HasValidTypeAndLessonId(item) && item.ErrorPattern is null)
                && items.Select(item => item.QuestionType).Distinct().Count() == items.Length)
            .WithMessage("Supply each supported question type exactly once; use null to clear a default lesson.")
            .OverridePropertyName("mappings")
            .When(command => command.Input.Mappings is not null);

        RuleFor(command => command.Input.PatternMappings)
            .Must(items => items is not null
                && items.All(item => HasValidTypeAndLessonId(item) && item.ErrorPattern is { } pattern
                && item.QuestionType is { } type && LessonRecommendationPolicy.SupportsPattern(type, pattern))
                && items.Select(item => (item.QuestionType, item.ErrorPattern)).Distinct().Count() == items.Length)
            .WithMessage("Supply supported question-type and error-pattern pairs without duplicate mapping keys.")
            .OverridePropertyName("patternMappings")
            .When(command => command.Input.PatternMappings is not null);

        RuleFor(command => command.Input)
            .Must(input => input.Mappings is not null || input.PatternMappings is { Length: > 0 })
            .WithMessage("Supply the default mappings or at least one pattern mapping.")
            .OverridePropertyName("mappings");
    }

    private static bool HasValidTypeAndLessonId(LessonMappingSelection? item) =>
        item is { QuestionType: { } type } && Enum.IsDefined(type) && item.LessonId != Guid.Empty;
}

public sealed class SaveLessonMappingsHandler(IAdminLessonMappingStore store)
    : ICommandHandler<SaveLessonMappingsCommand, bool>
{
    public async Task<Result<bool>> HandleAsync(SaveLessonMappingsCommand command, CancellationToken cancellationToken)
    {
        await store.LockChangesAsync(cancellationToken);
        LessonMappingSelection[] defaults = command.Input.Mappings ?? [];
        LessonMappingSelection[] selections = [.. defaults, .. (command.Input.PatternMappings ?? [])];
        Guid[] ids = selections.Where(item => item.LessonId.HasValue)
            .Select(item => item.LessonId!.Value).Distinct().Order().ToArray();
        IReadOnlyList<Lesson> lessons = await store.LoadLessonsForUpdateAsync(ids, cancellationToken);
        Dictionary<string, string[]> errors = [];
        for (int index = 0; index < selections.Length; index++)
        {
            LessonMappingSelection selection = selections[index];
            if (selection.LessonId is not { } id)
            {
                continue;
            }

            Lesson? lesson = lessons.SingleOrDefault(item => item.Id == id);
            if (lesson is null || lesson.Status != LessonStatus.Published || lesson.QuestionType != selection.QuestionType)
            {
                string path = index < defaults.Length ? $"mappings[{index}]" : $"patternMappings[{index - defaults.Length}]";
                errors[$"{path}.lessonId"] = ["Select an existing published lesson with the same question type."];
            }
        }

        if (errors.Count != 0)
        {
            return Result<bool>.Failure(Error.Validation(errors));
        }

        await store.SetMappingsAsync(selections, lessons, cancellationToken);
        return Result<bool>.Success(true);
    }
}
