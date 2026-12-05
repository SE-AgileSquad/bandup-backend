using BandUp.Application.Common;
using BandUp.Application.Features.Learning.Admin;
using BandUp.Domain.Content;
using BandUp.Domain.Learning;
namespace BandUp.Application.Features.Content.Admin;
internal static class AdminQuestionLesson
{
    public static async Task<Result<bool>> ApplyAsync(Question question, Guid? id, IAdminLessonStore lessons, CancellationToken ct)
    {
        if (id == question.LessonId)
        {
            return Result<bool>.Success(true);
        }
        if (id.HasValue)
        {
            var lesson = await lessons.LoadForUpdateAsync(id.Value, ct);
            if (lesson is null || lesson.Status != LessonStatus.Published || lesson.QuestionType != question.Type)
            {
                return Result<bool>.Failure(Error.Validation(new Dictionary<string, string[]>
                { ["lessonId"] = ["Select an existing Published lesson with the same question type."] }));
            }
        }
        question.SetLesson(id);
        return Result<bool>.Success(true);
    }
}
