using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Billing;
using BandUp.Application.Features.Billing.Purchases;
using BandUp.Application.Features.Billing.Purchases.CompleteMockPayment;
using BandUp.Application.Features.Identity;
using BandUp.Domain.Billing;
using BandUp.Domain.Common;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using Shouldly;

namespace BandUp.UnitTests.Features.Billing.Purchases;

public sealed class PurchaseCompletionTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 9, 0, 0, TimeSpan.Zero);
    private readonly FakeTimeProvider _clock = new(Now);
    private readonly ICreditAccountRepository _accounts = Substitute.For<ICreditAccountRepository>();
    private readonly ICreditLedgerRepository _ledger = Substitute.For<ICreditLedgerRepository>();
    private readonly PurchaseOrder _order;
    private readonly CreditAccount _account;
    private CreditLedgerEntry? _grant;

    public PurchaseCompletionTests()
    {
        Guid owner = Guid.NewGuid();
        _order = PurchaseOrder.Create(owner, Guid.NewGuid(), CreditPackage.Create(Guid.NewGuid(), "Starter", 10, 500, "USD"),
            "Mock", Now, Now.AddMinutes(15));
        _order.AttachPayment("mock-reference", Now);
        _account = CreditAccount.Open(owner, 3, Now);
        _accounts.FindByUserIdForUpdateAsync(owner, Arg.Any<CancellationToken>()).Returns(_account);
        _ledger.FindPurchaseGrantAsync(_order.Id, Arg.Any<CancellationToken>()).Returns(_ => _grant);
        _ledger.AddAsync(Arg.Any<CreditLedgerEntry>(), Arg.Any<CancellationToken>())
            .Returns(call => { _grant = call.Arg<CreditLedgerEntry>(); return Task.CompletedTask; });
    }

    [Fact]
    public async Task BILL_05_Success_Grants_Once_And_Replay_After_Spending_Does_Not_Restore_Credits()
    {
        PurchasePaymentProcessor processor = Processor();
        var result = await processor.ApplyAsync(_order, Evidence(), CancellationToken.None);
        result.Value.IsFulfilled.ShouldBeTrue();
        _account.Balance.ShouldBe(13);
        _grant!.Reason.ShouldBe(CreditLedgerEntry.PurchaseGrantReason);
        _grant.ReferenceId.ShouldBe(_order.Id);
        _order.CreditLedgerEntryId.ShouldBe(_grant.Id);
        _account.RecordTransaction(2, CreditDelta.Charge, CreditLedgerEntry.AdminAdjustReason, Now);
        _clock.Advance(TimeSpan.FromHours(1));
        var replay = await processor.ApplyAsync(_order, Evidence(), CancellationToken.None);
        replay.Value.ShouldBe(result.Value);
        _account.Balance.ShouldBe(11);
        await _ledger.Received(1).AddAsync(Arg.Any<CreditLedgerEntry>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("order")]
    [InlineData("provider")]
    [InlineData("reference")]
    [InlineData("amount")]
    [InlineData("currency")]
    [InlineData("pending")]
    [InlineData("expired")]
    [InlineData("undefined")]
    public async Task BILL_03_Unmatched_Or_Unresolved_Evidence_Cannot_Change_The_Order_Or_Credits(string mismatch)
    {
        VerifiedPayment evidence = mismatch switch
        {
            "order" => Evidence() with { OrderId = Guid.NewGuid() },
            "provider" => Evidence() with { Provider = "Other" },
            "reference" => Evidence() with { PaymentReference = "other" },
            "amount" => Evidence() with { AmountMinor = 1 },
            "currency" => Evidence() with { Currency = "EUR" },
            "pending" => Evidence() with { Status = PurchasePaymentStatus.Pending },
            "expired" => Evidence() with { Status = PurchasePaymentStatus.Expired },
            _ => Evidence() with { Status = (PurchasePaymentStatus)999 },
        };
        var result = await Processor().ApplyAsync(_order, evidence, CancellationToken.None);
        result.Error!.Code.ShouldBe("PAYMENT_VERIFICATION_FAILED");
        _order.PaymentStatus.ShouldBe(PurchasePaymentStatus.Pending);
        _account.Balance.ShouldBe(3);
        await _ledger.DidNotReceive().AddAsync(Arg.Any<CreditLedgerEntry>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(PurchasePaymentStatus.Failed)]
    [InlineData(PurchasePaymentStatus.Cancelled)]
    public async Task BILL_03_Failure_And_Cancellation_Are_Replayable_But_Cannot_Be_Changed_To_Success(PurchasePaymentStatus status)
    {
        PurchasePaymentProcessor processor = Processor();
        var result = await processor.ApplyAsync(_order, Evidence() with { Status = status }, CancellationToken.None);
        result.Value.IsFulfilled.ShouldBeFalse();
        _clock.Advance(TimeSpan.FromHours(1));
        (await processor.ApplyAsync(_order, Evidence() with { Status = status }, CancellationToken.None)).Value.ShouldBe(result.Value);
        (await processor.ApplyAsync(_order, Evidence(), CancellationToken.None)).Error!.Code.ShouldBe("PURCHASE_ORDER_CLOSED");
        _account.Balance.ShouldBe(3);
        _grant.ShouldBeNull();
    }

    [Fact]
    public async Task BILL_04_An_Expired_Pending_Order_Does_Not_Record_Success()
    {
        _clock.Advance(TimeSpan.FromMinutes(15));
        (await Processor().ApplyAsync(_order, Evidence(), CancellationToken.None)).Error!.Code.ShouldBe("PURCHASE_ORDER_EXPIRED");
        _order.PaymentStatus.ShouldBe(PurchasePaymentStatus.Pending);
        _grant.ShouldBeNull();
    }

    [Fact]
    public async Task BILL_05_An_Existing_Grant_Repairs_The_Fulfillment_Link_Without_Another_Balance_Change()
    {
        _order.RecordPaymentOutcome("Mock", "mock-reference", 500, "USD", PurchasePaymentStatus.Succeeded, Now);
        _grant = _account.RecordTransaction(10, CreditDelta.Grant, CreditLedgerEntry.PurchaseGrantReason, Now, _order.Id);
        _clock.Advance(TimeSpan.FromHours(1));
        var result = await Processor().ApplyAsync(_order, Evidence(), CancellationToken.None);
        result.Value.IsFulfilled.ShouldBeTrue();
        _account.Balance.ShouldBe(13);
        _order.CreditLedgerEntryId.ShouldBe(_grant.Id);
        await _ledger.DidNotReceive().AddAsync(Arg.Any<CreditLedgerEntry>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task BILL_05_Invalid_Prior_Ledger_Data_Is_An_Invariant_Failure_And_Never_Regranted()
    {
        _grant = _account.RecordTransaction(1, CreditDelta.Grant, CreditLedgerEntry.PurchaseGrantReason, Now, _order.Id);
        await Should.ThrowAsync<DomainException>(() => Processor().ApplyAsync(_order, Evidence(), CancellationToken.None));
        _account.Balance.ShouldBe(4);
        _order.IsFulfilled.ShouldBeFalse();
        await _ledger.DidNotReceive().AddAsync(Arg.Any<CreditLedgerEntry>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task BILL_05_Balance_Overflow_Is_An_Expected_Error_Before_Any_Grant()
    {
        _accounts.FindByUserIdForUpdateAsync(_order.UserId, Arg.Any<CancellationToken>())
            .Returns(CreditAccount.Open(_order.UserId, int.MaxValue, Now));
        (await Processor().ApplyAsync(_order, Evidence(), CancellationToken.None)).Error!.Code.ShouldBe("CREDIT_BALANCE_LIMIT");
        _grant.ShouldBeNull();
        _order.IsFulfilled.ShouldBeFalse();
        // The command transaction rolls back the staged payment transition (covered against PostgreSQL).
    }

    [Theory]
    [InlineData(9, false)]
    [InlineData(10, true)]
    public async Task BILL_05_Purchase_Grants_Preserve_Pending_Writing_Refund_Capacity(int headroom, bool succeeds)
    {
        CreditAccount account = CreditAccount.Open(_order.UserId, int.MaxValue - headroom, Now);
        _accounts.FindByUserIdForUpdateAsync(_order.UserId, Arg.Any<CancellationToken>()).Returns(account);
        _accounts.LockAsync(_order.UserId, Arg.Any<CancellationToken>()).Returns(account);
        CreditService writingCredits = new(_accounts, Substitute.For<ICreditLedgerRepository>(), _clock);
        (await writingCredits.ChargeWritingAsync(_order.UserId, Guid.NewGuid(), CancellationToken.None))
            .IsSuccess.ShouldBeTrue();
        int balanceBeforePurchase = account.Balance;

        var result = await Processor().ApplyAsync(_order, Evidence(), CancellationToken.None);

        account.ReservedRefundCapacity.ShouldBe(1);
        if (succeeds)
        {
            result.Value.IsFulfilled.ShouldBeTrue();
            account.Balance.ShouldBe(int.MaxValue - 1);
        }
        else
        {
            result.Error!.Code.ShouldBe("CREDIT_BALANCE_LIMIT");
            account.Balance.ShouldBe(balanceBeforePurchase);
            _grant.ShouldBeNull();
            _order.IsFulfilled.ShouldBeFalse();
            await _ledger.DidNotReceive().AddAsync(Arg.Any<CreditLedgerEntry>(), Arg.Any<CancellationToken>());
        }
    }

    [Fact]
    public async Task BILL_03_Completion_Locks_Account_Before_Order_And_Verifies_Through_The_Gateway()
    {
        var (handler, gateway, simulator, steps) = Handler();
        var result = await handler.HandleAsync(new(_order.Id, MockPaymentOutcome.Succeeded), CancellationToken.None);
        result.Value.IsFulfilled.ShouldBeTrue();
        steps.Take(2).ShouldBe(["account", "order"]);
        Received.InOrder(() =>
        {
            simulator.StageAsync(Arg.Any<PaymentVerificationRequest>(), MockPaymentOutcome.Succeeded, CancellationToken.None);
            gateway.VerifyAsync(Arg.Any<PaymentVerificationRequest>(), CancellationToken.None);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BILL_04_Expiry_While_Awaiting_Verification_Is_Rechecked(bool gatewayReturnsExpired)
    {
        var (handler, gateway, _, _) = Handler();
        gateway.VerifyAsync(Arg.Any<PaymentVerificationRequest>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            _clock.Advance(TimeSpan.FromMinutes(15));
            return Result<VerifiedPayment>.Success(Evidence() with
            { Status = gatewayReturnsExpired ? PurchasePaymentStatus.Expired : PurchasePaymentStatus.Succeeded });
        });
        var result = await handler.HandleAsync(new(_order.Id, MockPaymentOutcome.Succeeded), CancellationToken.None);
        result.Error!.Code.ShouldBe("PURCHASE_ORDER_EXPIRED");
        _order.PaymentStatus.ShouldBe(PurchasePaymentStatus.Pending);
        _account.Balance.ShouldBe(3);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BILL_03_Simulator_Or_Verification_Failure_Leaves_The_Order_Untouched(bool failVerification)
    {
        var (handler, gateway, simulator, _) = Handler();
        if (failVerification)
        {
            gateway.VerifyAsync(Arg.Any<PaymentVerificationRequest>(), Arg.Any<CancellationToken>())
                .Returns(Result<VerifiedPayment>.Failure(PurchaseErrors.GatewayUnavailable()));
        }
        else
        {
            simulator.StageAsync(Arg.Any<PaymentVerificationRequest>(), Arg.Any<MockPaymentOutcome>(), Arg.Any<CancellationToken>())
                .Returns(Result.Failure(PurchaseErrors.GatewayUnavailable()));
        }
        (await handler.HandleAsync(new(_order.Id, MockPaymentOutcome.Succeeded), CancellationToken.None))
            .Error!.Code.ShouldBe("PAYMENT_GATEWAY_UNAVAILABLE");
        _order.PaymentStatus.ShouldBe(PurchasePaymentStatus.Pending);
        _account.Balance.ShouldBe(3);
    }

    private PurchasePaymentProcessor Processor() => new(new CreditService(_accounts, _ledger, _clock), _clock);
    private VerifiedPayment Evidence() => new(_order.Id, "Mock", "mock-reference", 500, "USD", PurchasePaymentStatus.Succeeded);

    private (CompleteMockPaymentHandler Handler, IPaymentGateway Gateway, IMockPaymentSimulator Simulator, List<string> Steps) Handler()
    {
        var current = Substitute.For<ICurrentUser>();
        current.IsAuthenticated.Returns(true);
        current.UserId.Returns(_order.UserId);
        var users = Substitute.For<IUserRepository>();
        users.IsActiveAsync(_order.UserId, Arg.Any<CancellationToken>()).Returns(true);
        var orders = Substitute.For<IPurchaseOrderRepository>();
        List<string> steps = [];
        _accounts.FindByUserIdForUpdateAsync(_order.UserId, Arg.Any<CancellationToken>())
            .Returns(_ => { steps.Add("account"); return _account; });
        orders.FindForUpdateAsync(_order.UserId, _order.Id, Arg.Any<CancellationToken>())
            .Returns(_ => { steps.Add("order"); return _order; });
        var simulator = Substitute.For<IMockPaymentSimulator>();
        simulator.StageAsync(Arg.Any<PaymentVerificationRequest>(), Arg.Any<MockPaymentOutcome>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());
        var gateway = Substitute.For<IPaymentGateway>();
        gateway.Provider.Returns("Mock");
        gateway.VerifyAsync(Arg.Any<PaymentVerificationRequest>(), Arg.Any<CancellationToken>())
            .Returns(Result<VerifiedPayment>.Success(Evidence()));
        return (new(new(current, users), _accounts, orders, simulator, gateway, Processor(), _clock), gateway, simulator, steps);
    }
}
