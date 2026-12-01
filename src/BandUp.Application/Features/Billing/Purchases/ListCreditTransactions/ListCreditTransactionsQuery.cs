using BandUp.Application.Abstractions;
using BandUp.Application.Common;

namespace BandUp.Application.Features.Billing.Purchases.ListCreditTransactions;

public sealed record ListCreditTransactionsQuery(PageRequest Page) : IQuery<PagedResult<CreditTransactionDto>>;

public sealed class ListCreditTransactionsHandler(PurchaseUserAccess access, ICreditQueries credits)
    : IQueryHandler<ListCreditTransactionsQuery, PagedResult<CreditTransactionDto>>
{
    public async Task<Result<PagedResult<CreditTransactionDto>>> HandleAsync(
        ListCreditTransactionsQuery query, CancellationToken cancellationToken)
    {
        Result<Guid> user = await access.RequireAsync(cancellationToken);
        if (user.IsFailure) { return Result<PagedResult<CreditTransactionDto>>.Failure(user.Error!); }
        if (await credits.GetBalanceAsync(user.Value, cancellationToken) is null)
        {
            return Result<PagedResult<CreditTransactionDto>>.Failure(PurchaseErrors.CreditAccountNotFound());
        }
        return Result<PagedResult<CreditTransactionDto>>.Success(
            await credits.ListTransactionsAsync(user.Value, query.Page, cancellationToken));
    }
}
