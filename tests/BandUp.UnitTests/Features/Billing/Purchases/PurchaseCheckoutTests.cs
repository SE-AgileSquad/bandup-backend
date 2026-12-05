using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Billing.Purchases;
using BandUp.Application.Features.Billing.Purchases.CreatePurchaseOrder;
using BandUp.Application.Features.Identity;
using BandUp.Domain.Billing;
using BandUp.Infrastructure.Billing;
using BandUp.Infrastructure.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using Shouldly;

namespace BandUp.UnitTests.Features.Billing.Purchases;

public sealed class PurchaseCheckoutTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 9, 0, 0, TimeSpan.Zero);
    private readonly Guid _userId = Guid.NewGuid();
    private readonly Guid _packageId = Guid.NewGuid();
    private readonly ICurrentUser _current = Substitute.For<ICurrentUser>();
    private readonly IUserRepository _users = Substitute.For<IUserRepository>();
    private readonly ICreditAccountRepository _accounts = Substitute.For<ICreditAccountRepository>();
    private readonly IPurchaseOrderRepository _orders = Substitute.For<IPurchaseOrderRepository>();
    private readonly ICreditPackageCatalog _catalog = Substitute.For<ICreditPackageCatalog>();
    private readonly IPaymentGateway _gateway = Substitute.For<IPaymentGateway>();
    private readonly FakeTimeProvider _clock = new(Now);

    public PurchaseCheckoutTests()
    {
        _current.IsAuthenticated.Returns(true);
        _current.UserId.Returns(_userId);
        _users.IsActiveAsync(_userId, Arg.Any<CancellationToken>()).Returns(true);
        _accounts.FindByUserIdForUpdateAsync(_userId, Arg.Any<CancellationToken>())
            .Returns(CreditAccount.Open(_userId, 3, Now));
        _catalog.FindAsync(_packageId, Arg.Any<CancellationToken>())
            .Returns(CreditPackage.Create(_packageId, "Starter", 10, 500, "USD"));
        _gateway.Provider.Returns("Mock");
        _gateway.StartCheckoutAsync(Arg.Any<PaymentCheckoutRequest>(), Arg.Any<CancellationToken>())
            .Returns(call => Result<PaymentCheckout>.Success(new("mock-reference", null, call.Arg<PaymentCheckoutRequest>().ExpiresAt)));
    }

    [Fact]
    public async Task BILL_02_Creation_Locks_Before_Replay_Lookup_And_Does_Not_Grant_Credits()
    {
        Guid requestId = Guid.NewGuid();
        var result = await Handler().HandleAsync(new(_packageId, requestId), CancellationToken.None);
        result.IsSuccess.ShouldBeTrue();
        result.Value.IsReplay.ShouldBeFalse();
        result.Value.Order.AmountMinor.ShouldBe(500);
        result.Value.Order.ExpiresAt.ShouldBe(Now.AddMinutes(15));
        result.Value.Order.IsFulfilled.ShouldBeFalse();
        result.Value.Checkout!.CheckoutUrl.ShouldBeNull();
        Received.InOrder(() =>
        {
            _accounts.FindByUserIdForUpdateAsync(_userId, CancellationToken.None);
            _orders.FindByRequestIdAsync(_userId, requestId, CancellationToken.None);
            _orders.AddAsync(Arg.Is<PurchaseOrder>(order => order.RequestId == requestId && order.PaymentReference == "mock-reference"), CancellationToken.None);
        });
        (await _accounts.FindByUserIdForUpdateAsync(_userId, CancellationToken.None))!.Balance.ShouldBe(3);
    }

    [Fact]
    public async Task BILL_02_Replay_Uses_The_Original_Snapshot_Even_When_The_Offer_Disappeared()
    {
        PurchaseOrder existing = Existing();
        _orders.FindByRequestIdAsync(_userId, existing.RequestId, Arg.Any<CancellationToken>()).Returns(existing);
        _catalog.FindAsync(_packageId, Arg.Any<CancellationToken>()).Returns((CreditPackage?)null);
        var result = await Handler().HandleAsync(new(_packageId, existing.RequestId), CancellationToken.None);
        result.Value.IsReplay.ShouldBeTrue();
        result.Value.Order.Id.ShouldBe(existing.Id);
        result.Value.Order.ExpiresAt.ShouldBe(existing.ExpiresAt);
        result.Value.Order.AmountMinor.ShouldBe(500);
        await _catalog.DidNotReceive().FindAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
        await _orders.DidNotReceive().AddAsync(Arg.Any<PurchaseOrder>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task BILL_02_Closed_Replays_Return_The_Order_Without_Starting_Checkout()
    {
        PurchaseOrder existing = Existing();
        _orders.FindByRequestIdAsync(_userId, existing.RequestId, Arg.Any<CancellationToken>()).Returns(existing);
        _clock.Advance(TimeSpan.FromMinutes(15));
        var result = await Handler().HandleAsync(new(_packageId, existing.RequestId), CancellationToken.None);
        result.Value.Order.PaymentStatus.ShouldBe(PurchasePaymentStatus.Expired);
        result.Value.Checkout.ShouldBeNull();
        await _gateway.DidNotReceive().StartCheckoutAsync(Arg.Any<PaymentCheckoutRequest>(), Arg.Any<CancellationToken>());
        var conflict = await Handler().HandleAsync(new(Guid.NewGuid(), existing.RequestId), CancellationToken.None);
        conflict.Error!.Code.ShouldBe("PURCHASE_REQUEST_CONFLICT");
    }

    [Fact]
    public async Task BILL_02_A_Checkout_Failure_Or_Mismatched_Reference_Does_Not_Stage_An_Order()
    {
        _gateway.StartCheckoutAsync(Arg.Any<PaymentCheckoutRequest>(), Arg.Any<CancellationToken>())
            .Returns(Result<PaymentCheckout>.Failure(PurchaseErrors.GatewayUnavailable()));
        (await Handler().HandleAsync(new(_packageId, Guid.NewGuid()), CancellationToken.None)).Error!.Type.ShouldBe(ErrorType.Unavailable);
        _gateway.StartCheckoutAsync(Arg.Any<PaymentCheckoutRequest>(), Arg.Any<CancellationToken>())
            .Returns(Result<PaymentCheckout>.Success(new(" ", null, Now.AddMinutes(15))));
        (await Handler().HandleAsync(new(_packageId, Guid.NewGuid()), CancellationToken.None)).Error!.Code.ShouldBe("PAYMENT_VERIFICATION_FAILED");
        await _orders.DidNotReceive().AddAsync(Arg.Any<PurchaseOrder>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task BILL_02_No_Account_And_Unknown_Packages_Are_Expected_Failures()
    {
        _accounts.FindByUserIdForUpdateAsync(_userId, Arg.Any<CancellationToken>()).Returns((CreditAccount?)null);
        (await Handler().HandleAsync(new(_packageId, Guid.NewGuid()), CancellationToken.None)).Error!.Code.ShouldBe("CREDIT_ACCOUNT_NOT_FOUND");
        _accounts.FindByUserIdForUpdateAsync(_userId, Arg.Any<CancellationToken>()).Returns(CreditAccount.Open(_userId, 3, Now));
        (await Handler().HandleAsync(new(Guid.NewGuid(), Guid.NewGuid()), CancellationToken.None)).Error!.Code.ShouldBe("CREDIT_PACKAGE_NOT_FOUND");
        await _gateway.DidNotReceive().StartCheckoutAsync(Arg.Any<PaymentCheckoutRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task BILL_02_Anonymous_And_Inactive_Users_Cannot_Start_Purchases()
    {
        _current.IsAuthenticated.Returns(false);
        (await Handler().HandleAsync(new(_packageId, Guid.NewGuid()), CancellationToken.None)).Error!.Type.ShouldBe(ErrorType.Unauthorized);
        _current.IsAuthenticated.Returns(true);
        _users.IsActiveAsync(_userId, Arg.Any<CancellationToken>()).Returns(false);
        (await Handler().HandleAsync(new(_packageId, Guid.NewGuid()), CancellationToken.None)).Error!.Type.ShouldBe(ErrorType.Forbidden);
        await _accounts.DidNotReceive().FindByUserIdForUpdateAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("Production", true, false, false)]
    [InlineData("Staging", true, false, false)]
    [InlineData("Production", true, true, true)]
    [InlineData("Staging", true, true, true)]
    [InlineData("Development", true, false, true)]
    [InlineData("Testing", true, false, true)]
    [InlineData("Production", false, false, true)]
    [InlineData("Production", false, true, true)]
    public void BILL_02_Mock_Configuration_Is_Explicitly_Gated_By_Environment(
        string name, bool enabled, bool allowMock, bool valid)
    {
        IHostEnvironment host = Substitute.For<IHostEnvironment>();
        host.EnvironmentName.Returns(name);
        new CreditPurchaseSettingsValidator(host).Validate(null,
            new CreditPurchaseSettings { Enabled = enabled, AllowMockInProduction = allowMock }).Succeeded.ShouldBe(valid);
    }

    [Fact]
    public void BILL_02_Mock_Opt_In_Does_Not_Allow_An_Unsupported_Provider()
    {
        IHostEnvironment host = Substitute.For<IHostEnvironment>();
        host.EnvironmentName.Returns("Production");
        CreditPurchaseSettings settings = new() { Enabled = true, AllowMockInProduction = true, Provider = "Unknown" };

        new CreditPurchaseSettingsValidator(host).Validate(null, settings).Failed.ShouldBeTrue();
    }

    [Fact]
    public void BILL_02_Configuration_Rejects_Invalid_Lifetimes_Providers_Prices_Currencies_And_Duplicate_Ids()
    {
        IHostEnvironment host = Substitute.For<IHostEnvironment>();
        host.EnvironmentName.Returns("Development");
        CreditPurchaseSettingsValidator validator = new(host);
        CreditPurchaseSettings settings = new() { Enabled = true, OrderLifetimeMinutes = 0, Provider = "Unknown" };
        validator.Validate(null, settings).Failures!.Count().ShouldBe(2);
        settings.OrderLifetimeMinutes = 15;
        settings.Provider = "Mock";
        settings.Packages = [new() { Id = _packageId, Name = "Starter", Credits = 10, AmountMinor = 500 }];
        validator.Validate(null, settings).Succeeded.ShouldBeTrue();
        settings.Packages[0].AmountMinor = 0;
        validator.Validate(null, settings).Failed.ShouldBeTrue();
        settings.Packages[0].AmountMinor = 500;
        settings.Packages[0].Currency = "EUR";
        validator.Validate(null, settings).Failed.ShouldBeTrue();
        settings.Packages[0].Currency = "USD";
        settings.Packages.Add(settings.Packages[0]);
        validator.Validate(null, settings).Failed.ShouldBeTrue();
        new CreditPurchaseSettingsValidator().Validate(null, settings).Failed.ShouldBeTrue();
    }

    [Fact]
    public async Task BILL_02_Catalog_Hides_Disabled_Packages_And_Observes_Cancellation()
    {
        CreditPurchaseSettings settings = new() { Enabled = true, Packages = [
            new() { Id = _packageId, Name = "Starter", Credits = 10, AmountMinor = 500 },
            new() { Id = Guid.NewGuid(), Name = "Old", Credits = 20, AmountMinor = 900, Enabled = false }] };
        ConfiguredCreditPackageCatalog catalog = new(Options.Create(settings));
        (await catalog.ListAsync(CancellationToken.None)).Count.ShouldBe(1);
        (await catalog.FindAsync(settings.Packages[1].Id, CancellationToken.None)).ShouldBeNull();
        settings.Enabled = false;
        (await catalog.ListAsync(CancellationToken.None)).ShouldBeEmpty();
        await Should.ThrowAsync<OperationCanceledException>(() => catalog.ListAsync(new CancellationToken(true)));
    }

    private PurchaseOrder Existing()
    {
        PurchaseOrder order = PurchaseOrder.Create(_userId, Guid.NewGuid(), CreditPackage.Create(_packageId, "Starter", 10, 500, "USD"),
            "Mock", Now, Now.AddMinutes(15));
        order.AttachPayment("mock-reference", Now);
        return order;
    }

    private CreatePurchaseOrderHandler Handler() => new(new PurchaseUserAccess(_current, _users),
        _accounts, _orders, _catalog, _gateway, new CreditPurchasePolicy(15), _clock);
}
