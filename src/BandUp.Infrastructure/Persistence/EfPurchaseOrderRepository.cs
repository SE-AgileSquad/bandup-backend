using BandUp.Application.Features.Billing.Purchases;
using BandUp.Domain.Billing;
using Microsoft.EntityFrameworkCore;

namespace BandUp.Infrastructure.Persistence;

public sealed class EfPurchaseOrderRepository(BandUpDbContext context) : IPurchaseOrderRepository
{
    public Task AddAsync(PurchaseOrder order, CancellationToken cancellationToken)
    {
        RequireTransaction();
        return context.PurchaseOrders.AddAsync(order, cancellationToken).AsTask();
    }

    public Task<PurchaseOrder?> FindByRequestIdAsync(Guid userId, Guid requestId, CancellationToken cancellationToken)
    {
        RequireTransaction();
        return context.PurchaseOrders.SingleOrDefaultAsync(
            order => order.UserId == userId && order.RequestId == requestId, cancellationToken);
    }

    public async Task<PurchaseOrder?> FindForUpdateAsync(Guid userId, Guid orderId, CancellationToken cancellationToken)
    {
        RequireTransaction();
        // Explicit xmin is required because it is a mapped shadow concurrency column.
        PurchaseOrder? fresh = await context.PurchaseOrders.FromSqlInterpolated(
            $"SELECT *, xmin FROM billing.purchase_orders WHERE id = {orderId} AND user_id = {userId} FOR UPDATE")
            .AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (fresh is null) { return null; }
        PurchaseOrder? tracked = context.PurchaseOrders.Local.SingleOrDefault(order => order.Id == orderId);
        if (tracked is not null)
        {
            if (context.Entry(tracked).State != EntityState.Unchanged)
            {
                throw new InvalidOperationException("Lock and reload the purchase before changing it.");
            }
            await context.Entry(tracked).ReloadAsync(cancellationToken);
            return tracked;
        }
        context.Attach(fresh);
        // Re-read shadow xmin into the tracked entry while retaining the row lock.
        await context.Entry(fresh).ReloadAsync(cancellationToken);
        return fresh;
    }

    private void RequireTransaction()
    {
        if (context.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Purchase order writes and replay lookups require an open transaction.");
        }
    }
}
