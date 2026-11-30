using BandUp.Application.Features.Identity.Registration;
using BandUp.Domain.Identity;
using Microsoft.EntityFrameworkCore;

namespace BandUp.Infrastructure.Persistence;

public sealed class EfRegistrationStore(BandUpDbContext context) : IRegistrationStore
{
    public Task LockEmailAsync(string email, CancellationToken cancellationToken)
    {
        RequireTransaction();
        // No user exists yet. Serialize signup completion using PostgreSQL's citext-style casing.
        return context.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended('bandup:registration:' || lower({email}::text), 0))", cancellationToken);
    }

    public Task AddAsync(PendingRegistration registration, CancellationToken cancellationToken)
    {
        RequireTransaction();
        return context.PendingRegistrations.AddAsync(registration, cancellationToken).AsTask();
    }

    public async Task<PendingRegistration?> FindForUpdateAsync(Guid verificationId, CancellationToken cancellationToken)
    {
        RequireTransaction();
        string? email = await context.PendingRegistrations.AsNoTracking().Where(x => x.VerificationId == verificationId)
            .Select(x => x.Email).SingleOrDefaultAsync(cancellationToken);
        if (email is null) { return null; }
        await LockEmailAsync(email, cancellationToken);
        var fresh = await context.PendingRegistrations.FromSqlInterpolated(
            $"SELECT *, xmin FROM identity.pending_registrations WHERE verification_id = {verificationId} FOR UPDATE")
            .AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (fresh is null) { return null; }
        var tracked = context.PendingRegistrations.Local.SingleOrDefault(x => x.Id == fresh.Id);
        if (tracked is not null)
        {
            if (context.Entry(tracked).State != EntityState.Unchanged)
            { throw new InvalidOperationException("Lock registration before changing it."); }
            await context.Entry(tracked).ReloadAsync(cancellationToken);
            return tracked;
        }
        context.Attach(fresh);
        await context.Entry(fresh).ReloadAsync(cancellationToken);
        return fresh;
    }

    public Task InvalidateOthersAsync(string email, Guid retainedId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        RequireTransaction();
        return context.PendingRegistrations.Where(x => x.Email == email && x.Id != retainedId &&
                x.ConsumedAt == null && x.InvalidatedAt == null)
            .ExecuteUpdateAsync(update => update.SetProperty(x => x.InvalidatedAt, now).SetProperty(x => x.UpdatedAt, now)
                .SetProperty(x => x.PasswordHash, (string?)null).SetProperty(x => x.CodeMac, (string?)null), cancellationToken);
    }

    private void RequireTransaction()
    {
        if (context.Database.CurrentTransaction is null)
        { throw new InvalidOperationException("Registration writes require a command transaction."); }
    }
}
