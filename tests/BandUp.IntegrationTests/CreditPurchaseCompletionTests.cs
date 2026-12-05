using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Billing.Purchases;
using BandUp.Domain.Billing;
using BandUp.Infrastructure;
using BandUp.Infrastructure.Persistence;
using BandUp.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;

namespace BandUp.IntegrationTests;

public sealed partial class CreditPurchaseTests
{
    [Theory]
    [InlineData("Development", false)]
    [InlineData("Testing", false)]
    [InlineData("Production", true)]
    [InlineData("Staging", true)]
    public async Task BILL_05_Mock_Success_Persists_Exactly_One_Grant_And_Survives_A_Restart(string host, bool allowMock)
    {
        var settings = Settings();
        settings["CreditPurchases:AllowMockInProduction"] = allowMock ? "true" : "false";
        await using BandUpApiFactory factory = new(environment, host, settings);
        Learner owner = await LearnerAsync(factory);
        using HttpClient client = owner.Client;
        var created = await CreateAsync(client, PackageId, Guid.NewGuid(), HttpStatusCode.Created);
        var completed = await CompleteAsync(client, created.Order.Id, MockPaymentOutcome.Succeeded);
        completed.PaymentStatus.ShouldBe(PurchasePaymentStatus.Succeeded);
        completed.IsFulfilled.ShouldBeTrue();
        completed.FulfilledAt.ShouldNotBeNull();
        await AssertPurchaseAsync(owner.Id, created.Order.Id, 13, PurchasePaymentStatus.Succeeded, true);
        var me = await client.GetFromJsonAsync<JsonElement>("/api/auth/me");
        me.GetProperty("creditBalance").GetInt32().ShouldBe(13);

        await using BandUpApiFactory restarted = new(environment, host, settings);
        using HttpClient retry = Client(restarted, owner.Cookie);
        (await CompleteAsync(retry, created.Order.Id, MockPaymentOutcome.Succeeded)).ShouldBe(completed);
        var detail = await retry.GetFromJsonAsync<PurchaseOrderDto>($"/api/billing/orders/{created.Order.Id}", JsonSerialization.Options);
        detail.ShouldBe(completed);
        var replay = await CreateAsync(retry, PackageId, created.Order.RequestId, HttpStatusCode.OK);
        replay.Order.ShouldBe(completed);
        replay.Checkout.ShouldBeNull();
        await AssertPurchaseAsync(owner.Id, created.Order.Id, 13, PurchasePaymentStatus.Succeeded, true);
        await RejectCompletionAsync(retry, created.Order.Id, MockPaymentOutcome.Cancelled, HttpStatusCode.Conflict, "PURCHASE_ORDER_CLOSED");
    }

    [Theory]
    [InlineData(MockPaymentOutcome.Failed, PurchasePaymentStatus.Failed)]
    [InlineData(MockPaymentOutcome.Cancelled, PurchasePaymentStatus.Cancelled)]
    public async Task BILL_03_Unsuccessful_Outcomes_Are_Final_Replayable_And_Grant_No_Credits(
        MockPaymentOutcome outcome, PurchasePaymentStatus status)
    {
        await using BandUpApiFactory factory = Factory();
        Learner owner = await LearnerAsync(factory);
        using HttpClient client = owner.Client;
        var created = await CreateAsync(client, PackageId, Guid.NewGuid(), HttpStatusCode.Created);
        var completed = await CompleteAsync(client, created.Order.Id, outcome);
        completed.PaymentStatus.ShouldBe(status);
        completed.IsFulfilled.ShouldBeFalse();
        completed.PaymentResolvedAt.ShouldNotBeNull();
        completed.FulfilledAt.ShouldBeNull();
        (await CompleteAsync(client, created.Order.Id, outcome)).ShouldBe(completed);
        await RejectCompletionAsync(client, created.Order.Id, MockPaymentOutcome.Succeeded, HttpStatusCode.Conflict, "PURCHASE_ORDER_CLOSED");
        await AssertPurchaseAsync(owner.Id, created.Order.Id, 3, status, false);
    }

