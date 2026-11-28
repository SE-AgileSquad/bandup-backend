using System.Text.Json;
using BandUp.Application;
using BandUp.Application.Common;
using BandUp.Application.Features.Billing.Purchases;
using BandUp.Application.Features.Billing.Purchases.CompleteMockPayment;
using BandUp.Application.Features.Billing.Purchases.CreatePurchaseOrder;
using BandUp.Domain.Billing;
using BandUp.Infrastructure;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace BandUp.UnitTests.Features.Billing.Purchases;

public sealed class PurchaseContractTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 8, 0, 0, TimeSpan.Zero);
    private static readonly Guid PackageId = Guid.Parse("20000000-0000-0000-0000-000000000001");

    [Theory]
    [InlineData(1)]
    [InlineData(15)]
    [InlineData(30)]
    [InlineData(60)]
    public void BILL_01_Expiry_Comes_From_The_Supplied_Policy_And_Server_Time(int minutes)
    {
        CreditPurchasePolicy policy = new(minutes);
        policy.OrderLifetime.ShouldBe(TimeSpan.FromMinutes(minutes));
        policy.ExpiresAt(Now).ShouldBe(Now.AddMinutes(minutes));
        Should.Throw<ArgumentException>(() => policy.ExpiresAt(Now.ToOffset(TimeSpan.FromHours(3))));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(61)]
    public void BILL_01_Invalid_Order_Lifetimes_Fail_Before_An_Order_Is_Created(int minutes)
    {
        Should.Throw<ArgumentOutOfRangeException>(() => new CreditPurchasePolicy(minutes));
    }

    [Theory]
    [InlineData(false, true, "packageId")]
    [InlineData(true, false, "requestId")]
    public void BILL_02_Create_Requires_A_Package_And_Explicit_Idempotency_Identity(
        bool packagePresent, bool requestPresent, string invalidField)
    {
        CreatePurchaseOrderCommand command = new(
            packagePresent ? PackageId : Guid.Empty,
            requestPresent ? Guid.CreateVersion7() : Guid.Empty);
        var result = new CreatePurchaseOrderValidator().Validate(command);
        result.IsValid.ShouldBeFalse();
        result.Errors.Select(error => error.PropertyName).ShouldContain(invalidField);
    }

    [Fact]
    public void BILL_02_Create_Only_Binds_The_Package_And_Request_Identity()
    {
        CreatePurchaseOrderRequest request = new(PackageId, Guid.CreateVersion7());
        JsonElement json = JsonSerializer.SerializeToElement(request, JsonSerialization.Options);
        json.EnumerateObject().Select(property => property.Name).ShouldBe(["packageId", "requestId"]);
        JsonSerializer.Deserialize<CreatePurchaseOrderRequest>(json, JsonSerialization.Options).ShouldBe(request);
        new CreatePurchaseOrderValidator().Validate(new CreatePurchaseOrderCommand(request.PackageId, request.RequestId))
            .IsValid.ShouldBeTrue();
    }

    [Theory]
    [InlineData(MockPaymentOutcome.Succeeded)]
    [InlineData(MockPaymentOutcome.Failed)]
    [InlineData(MockPaymentOutcome.Cancelled)]
    public void BILL_03_Mock_Completion_Requires_An_Explicit_Defined_Outcome(MockPaymentOutcome outcome)
    {
        CompleteMockPaymentRequest request = new(outcome);
        JsonElement json = JsonSerializer.SerializeToElement(request, JsonSerialization.Options);
        json.EnumerateObject().Select(property => property.Name).ShouldBe(["outcome"]);
        json.GetProperty("outcome").GetString().ShouldBe(outcome.ToString());
        new CompleteMockPaymentValidator().Validate(new CompleteMockPaymentCommand(Guid.CreateVersion7(), outcome))
            .IsValid.ShouldBeTrue();
    }

    [Fact]
    public void BILL_03_Missing_Outcome_Does_Not_Default_To_Success()
    {
        CompleteMockPaymentRequest request = JsonSerializer.Deserialize<CompleteMockPaymentRequest>("{}", JsonSerialization.Options)!;
        request.Outcome.ShouldBeNull();
        var result = new CompleteMockPaymentValidator().Validate(new CompleteMockPaymentCommand(Guid.CreateVersion7(), request.Outcome));
        result.IsValid.ShouldBeFalse();
        result.Errors.Select(error => error.PropertyName).ShouldContain("outcome");
        new CompleteMockPaymentValidator().Validate(new CompleteMockPaymentCommand(Guid.Empty, MockPaymentOutcome.Succeeded))
            .IsValid.ShouldBeFalse();
        new CompleteMockPaymentValidator().Validate(new CompleteMockPaymentCommand(Guid.CreateVersion7(), (MockPaymentOutcome)99))
            .IsValid.ShouldBeFalse();
    }

    [Fact]
    public void BILL_04_Order_Projection_Reports_Expiry_Without_Revealing_Internal_Payment_References()
    {
        PurchaseOrder order = Order();
        order.AttachPayment("private-provider-reference", Now);
        PurchaseOrderDto dto = PurchaseOrderDto.From(order, order.ExpiresAt);
        dto.PaymentStatus.ShouldBe(PurchasePaymentStatus.Expired);
        order.PaymentStatus.ShouldBe(PurchasePaymentStatus.Pending);

        JsonElement json = JsonSerializer.SerializeToElement(dto, JsonSerialization.Options);
        json.GetProperty("paymentStatus").GetString().ShouldBe("Expired");
        json.GetProperty("amountMinor").GetInt64().ShouldBe(500);
        json.GetProperty("credits").GetInt32().ShouldBe(10);
        json.GetProperty("isFulfilled").GetBoolean().ShouldBeFalse();
        json.TryGetProperty("userId", out _).ShouldBeFalse();
        json.TryGetProperty("paymentReference", out _).ShouldBeFalse();
        json.TryGetProperty("creditLedgerEntryId", out _).ShouldBeFalse();
    }

    [Fact]
    public void BILL_05_Paid_And_Fulfilled_Are_Separate_Public_States()
    {
        PurchaseOrder order = Order();
        order.AttachPayment("mock-1", Now);
        order.RecordPaymentOutcome("Mock", "mock-1", 500, "USD", PurchasePaymentStatus.Succeeded, Now);
        PurchaseOrderDto dto = PurchaseOrderDto.From(order, Now);
        dto.PaymentStatus.ShouldBe(PurchasePaymentStatus.Succeeded);
        dto.IsFulfilled.ShouldBeFalse();
        dto.FulfilledAt.ShouldBeNull();

        CreditLedgerEntry entry = CreditAccount.Open(order.UserId, 0, Now).RecordTransaction(
            10, CreditDelta.Grant, CreditLedgerEntry.PurchaseGrantReason, Now, order.Id);
        order.MarkFulfilled(entry, Now);
        PurchaseOrderDto.From(order, Now).IsFulfilled.ShouldBeTrue();
    }

    [Fact]
    public void BILL_02_Application_Scanning_Registers_The_Purchase_Validators()
    {
        ServiceCollection services = new();
        services.AddApplication();
        using ServiceProvider provider = services.BuildServiceProvider();
        using IServiceScope scope = provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<IValidator<CreatePurchaseOrderCommand>>()
            .ShouldBeOfType<CreatePurchaseOrderValidator>();
        scope.ServiceProvider.GetRequiredService<IValidator<CompleteMockPaymentCommand>>()
            .ShouldBeOfType<CompleteMockPaymentValidator>();
    }

    [Fact]
    public void BILL_02_Expected_Purchase_Failures_Use_Stable_Application_Errors()
    {
        PurchaseErrors.PackageNotFound().Code.ShouldBe("CREDIT_PACKAGE_NOT_FOUND");
        PurchaseErrors.PackageNotFound().Type.ShouldBe(ErrorType.NotFound);
        PurchaseErrors.OrderNotFound().Code.ShouldBe("PURCHASE_ORDER_NOT_FOUND");
        PurchaseErrors.OrderNotFound().Type.ShouldBe(ErrorType.NotFound);
        PurchaseErrors.RequestConflict().Type.ShouldBe(ErrorType.Conflict);
        PurchaseErrors.OrderExpired().Type.ShouldBe(ErrorType.Conflict);
        PurchaseErrors.OrderClosed().Type.ShouldBe(ErrorType.Conflict);
        PurchaseErrors.PaymentUnverified().Type.ShouldBe(ErrorType.Unprocessable);
        PurchaseErrors.GatewayUnavailable().Type.ShouldBe(ErrorType.Unavailable);
        PurchaseErrors.CreditAccountNotFound().Type.ShouldBe(ErrorType.Conflict);
    }

    private static PurchaseOrder Order() => PurchaseOrder.Create(
        Guid.CreateVersion7(), Guid.CreateVersion7(), CreditPackage.Create(PackageId, "Starter", 10, 500, "USD"),
        "Mock", Now, new CreditPurchasePolicy(CreditPurchasePolicy.DefaultOrderLifetimeMinutes).ExpiresAt(Now));
}
