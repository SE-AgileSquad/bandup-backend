using BandUp.Application.Common;
using BandUp.Application.Features.Billing.Purchases;
using Microsoft.EntityFrameworkCore;

namespace BandUp.Infrastructure.Persistence.Queries.Billing;

public sealed class CreditQueries(BandUpDbContext context) : ICreditQueries
{
    public Task<int?> GetBalanceAsync(Guid userId, CancellationToken cancellationToken) =>
        context.CreditAccounts.AsNoTracking().Where(account => account.UserId == userId)
            .Select(account => (int?)account.Balance).SingleOrDefaultAsync(cancellationToken);

    public Task<PagedResult<CreditTransactionDto>> ListTransactionsAsync(
        Guid userId, PageRequest page, CancellationToken cancellationToken) =>
        EfStoreOperations.ReadPageAsync(context.CreditLedger.AsNoTracking().Where(entry => entry.UserId == userId)
            .OrderByDescending(entry => entry.CreatedAt).ThenByDescending(entry => entry.Id)
            .Select(entry => new CreditTransactionDto(entry.Id, entry.Delta, entry.Reason, entry.ReferenceId, entry.CreatedAt)),
            page, cancellationToken);
}
