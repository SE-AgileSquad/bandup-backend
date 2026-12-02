using BandUp.Application.Abstractions;
using BandUp.Application.Common;

namespace BandUp.Application.Features.Billing.Purchases.GetPurchaseOrder;

public sealed record GetPurchaseOrderQuery(Guid OrderId) : IQuery<PurchaseOrderDto>;

public sealed class GetPurchaseOrderHandler(PurchaseUserAccess access, IPurchaseOrderQueries orders, TimeProvider timeProvider)
    : IQueryHandler<GetPurchaseOrderQuery, PurchaseOrderDto>
{
    public async Task<Result<PurchaseOrderDto>> HandleAsync(GetPurchaseOrderQuery query, CancellationToken cancellationToken)
    {
        Result<Guid> user = await access.RequireAsync(cancellationToken);
        if (user.IsFailure) { return Result<PurchaseOrderDto>.Failure(user.Error!); }
        PurchaseOrderDto? order = await orders.GetAsync(user.Value, query.OrderId, timeProvider.GetUtcNow(), cancellationToken);
        return order is null ? Result<PurchaseOrderDto>.Failure(PurchaseErrors.OrderNotFound())
            : Result<PurchaseOrderDto>.Success(order);
    }
}
