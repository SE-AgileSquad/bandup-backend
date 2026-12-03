using BandUp.Application.Abstractions;
using BandUp.Application.Common;

namespace BandUp.Application.Features.Billing.Purchases.GetCreditBalance;

public sealed record GetCreditBalanceQuery : IQuery<CreditBalanceDto>;

public sealed class GetCreditBalanceHandler(PurchaseUserAccess access, ICreditQueries credits)
    : IQueryHandler<GetCreditBalanceQuery, CreditBalanceDto>
{
    public async Task<Result<CreditBalanceDto>> HandleAsync(GetCreditBalanceQuery query, CancellationToken cancellationToken)
    {
        Result<Guid> user = await access.RequireAsync(cancellationToken);
        if (user.IsFailure) { return Result<CreditBalanceDto>.Failure(user.Error!); }
        int? balance = await credits.GetBalanceAsync(user.Value, cancellationToken);
        return balance.HasValue ? Result<CreditBalanceDto>.Success(new(balance.Value))
            : Result<CreditBalanceDto>.Failure(PurchaseErrors.CreditAccountNotFound());
    }
}
