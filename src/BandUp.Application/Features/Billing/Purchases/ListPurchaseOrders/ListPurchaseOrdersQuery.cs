using BandUp.Application.Abstractions;
using BandUp.Application.Common;

namespace BandUp.Application.Features.Billing.Purchases.ListPurchaseOrders;

public sealed record ListPurchaseOrdersQuery(PageRequest Page) : IQuery<PagedResult<PurchaseOrderDto>>;

public sealed class ListPurchaseOrdersHandler(PurchaseUserAccess access, IPurchaseOrderQueries orders, TimeProvider timeProvider)
    : IQueryHandler<ListPurchaseOrdersQuery, PagedResult<PurchaseOrderDto>>
{
    public async Task<Result<PagedResult<PurchaseOrderDto>>> HandleAsync(
        ListPurchaseOrdersQuery query, CancellationToken cancellationToken)
    {
        Result<Guid> user = await access.RequireAsync(cancellationToken);
        return user.IsFailure ? Result<PagedResult<PurchaseOrderDto>>.Failure(user.Error!)
            : Result<PagedResult<PurchaseOrderDto>>.Success(
                await orders.ListAsync(user.Value, timeProvider.GetUtcNow(), query.Page, cancellationToken));
    }
}
