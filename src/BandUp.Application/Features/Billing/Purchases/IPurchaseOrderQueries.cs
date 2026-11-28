using BandUp.Application.Common;

namespace BandUp.Application.Features.Billing.Purchases;

/// <summary>Owner-scoped projections. Pending rows past their deadline project as expired without writing.</summary>
public interface IPurchaseOrderQueries
{
    Task<PurchaseOrderDto?> GetAsync(Guid userId, Guid orderId, DateTimeOffset now, CancellationToken cancellationToken);

    Task<PagedResult<PurchaseOrderDto>> ListAsync(
        Guid userId, DateTimeOffset now, PageRequest page, CancellationToken cancellationToken);
}