    [Fact]
    public async Task BILL_05_Concurrent_Success_Retries_Grant_Once_And_Different_Orders_Do_Not_Lose_Updates()
    {
        await using BandUpApiFactory factory = Factory();
        Learner owner = await LearnerAsync(factory);
        using HttpClient client = owner.Client;
        var first = await CreateAsync(client, PackageId, Guid.NewGuid(), HttpStatusCode.Created);
        var replies = await Task.WhenAll(Enumerable.Range(0, 6)
            .Select(_ => CompleteAsync(client, first.Order.Id, MockPaymentOutcome.Succeeded)));
        replies.Distinct().Count().ShouldBe(1);
        await AssertPurchaseAsync(owner.Id, first.Order.Id, 13, PurchasePaymentStatus.Succeeded, true);
        var second = await CreateAsync(client, PackageId, Guid.NewGuid(), HttpStatusCode.Created);
        var third = await CreateAsync(client, PackageId, Guid.NewGuid(), HttpStatusCode.Created);
        await Task.WhenAll(CompleteAsync(client, second.Order.Id, MockPaymentOutcome.Succeeded),
            CompleteAsync(client, third.Order.Id, MockPaymentOutcome.Succeeded));
        await AssertPurchaseAsync(owner.Id, third.Order.Id, 33, PurchasePaymentStatus.Succeeded, true);
        await using var db = Context();
        (await db.CreditLedger.CountAsync(entry => entry.UserId == owner.Id && entry.Reason == CreditLedgerEntry.PurchaseGrantReason)).ShouldBe(3);
    }

    [Fact]
    public async Task BILL_03_Competing_Outcomes_Choose_One_Final_Result()
    {
        await using BandUpApiFactory factory = Factory();
        Learner owner = await LearnerAsync(factory);
        using HttpClient client = owner.Client;
        var created = await CreateAsync(client, PackageId, Guid.NewGuid(), HttpStatusCode.Created);
        MockPaymentOutcome[] outcomes = [MockPaymentOutcome.Succeeded, MockPaymentOutcome.Failed, MockPaymentOutcome.Cancelled];
        var responses = await Task.WhenAll(outcomes.Select(outcome => client.PostAsJsonAsync(
            CompletionPath(created.Order.Id), new CompleteMockPaymentRequest(outcome), JsonSerialization.Options)));
        try
        {
            responses.Count(response => response.StatusCode == HttpStatusCode.OK).ShouldBe(1);
            responses.Count(response => response.StatusCode == HttpStatusCode.Conflict).ShouldBe(2);
            var winner = (await responses.Single(response => response.StatusCode == HttpStatusCode.OK)
                .Content.ReadFromJsonAsync<PurchaseOrderDto>(JsonSerialization.Options))!;
            bool paid = winner.PaymentStatus == PurchasePaymentStatus.Succeeded;
            await AssertPurchaseAsync(owner.Id, created.Order.Id, paid ? 13 : 3, winner.PaymentStatus, paid);
        }
        finally { foreach (var response in responses) { response.Dispose(); } }
    }

