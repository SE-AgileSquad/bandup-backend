using System.Linq.Expressions;
using BandUp.Application.Common;
using BandUp.Application.Features.Billing.Purchases;
using BandUp.Domain.Billing;
using Microsoft.EntityFrameworkCore;

namespace BandUp.Infrastructure.Persistence.Queries.Billing;

public sealed class PurchaseOrderQueries(BandUpDbContext context) : IPurchaseOrderQueries
{
    public Task<PurchaseOrderDto?> GetAsync(Guid userId, Guid orderId, DateTimeOffset now, CancellationToken cancellationToken) =>
        context.PurchaseOrders.AsNoTracking().Where(order => order.UserId == userId && order.Id == orderId)
            .Select(Projection(now)).SingleOrDefaultAsync(cancellationToken);

    public Task<PagedResult<PurchaseOrderDto>> ListAsync(
        Guid userId, DateTimeOffset now, PageRequest page, CancellationToken cancellationToken) =>
        EfStoreOperations.ReadPageAsync(context.PurchaseOrders.AsNoTracking().Where(order => order.UserId == userId)
            .OrderByDescending(order => order.CreatedAt).ThenByDescending(order => order.Id).Select(Projection(now)), page, cancellationToken);

    private static Expression<Func<PurchaseOrder, PurchaseOrderDto>> Projection(DateTimeOffset now) => order => new(
        order.Id, order.RequestId, order.PackageId, order.PackageName, order.Credits, order.AmountMinor, order.Currency,
        order.Provider, order.PaymentStatus == PurchasePaymentStatus.Pending && now >= order.ExpiresAt
            ? PurchasePaymentStatus.Expired : order.PaymentStatus,
        order.FulfilledAt != null, order.CreatedAt, order.ExpiresAt, order.PaymentResolvedAt, order.FulfilledAt);
}
