using BandUp.Domain.Learning;

namespace BandUp.Application.Features.Learning;

public interface ILessonProgressStore
{
    /// <summary>
    /// Record completion or return the original completion timestamp. Returns null when the
    /// lesson is unavailable. The command transaction protects changes to publication status.
    /// </summary>
    Task<DateTimeOffset?> CompletePublishedLessonAsync(LessonProgress completion, CancellationToken cancellationToken);
}
