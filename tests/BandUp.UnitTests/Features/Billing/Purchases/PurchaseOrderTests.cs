using BandUp.Domain.Billing;
using BandUp.Domain.Common;
using Shouldly;

namespace BandUp.UnitTests.Features.Billing.Purchases;

public sealed class PurchaseOrderTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 8, 0, 0, TimeSpan.Zero);
    private static readonly Guid UserId = Guid.Parse("10000000-0000-0000-0000-000000000001");
    private static readonly Guid PackageId = Guid.Parse("20000000-0000-0000-0000-000000000001");
    private const string Reference = "mock-payment-1";

    [Fact]
    public void BILL_01_Order_Keeps_The_Original_Package_And_Price()
    {
        CreditPackage package = Package();
        Guid requestId = Guid.CreateVersion7();
        PurchaseOrder order = PurchaseOrder.Create(UserId, requestId, package, "Mock", Now, Now.AddMinutes(15));

        _ = CreditPackage.Create(PackageId, "Replacement offer", 99, 9_999, "EUR");

        order.Id.ShouldNotBe(Guid.Empty);
        order.UserId.ShouldBe(UserId);
        order.RequestId.ShouldBe(requestId);
        order.PackageId.ShouldBe(PackageId);
        order.PackageName.ShouldBe("Starter");
        order.Credits.ShouldBe(10);
        order.AmountMinor.ShouldBe(500);
        order.Currency.ShouldBe("USD");
        order.Provider.ShouldBe("Mock");
        order.CreatedAt.ShouldBe(Now);
        order.UpdatedAt.ShouldBe(Now);
        order.ExpiresAt.ShouldBe(Now.AddMinutes(15));
        order.PaymentStatus.ShouldBe(PurchasePaymentStatus.Pending);
        order.PaymentReference.ShouldBeNull();
        order.PaymentResolvedAt.ShouldBeNull();
        order.FulfilledAt.ShouldBeNull();
        order.CreditLedgerEntryId.ShouldBeNull();
        order.IsFulfilled.ShouldBeFalse();
    }

    [Fact]
    public void BILL_01_Invalid_Ownership_And_Expiry_Cannot_Create_An_Order()
    {
        Guid requestId = Guid.CreateVersion7();
        Should.Throw<DomainException>(() => PurchaseOrder.Create(Guid.Empty, requestId, Package(), "Mock", Now, Now.AddMinutes(1)));
        Should.Throw<DomainException>(() => PurchaseOrder.Create(UserId, Guid.Empty, Package(), "Mock", Now, Now.AddMinutes(1)));
        Should.Throw<DomainException>(() => PurchaseOrder.Create(UserId, requestId, Package(), "Mock", Now, Now));
        Should.Throw<DomainException>(() => PurchaseOrder.Create(UserId, requestId, Package(), "Mock", Now, Now.AddTicks(-1)));
        Should.Throw<DomainException>(() => PurchaseOrder.Create(UserId, requestId, Package(), "Mock", Now.ToOffset(TimeSpan.FromHours(3)), Now.AddMinutes(1)));
        Should.Throw<DomainException>(() => PurchaseOrder.Create(UserId, requestId, Package(), "Mock", Now, Now.AddMinutes(1).ToOffset(TimeSpan.FromHours(3))));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(" Mock")]
    [InlineData("Mock/other")]
    [InlineData("Mock\n")]
    public void BILL_01_Provider_Identity_Must_Be_A_Bounded_Token(string provider)
    {
        Should.Throw<DomainException>(() => PurchaseOrder.Create(
            UserId, Guid.CreateVersion7(), Package(), provider, Now, Now.AddMinutes(15)));
    }

    [Fact]
    public void BILL_01_Overlong_Provider_And_Payment_References_Are_Rejected()
    {
        Should.Throw<DomainException>(() => PurchaseOrder.Create(UserId, Guid.CreateVersion7(), Package(),
            new string('x', PurchaseOrder.MaxProviderLength + 1), Now, Now.AddMinutes(15)));
        PurchaseOrder order = Order();
        Should.Throw<DomainException>(() => order.AttachPayment(new string('x', PurchaseOrder.MaxPaymentReferenceLength + 1), Now));
        order.PaymentReference.ShouldBeNull();
    }

    [Fact]
    public void BILL_02_Payment_Identity_Can_Be_Attached_Once_And_Replayed()
    {
        PurchaseOrder order = Order();
        order.AttachPayment(Reference, Now.AddSeconds(1)).ShouldBeTrue();
        order.AttachPayment(Reference, Now.AddSeconds(2)).ShouldBeFalse();
        order.UpdatedAt.ShouldBe(Now.AddSeconds(1));
        Should.Throw<DomainException>(() => order.AttachPayment("another-payment", Now.AddSeconds(2)));
        order.PaymentReference.ShouldBe(Reference);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(" payment")]
    [InlineData("payment ")]
    [InlineData("payment\nidentity")]
    public void BILL_02_Invalid_Payment_References_Do_Not_Mutate_The_Order(string reference)
    {
        PurchaseOrder order = Order();
        Should.Throw<DomainException>(() => order.AttachPayment(reference, Now));
        order.PaymentReference.ShouldBeNull();
        order.UpdatedAt.ShouldBe(Now);
    }

    [Theory]
    [InlineData("Other", Reference, 500, "USD")]
    [InlineData("Mock", "another-payment", 500, "USD")]
    [InlineData("Mock", Reference, 499, "USD")]
    [InlineData("Mock", Reference, 501, "USD")]
    [InlineData("Mock", Reference, 500, "EUR")]
    [InlineData("Mock", Reference, 500, "usd")]
    public void BILL_03_Mismatched_Provider_Evidence_Cannot_Confirm_A_Payment(
        string provider, string reference, long amount, string currency)
    {
        PurchaseOrder order = AttachedOrder();
        Should.Throw<DomainException>(() => order.RecordPaymentOutcome(
            provider, reference, amount, currency, PurchasePaymentStatus.Succeeded, Now.AddMinutes(1)));
        order.PaymentStatus.ShouldBe(PurchasePaymentStatus.Pending);
        order.PaymentResolvedAt.ShouldBeNull();
        order.IsFulfilled.ShouldBeFalse();
    }

    [Fact]
    public void BILL_03_A_Reference_Must_Be_Attached_Before_Confirming_A_Payment()
    {
        PurchaseOrder order = Order();
        Should.Throw<DomainException>(() => Resolve(order, PurchasePaymentStatus.Succeeded, Now));
        order.PaymentStatus.ShouldBe(PurchasePaymentStatus.Pending);
    }

    [Theory]
    [InlineData(PurchasePaymentStatus.Succeeded)]
    [InlineData(PurchasePaymentStatus.Failed)]
    [InlineData(PurchasePaymentStatus.Cancelled)]
    public void BILL_03_Terminal_Outcomes_Are_Idempotent_And_Cannot_Be_Replaced(PurchasePaymentStatus status)
    {
        PurchaseOrder order = AttachedOrder();
        DateTimeOffset resolvedAt = Now.AddMinutes(1);
        Resolve(order, status, resolvedAt).ShouldBeTrue();
        Resolve(order, status, Now.AddMinutes(30)).ShouldBeFalse();
        order.PaymentStatus.ShouldBe(status);
        order.PaymentResolvedAt.ShouldBe(resolvedAt);
        order.UpdatedAt.ShouldBe(resolvedAt);
        order.IsFulfilled.ShouldBeFalse();

        PurchasePaymentStatus conflicting = status == PurchasePaymentStatus.Succeeded
            ? PurchasePaymentStatus.Failed : PurchasePaymentStatus.Succeeded;
        Should.Throw<DomainException>(() => Resolve(order, conflicting, Now.AddMinutes(2)));
        Should.Throw<DomainException>(() => order.AttachPayment(Reference, Now.AddMinutes(2)));
        order.Expire(Now.AddHours(1)).ShouldBeFalse();
        order.PaymentStatus.ShouldBe(status);
    }

    [Theory]
    [InlineData(PurchasePaymentStatus.Pending)]
    [InlineData(PurchasePaymentStatus.Expired)]
    [InlineData((PurchasePaymentStatus)99)]
    public void BILL_03_Only_Explicit_Provider_Outcomes_Can_Be_Recorded(PurchasePaymentStatus status)
    {
        PurchaseOrder order = AttachedOrder();
        Should.Throw<DomainException>(() => Resolve(order, status, Now));
        order.PaymentStatus.ShouldBe(PurchasePaymentStatus.Pending);
    }

    [Fact]
    public void BILL_04_Expiry_Has_An_Exclusive_Payment_Deadline_And_Does_Not_Write_On_Read()
    {
        PurchaseOrder order = AttachedOrder();
        order.EffectivePaymentStatus(order.ExpiresAt.AddTicks(-1)).ShouldBe(PurchasePaymentStatus.Pending);
        order.EffectivePaymentStatus(order.ExpiresAt).ShouldBe(PurchasePaymentStatus.Expired);
        order.PaymentStatus.ShouldBe(PurchasePaymentStatus.Pending);
        order.PaymentResolvedAt.ShouldBeNull();
        order.Expire(order.ExpiresAt.AddTicks(-1)).ShouldBeFalse();
        Should.Throw<DomainException>(() => Resolve(order, PurchasePaymentStatus.Succeeded, order.ExpiresAt));
        Should.Throw<DomainException>(() => order.AttachPayment(Reference, order.ExpiresAt));
        order.Expire(order.ExpiresAt).ShouldBeTrue();
        order.Expire(order.ExpiresAt.AddSeconds(1)).ShouldBeFalse();
        order.PaymentStatus.ShouldBe(PurchasePaymentStatus.Expired);
        order.PaymentResolvedAt.ShouldBe(order.ExpiresAt);
        Should.Throw<DomainException>(() => Resolve(order, PurchasePaymentStatus.Succeeded, order.ExpiresAt.AddSeconds(1)));

        PurchaseOrder justInTime = AttachedOrder();
        Resolve(justInTime, PurchasePaymentStatus.Succeeded, justInTime.ExpiresAt.AddTicks(-1)).ShouldBeTrue();
    }

    [Fact]
    public void BILL_04_Non_Utc_And_Backwards_Transitions_Are_Rejected()
    {
        PurchaseOrder order = Order();
        Should.Throw<DomainException>(() => order.AttachPayment(Reference, Now.AddTicks(-1)));
        Should.Throw<DomainException>(() => order.AttachPayment(Reference, Now.ToOffset(TimeSpan.FromHours(3))));
        order.AttachPayment(Reference, Now.AddMinutes(1));
        Should.Throw<DomainException>(() => Resolve(order, PurchasePaymentStatus.Succeeded, Now));
        Should.Throw<DomainException>(() => order.Expire(Now));
        Should.Throw<DomainException>(() => order.EffectivePaymentStatus(Now.ToOffset(TimeSpan.FromHours(3))));
    }

    [Theory]
    [InlineData(PurchasePaymentStatus.Pending)]
    [InlineData(PurchasePaymentStatus.Failed)]
    [InlineData(PurchasePaymentStatus.Cancelled)]
    [InlineData(PurchasePaymentStatus.Expired)]
    public void BILL_05_Only_A_Successful_Payment_Can_Be_Fulfilled(PurchasePaymentStatus status)
    {
        PurchaseOrder order = AttachedOrder();
        if (status == PurchasePaymentStatus.Expired)
        {
            order.Expire(order.ExpiresAt);
        }
        else if (status != PurchasePaymentStatus.Pending)
        {
            Resolve(order, status, Now);
        }

        CreditLedgerEntry entry = Grant(order, Now.AddHours(1));
        Should.Throw<DomainException>(() => order.MarkFulfilled(entry, Now.AddHours(1)));
        order.IsFulfilled.ShouldBeFalse();
        order.CreditLedgerEntryId.ShouldBeNull();
    }

    [Theory]
    [InlineData("owner")]
    [InlineData("quantity")]
    [InlineData("direction")]
    [InlineData("reason")]
    [InlineData("reference")]
    [InlineData("early")]
    [InlineData("future")]
    public void BILL_05_Fulfillment_Requires_The_Exact_Purchase_Ledger_Movement(string mismatch)
    {
        PurchaseOrder order = AttachedOrder();
        Resolve(order, PurchasePaymentStatus.Succeeded, Now.AddMinutes(1));
        Guid owner = mismatch == "owner" ? Guid.CreateVersion7() : order.UserId;
        CreditAccount account = CreditAccount.Open(owner, 100, Now);
        DateTimeOffset entryAt = mismatch switch
        {
            "early" => Now,
            "future" => Now.AddMinutes(3),
            _ => Now.AddMinutes(2),
        };
        CreditLedgerEntry entry = account.RecordTransaction(
            mismatch == "quantity" ? 11 : 10,
            mismatch == "direction" ? CreditDelta.Charge : CreditDelta.Grant,
            mismatch == "reason" ? CreditLedgerEntry.AdminGrantReason : CreditLedgerEntry.PurchaseGrantReason,
            entryAt, mismatch == "reference" ? Guid.CreateVersion7() : order.Id);

        Should.Throw<DomainException>(() => order.MarkFulfilled(entry, Now.AddMinutes(2)));
        order.IsFulfilled.ShouldBeFalse();
        order.UpdatedAt.ShouldBe(Now.AddMinutes(1));
    }

    [Fact]
    public void BILL_05_Fulfillment_Can_Be_Retried_After_The_Payment_Deadline_Without_Changing_Its_Identity()
    {
        PurchaseOrder order = AttachedOrder();
        Resolve(order, PurchasePaymentStatus.Succeeded, Now.AddMinutes(1));
        DateTimeOffset fulfilledAt = Now.AddHours(1);
        CreditLedgerEntry entry = Grant(order, fulfilledAt);

        order.MarkFulfilled(entry, fulfilledAt).ShouldBeTrue();
        order.IsFulfilled.ShouldBeTrue();
        order.FulfilledAt.ShouldBe(fulfilledAt);
        order.CreditLedgerEntryId.ShouldBe(entry.Id);
        order.MarkFulfilled(entry, fulfilledAt.AddSeconds(1)).ShouldBeFalse();
        order.UpdatedAt.ShouldBe(fulfilledAt);
        Should.Throw<DomainException>(() => order.MarkFulfilled(Grant(order, fulfilledAt), fulfilledAt));
        order.CreditLedgerEntryId.ShouldBe(entry.Id);
        order.Expire(fulfilledAt).ShouldBeFalse();
    }

    private static CreditPackage Package() => CreditPackage.Create(PackageId, "Starter", 10, 500, "USD");

    private static PurchaseOrder Order() => PurchaseOrder.Create(
        UserId, Guid.CreateVersion7(), Package(), "Mock", Now, Now.AddMinutes(15));

    private static PurchaseOrder AttachedOrder()
    {
        PurchaseOrder order = Order();
        order.AttachPayment(Reference, Now);
        return order;
    }

    private static bool Resolve(PurchaseOrder order, PurchasePaymentStatus status, DateTimeOffset now) =>
        order.RecordPaymentOutcome("Mock", Reference, 500, "USD", status, now);

    private static CreditLedgerEntry Grant(PurchaseOrder order, DateTimeOffset now) =>
        CreditAccount.Open(order.UserId, 0, Now).RecordTransaction(
            order.Credits, CreditDelta.Grant, CreditLedgerEntry.PurchaseGrantReason, now, order.Id);
}
