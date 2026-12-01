using BandUp.Application.Abstractions;
using BandUp.Application.Common;

namespace BandUp.Application.Features.Billing.Purchases.ListCreditPackages;

public sealed record ListCreditPackagesQuery : IQuery<IReadOnlyList<CreditPackageDto>>;

public sealed class ListCreditPackagesHandler(PurchaseUserAccess access, ICreditPackageCatalog catalog)
    : IQueryHandler<ListCreditPackagesQuery, IReadOnlyList<CreditPackageDto>>
{
    public async Task<Result<IReadOnlyList<CreditPackageDto>>> HandleAsync(
        ListCreditPackagesQuery query, CancellationToken cancellationToken)
    {
        Result<Guid> user = await access.RequireAsync(cancellationToken);
        if (user.IsFailure) { return Result<IReadOnlyList<CreditPackageDto>>.Failure(user.Error!); }
        var packages = await catalog.ListAsync(cancellationToken);
        return Result<IReadOnlyList<CreditPackageDto>>.Success(packages.Select(CreditPackageDto.From).ToArray());
    }
}
