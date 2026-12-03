using BandUp.Domain.Billing;

namespace BandUp.Application.Features.Billing.Purchases;

public interface IPurchaseOrderRepository
{
    /// <summary>Stage an insert. Persistence must enforce uniqueness of (UserId, RequestId).</summary>
    Task AddAsync(PurchaseOrder order, CancellationToken cancellationToken);

    Task<PurchaseOrder?> FindByRequestIdAsync(Guid userId, Guid requestId, CancellationToken cancellationToken);

    /// <summary>Return only the owner's order under a write lock within the command transaction.</summary>
    Task<PurchaseOrder?> FindForUpdateAsync(Guid userId, Guid orderId, CancellationToken cancellationToken);
}
