using BandUp.Application.Abstractions;

namespace BandUp.Application.Features.Learning.CompleteLesson;

public sealed record CompleteLessonCommand(Guid LessonId) : ICommand<LessonCompletionDto>;

public sealed record LessonCompletionDto(Guid LessonId, DateTimeOffset CompletedAt);
