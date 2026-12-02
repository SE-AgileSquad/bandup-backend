using BandUp.Application.Abstractions;

namespace BandUp.Application.Features.Billing.Purchases.CreatePurchaseOrder;

public sealed record CreatePurchaseOrderCommand(Guid PackageId, Guid RequestId) : ICommand<CreatePurchaseOrderResult>;
