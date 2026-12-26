using BandUp.Application.Features.Identity.Profile;
using BandUp.Domain.Media;
using Microsoft.EntityFrameworkCore;

namespace BandUp.Infrastructure.Persistence;

public sealed class EfProfilePhotoStore(BandUpDbContext db) : IProfilePhotoStore
{
    public Task<MediaImage?> GetAsync(Guid userId, CancellationToken ct) =>
        (from user in db.Users.AsNoTracking()
         join image in db.MediaImages.AsNoTracking() on user.PhotoId equals image.Id
         where user.Id == userId && user.IsActive
         select image).SingleOrDefaultAsync(ct);
}
