using BandUp.Domain.Billing;
using BandUp.Domain.Common;
using Shouldly;

namespace BandUp.UnitTests.Features.Billing.Purchases;

public sealed class CreditPackageTests
{
    private static readonly Guid PackageId = Guid.Parse("20000000-0000-0000-0000-000000000001");

    [Fact]
    public void BILL_01_Package_Normalizes_Configured_Text_And_Keeps_Integer_Minor_Units()
    {
        CreditPackage package = CreditPackage.Create(PackageId, "  Starter  ", 10, 500, " usd ");
        package.Name.ShouldBe("Starter");
        package.Currency.ShouldBe("USD");
        package.AmountMinor.ShouldBe(500);
        package.ShouldBe(CreditPackage.Create(PackageId, "Starter", 10, 500, "USD"));
        package.ShouldNotBe(CreditPackage.Create(PackageId, "Starter", 10, 600, "USD"));
    }

    [Theory]
    [InlineData(0, 500)]
    [InlineData(-1, 500)]
    [InlineData(10, 0)]
    [InlineData(10, -1)]
    public void BILL_01_Zero_Or_Negative_Packages_And_Prices_Are_Rejected(int credits, long amount)
    {
        Should.Throw<DomainException>(() => CreditPackage.Create(PackageId, "Starter", credits, amount, "USD"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("US")]
    [InlineData("USDD")]
    [InlineData("U5D")]
    [InlineData("ＵＳＤ")]
    public void BILL_01_Currency_Uses_An_Explicit_Three_Letter_Code(string currency)
    {
        Should.Throw<DomainException>(() => CreditPackage.Create(PackageId, "Starter", 10, 500, currency));
    }

    [Fact]
    public void BILL_01_Missing_Identity_And_Invalid_Names_Are_Rejected()
    {
        Should.Throw<DomainException>(() => CreditPackage.Create(Guid.Empty, "Starter", 10, 500, "USD"));
        Should.Throw<DomainException>(() => CreditPackage.Create(PackageId, " ", 10, 500, "USD"));
        Should.Throw<DomainException>(() => CreditPackage.Create(PackageId, "Starter\npackage", 10, 500, "USD"));
        Should.Throw<DomainException>(() => CreditPackage.Create(PackageId,
            new string('x', CreditPackage.MaxNameLength + 1), 10, 500, "USD"));
    }
}
