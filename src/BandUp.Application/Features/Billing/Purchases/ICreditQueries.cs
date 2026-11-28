using BandUp.Application.Common;

namespace BandUp.Application.Features.Billing.Purchases;

/// <summary>Learner projections scoped to a server-selected owner, without internal admin metadata.</summary>
public interface ICreditQueries
{
    Task<int?> GetBalanceAsync(Guid userId, CancellationToken cancellationToken);

    Task<PagedResult<CreditTransactionDto>> ListTransactionsAsync(
        Guid userId, PageRequest page, CancellationToken cancellationToken);
}