    [Theory]
    [InlineData(MockPaymentOutcome.Succeeded)]
    [InlineData(MockPaymentOutcome.Failed)]
    [InlineData(MockPaymentOutcome.Cancelled)]
    public async Task BILL_04_At_The_Deadline_No_New_Result_Or_Grant_Is_Accepted(MockPaymentOutcome outcome)
    {
        TestClock clock = new();
        await using BandUpApiFactory factory = Factory(new() { ["CreditPurchases:OrderLifetimeMinutes"] = "1" }, clock);
        Learner owner = await LearnerAsync(factory);
        using HttpClient client = owner.Client;
        var created = await CreateAsync(client, PackageId, Guid.NewGuid(), HttpStatusCode.Created);
        clock.Advance(TimeSpan.FromMinutes(1));
        await RejectCompletionAsync(client, created.Order.Id, outcome, HttpStatusCode.Conflict, "PURCHASE_ORDER_EXPIRED");
        await AssertPurchaseAsync(owner.Id, created.Order.Id, 3, PurchasePaymentStatus.Pending, false);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BILL_05_Save_Or_Commit_Failure_Rolls_Back_Payment_Balance_Ledger_And_Fulfillment(bool failSave)
    {
        await using BandUpApiFactory healthy = Factory();
        Learner owner = await LearnerAsync(healthy);
        using HttpClient client = owner.Client;
        var created = await CreateAsync(client, PackageId, Guid.NewGuid(), HttpStatusCode.Created);
        await using BandUpApiFactory broken = Factory(configure: services =>
        {
            services.RemoveAll<IUnitOfWork>();
            services.AddScoped<IUnitOfWork>(provider => new FailingUnitOfWork(provider.GetRequiredService<BandUpDbContext>(), failSave));
        });
        using HttpClient failing = Client(broken, owner.Cookie);
        await RejectCompletionAsync(failing, created.Order.Id, MockPaymentOutcome.Succeeded, HttpStatusCode.InternalServerError, Error.InternalErrorCode);
        await AssertPurchaseAsync(owner.Id, created.Order.Id, 3, PurchasePaymentStatus.Pending, false);
        (await CompleteAsync(client, created.Order.Id, MockPaymentOutcome.Succeeded)).IsFulfilled.ShouldBeTrue();
        await AssertPurchaseAsync(owner.Id, created.Order.Id, 13, PurchasePaymentStatus.Succeeded, true);
    }

    [Fact]
    public async Task BILL_05_Overflow_Rolls_Back_The_Payment_And_Can_Be_Retried_After_Spending()
    {
        await using BandUpApiFactory factory = Factory();
        Learner owner = await LearnerAsync(factory);
        using HttpClient client = owner.Client;
        var created = await CreateAsync(client, PackageId, Guid.NewGuid(), HttpStatusCode.Created);
        await using (var db = Context())
        {
            var account = await db.CreditAccounts.SingleAsync(account => account.UserId == owner.Id);
            db.CreditLedger.Add(account.RecordTransaction(int.MaxValue - 3, CreditDelta.Grant,
                CreditLedgerEntry.AdminGrantReason, DateTimeOffset.UtcNow));
            await db.SaveChangesAsync();
        }
        await RejectCompletionAsync(client, created.Order.Id, MockPaymentOutcome.Succeeded, HttpStatusCode.Conflict, "CREDIT_BALANCE_LIMIT");
        await AssertPurchaseAsync(owner.Id, created.Order.Id, int.MaxValue, PurchasePaymentStatus.Pending, false);
        await using (var db = Context())
        {
            var account = await db.CreditAccounts.SingleAsync(account => account.UserId == owner.Id);
            db.CreditLedger.Add(account.RecordTransaction(10, CreditDelta.Charge, CreditLedgerEntry.AdminAdjustReason, DateTimeOffset.UtcNow));
            await db.SaveChangesAsync();
        }
        await CompleteAsync(client, created.Order.Id, MockPaymentOutcome.Succeeded);
        await AssertPurchaseAsync(owner.Id, created.Order.Id, int.MaxValue, PurchasePaymentStatus.Succeeded, true);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BILL_05_Recorded_Success_Can_Be_Fulfilled_After_Expiry_Without_Duplicating_An_Existing_Grant(bool grantExists)
    {
        TestClock clock = new();
        await using BandUpApiFactory factory = Factory(new() { ["CreditPurchases:OrderLifetimeMinutes"] = "1" }, clock);
        Learner owner = await LearnerAsync(factory);
        using HttpClient client = owner.Client;
        var created = await CreateAsync(client, PackageId, Guid.NewGuid(), HttpStatusCode.Created);
        await using (var db = Context())
        {
            var order = await db.PurchaseOrders.SingleAsync(order => order.Id == created.Order.Id);
            order.RecordPaymentOutcome(order.Provider, order.PaymentReference!, order.AmountMinor, order.Currency,
                PurchasePaymentStatus.Succeeded, order.UpdatedAt);
            if (grantExists)
            {
                var account = await db.CreditAccounts.SingleAsync(account => account.UserId == owner.Id);
                db.CreditLedger.Add(account.RecordTransaction(order.Credits, CreditDelta.Grant,
                    CreditLedgerEntry.PurchaseGrantReason, order.UpdatedAt, order.Id));
            }
            await db.SaveChangesAsync();
        }
        clock.Advance(TimeSpan.FromMinutes(2));
        var completed = await CompleteAsync(client, created.Order.Id, MockPaymentOutcome.Succeeded);
        await AssertPurchaseAsync(owner.Id, created.Order.Id, 13, PurchasePaymentStatus.Succeeded, true);
        (await CompleteAsync(client, created.Order.Id, MockPaymentOutcome.Succeeded)).ShouldBe(completed);
    }

    [Fact]
    public async Task BILL_03_Completion_Enforces_Ownership_Authentication_Csrf_And_Explicit_Outcome()
    {
        await using BandUpApiFactory factory = Factory();
        Learner owner = await LearnerAsync(factory);
        using HttpClient client = owner.Client;
        var created = await CreateAsync(client, PackageId, Guid.NewGuid(), HttpStatusCode.Created);
        Learner other = await LearnerAsync(factory);
        using HttpClient otherClient = other.Client;
        await RejectCompletionAsync(otherClient, created.Order.Id, MockPaymentOutcome.Succeeded, HttpStatusCode.NotFound, "PURCHASE_ORDER_NOT_FOUND");
        await RejectCompletionAsync(client, Guid.NewGuid(), MockPaymentOutcome.Succeeded, HttpStatusCode.NotFound, "PURCHASE_ORDER_NOT_FOUND");
        using HttpClient anonymous = factory.CreateClient();
        await RejectCompletionAsync(anonymous, created.Order.Id, MockPaymentOutcome.Succeeded, HttpStatusCode.Unauthorized, Error.UnauthorizedCode);
        foreach (string json in new[] { "{}", "{\"outcome\":null}", "{\"outcome\":999}", "{\"outcome\":\"Expired\"}" })
        {
            using var body = new StringContent(json, Encoding.UTF8, "application/json");
            using var response = await client.PostAsync(CompletionPath(created.Order.Id), body);
            response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }
        await RejectCompletionAsync(client, Guid.Empty, MockPaymentOutcome.Succeeded, HttpStatusCode.BadRequest, Error.ValidationCode);
        client.DefaultRequestHeaders.Remove("X-Requested-With");
        await RejectCompletionAsync(client, created.Order.Id, MockPaymentOutcome.Succeeded, HttpStatusCode.BadRequest, Error.ValidationCode);
        client.DefaultRequestHeaders.Add("X-Requested-With", "bandup");
        await using (var db = Context())
        {
            (await db.Users.SingleAsync(user => user.Id == owner.Id)).Deactivate();
            await db.SaveChangesAsync();
        }
        await RejectCompletionAsync(client, created.Order.Id, MockPaymentOutcome.Succeeded, HttpStatusCode.Unauthorized, Error.UnauthorizedCode);
        await AssertPurchaseAsync(owner.Id, created.Order.Id, 3, PurchasePaymentStatus.Pending, false);
    }

    [Fact]
    public async Task BILL_03_Mock_Verification_Is_Scoped_To_The_Exact_Staged_Order()
    {
        await using BandUpApiFactory factory = Factory();
        Learner owner = await LearnerAsync(factory);
        using HttpClient client = owner.Client;
        var first = await CreateAsync(client, PackageId, Guid.NewGuid(), HttpStatusCode.Created);
        var second = await CreateAsync(client, PackageId, Guid.NewGuid(), HttpStatusCode.Created);
        PaymentVerificationRequest request = new(first.Order.Id, $"mock_{first.Order.Id:N}");
        await using var scope = factory.Services.CreateAsyncScope();
        var gateway = scope.ServiceProvider.GetRequiredService<IPaymentGateway>();
        var simulator = scope.ServiceProvider.GetRequiredService<IMockPaymentSimulator>();
        ReferenceEquals(gateway, simulator).ShouldBeTrue();
        (await gateway.VerifyAsync(request, CancellationToken.None)).Value.Status.ShouldBe(PurchasePaymentStatus.Pending);
        (await simulator.StageAsync(request, MockPaymentOutcome.Succeeded, CancellationToken.None)).IsSuccess.ShouldBeTrue();
        (await gateway.VerifyAsync(request, CancellationToken.None)).Value.Status.ShouldBe(PurchasePaymentStatus.Succeeded);
        (await gateway.VerifyAsync(new(second.Order.Id, $"mock_{second.Order.Id:N}"), CancellationToken.None))
            .Value.Status.ShouldBe(PurchasePaymentStatus.Pending);
        await using var fresh = factory.Services.CreateAsyncScope();
        (await fresh.ServiceProvider.GetRequiredService<IPaymentGateway>().VerifyAsync(request, CancellationToken.None))
            .Value.Status.ShouldBe(PurchasePaymentStatus.Pending);
        await AssertPurchaseAsync(owner.Id, first.Order.Id, 3, PurchasePaymentStatus.Pending, false);
    }

    private static string CompletionPath(Guid orderId) => $"/api/billing/mock/orders/{orderId}/complete";

    private static async Task<PurchaseOrderDto> CompleteAsync(HttpClient client, Guid orderId, MockPaymentOutcome outcome)
    {
        using var response = await client.PostAsJsonAsync(CompletionPath(orderId), new CompleteMockPaymentRequest(outcome), JsonSerialization.Options);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<PurchaseOrderDto>(JsonSerialization.Options))!;
    }

    private static async Task RejectCompletionAsync(HttpClient client, Guid orderId, MockPaymentOutcome outcome,
        HttpStatusCode status, string code)
    {
        using var response = await client.PostAsJsonAsync(CompletionPath(orderId), new CompleteMockPaymentRequest(outcome), JsonSerialization.Options);
        response.StatusCode.ShouldBe(status, await response.Content.ReadAsStringAsync());
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().ShouldBe(code);
    }

    private async Task AssertPurchaseAsync(Guid owner, Guid orderId, int balance, PurchasePaymentStatus status, bool fulfilled)
    {
        await using var db = Context();
        var order = await db.PurchaseOrders.SingleAsync(order => order.Id == orderId);
        order.PaymentStatus.ShouldBe(status);
        order.IsFulfilled.ShouldBe(fulfilled);
        (await db.CreditAccounts.SingleAsync(account => account.UserId == owner)).Balance.ShouldBe(balance);
        var grants = await db.CreditLedger.Where(entry => entry.Reason == CreditLedgerEntry.PurchaseGrantReason && entry.ReferenceId == orderId).ToListAsync();
        grants.Count.ShouldBe(fulfilled ? 1 : 0);
        if (fulfilled)
        {
            grants[0].Id.ShouldBe(order.CreditLedgerEntryId!.Value);
            grants[0].UserId.ShouldBe(owner);
            grants[0].Delta.ShouldBe(order.Credits);
            grants[0].CreatedAt.ShouldBeLessThanOrEqualTo(order.FulfilledAt!.Value);
        }
        else
        {
            order.CreditLedgerEntryId.ShouldBeNull();
            order.FulfilledAt.ShouldBeNull();
        }
        (await db.CreditLedger.Where(entry => entry.UserId == owner).SumAsync(entry => entry.Delta)).ShouldBe(balance);
    }
}
