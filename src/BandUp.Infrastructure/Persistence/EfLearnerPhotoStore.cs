using BandUp.Application.Features.Media.Admin;
using BandUp.Application.Features.Media.Learner;
using BandUp.Domain.Content;
using BandUp.Domain.Learning;
using BandUp.Domain.Media;
using Microsoft.EntityFrameworkCore;

namespace BandUp.Infrastructure.Persistence;

public sealed class EfLearnerPhotoStore(BandUpDbContext context) : ILearnerPhotoStore
{
    public async Task<MediaImage?> GetPublishedAsync(PhotoOwner owner, Guid id, CancellationToken ct)
    {
        Guid? imageId;
        switch (owner)
        {
            case PhotoOwner.Passage:
                imageId = await context.Passages.Where(item => item.Id == id && item.Status == PassageStatus.Published)
                    .Select(item => item.PhotoId).SingleOrDefaultAsync(ct);
                break;
            case PhotoOwner.Lesson:
                imageId = await context.Lessons.Where(item => item.Id == id && item.Status == LessonStatus.Published)
                    .Select(item => item.PhotoId).SingleOrDefaultAsync(ct);
                break;
            case PhotoOwner.WritingPrompt:
                var prompt = await context.WritingPrompts.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, ct);
                imageId = prompt?.IsEligibleForSubmission() == true ? prompt.PhotoId : null;
                break;
            default:
                return null;
        }
        return imageId is null ? null : await context.MediaImages.AsNoTracking().SingleOrDefaultAsync(image => image.Id == imageId, ct);
    }
}
