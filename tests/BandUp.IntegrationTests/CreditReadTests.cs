using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BandUp.Application.Common;
using BandUp.Application.Features.Billing.Admin;
using BandUp.Application.Features.Billing.Purchases;
using BandUp.Domain.Billing;
using BandUp.Domain.Identity;
using BandUp.Infrastructure;
using BandUp.Infrastructure.Persistence.Queries.Billing;
using BandUp.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Shouldly;

namespace BandUp.IntegrationTests;

public sealed partial class CreditPurchaseTests
{
    [Theory]
    [InlineData("Development")]
    [InlineData("Testing")]
    public async Task BILL_06_A_New_Learner_Can_Read_Signup_Balance_And_History_Without_A_Csrf_Header(string host)
    {
        await using BandUpApiFactory factory = new(environment, host, Settings());
        Learner owner = await LearnerAsync(factory);
        using HttpClient client = owner.Client;
        client.DefaultRequestHeaders.Remove("X-Requested-With");
        using var balance = await client.GetAsync("/api/billing/credits");
        balance.StatusCode.ShouldBe(HttpStatusCode.OK);
        balance.Headers.CacheControl!.NoStore.ShouldBeTrue();
        var payload = await balance.Content.ReadFromJsonAsync<JsonElement>();
        payload.EnumerateObject().Select(property => property.Name).ShouldBe(["balance"]);
        payload.GetProperty("balance").GetInt32().ShouldBe(3);
        using var history = await client.GetAsync("/api/billing/credits/transactions");
        history.StatusCode.ShouldBe(HttpStatusCode.OK);
        history.Headers.CacheControl!.NoStore.ShouldBeTrue();
        var page = (await history.Content.ReadFromJsonAsync<PagedResult<CreditTransactionDto>>(JsonSerialization.Options))!;
        page.Page.ShouldBe(1);
        page.PageSize.ShouldBe(20);
        page.TotalCount.ShouldBe(1);
        page.Items.Single().Reason.ShouldBe(CreditLedgerEntry.SignupBonusReason);
        page.Items.Single().Delta.ShouldBe(3);
        page.Items.Single().ReferenceId.ShouldBeNull();
    }

    [Fact]
    public async Task BILL_06_Reads_Show_Purchased_Credits_Once_And_Unsuccessful_Orders_Add_No_Transactions()
    {
        await using BandUpApiFactory factory = Factory();
        Learner owner = await LearnerAsync(factory);
        using HttpClient client = owner.Client;
        var order = await CreateAsync(client, PackageId, Guid.NewGuid(), HttpStatusCode.Created);
        (await BalanceAsync(client)).Balance.ShouldBe(3);
        (await TransactionsAsync(client)).TotalCount.ShouldBe(1);
        await CompleteAsync(client, order.Order.Id, MockPaymentOutcome.Succeeded);
        (await BalanceAsync(client)).Balance.ShouldBe(13);
        var first = await TransactionsAsync(client);
        first.TotalCount.ShouldBe(2);
        var grant = first.Items.Single(entry => entry.Reason == CreditLedgerEntry.PurchaseGrantReason);
        grant.Delta.ShouldBe(10);
        grant.ReferenceId.ShouldBe(order.Order.Id);
        await CompleteAsync(client, order.Order.Id, MockPaymentOutcome.Succeeded);
        foreach (MockPaymentOutcome outcome in new[] { MockPaymentOutcome.Failed, MockPaymentOutcome.Cancelled })
        {
            var unsuccessful = await CreateAsync(client, PackageId, Guid.NewGuid(), HttpStatusCode.Created);
            await CompleteAsync(client, unsuccessful.Order.Id, outcome);
        }
        (await BalanceAsync(client)).Balance.ShouldBe(13);
        (await TransactionsAsync(client)).Items.ShouldBe(first.Items);
        var me = await client.GetFromJsonAsync<JsonElement>("/api/auth/me");
        me.GetProperty("creditBalance").GetInt32().ShouldBe(13);
        await using var db = Context();
        (await db.CreditLedger.CountAsync(entry => entry.UserId == owner.Id)).ShouldBe(2);
    }

    [Fact]
    public async Task BILL_06_Admin_Adjustments_Appear_Without_Exposing_Internal_Notes_Or_Actor_Ids()
    {
        await using BandUpApiFactory factory = Factory();
        Learner owner = await LearnerAsync(factory);
        Learner admin = await LearnerAsync(factory, role: Role.SuperAdmin);
        using HttpClient client = owner.Client;
        using HttpClient adminClient = admin.Client;
        Guid requestId = Guid.NewGuid();
        using var adjusted = await adminClient.PostAsJsonAsync($"/api/admin/users/{owner.Id}/credits/adjustments",
            new AdjustUserCreditsInput(5, requestId, "private support note"));
        adjusted.StatusCode.ShouldBe(HttpStatusCode.OK, await adjusted.Content.ReadAsStringAsync());
        (await BalanceAsync(client)).Balance.ShouldBe(8);
        string raw = await client.GetStringAsync("/api/billing/credits/transactions");
        using JsonDocument json = JsonDocument.Parse(raw);
        foreach (JsonElement item in json.RootElement.GetProperty("items").EnumerateArray())
        {
            item.EnumerateObject().Select(property => property.Name)
                .ShouldBe(["id", "delta", "reason", "referenceId", "createdAt"]);
        }
        raw.ShouldNotContain("private support note");
        raw.ShouldNotContain(admin.Id.ToString());
        var history = await TransactionsAsync(client);
        var adjustment = history.Items.Single(entry => entry.Reason == CreditLedgerEntry.AdminAdjustReason);
        adjustment.Delta.ShouldBe(5);
        adjustment.ReferenceId.ShouldBe(requestId);
        // Admin history still retains the metadata its authorized callers need.
        var internalHistory = await adminClient.GetFromJsonAsync<PagedResult<CreditHistoryItem>>(
            $"/api/admin/users/{owner.Id}/credits/history", JsonSerialization.Options);
        internalHistory!.Items.ShouldContain(entry => entry.Id == adjustment.Id && entry.Note == "private support note" && entry.CreatedByAdminId == admin.Id);
    }

    [Fact]
    public async Task BILL_06_Paging_Is_Bounded_Stable_For_Equal_Timestamps_And_Safe_At_Int_Max_Page()
    {
        await using BandUpApiFactory factory = Factory();
        Learner owner = await LearnerAsync(factory);
        using HttpClient client = owner.Client;
        List<CreditLedgerEntry> seeded = [];
        await using (var db = Context())
        {
            var account = await db.CreditAccounts.SingleAsync(account => account.UserId == owner.Id);
            DateTimeOffset now = account.CreatedAt.AddSeconds(1);
            for (int index = 0; index < 105; index++)
            {
                seeded.Add(account.RecordTransaction(1, CreditDelta.Grant, CreditLedgerEntry.AdminGrantReason, now));
            }
            db.CreditLedger.AddRange(seeded);
            await db.SaveChangesAsync();
        }
        Guid[] expected = seeded.OrderByDescending(entry => entry.Id).Select(entry => entry.Id).ToArray();
        var first = await TransactionsAsync(client, "?page=1&pageSize=2");
        var second = await TransactionsAsync(client, "?page=2&pageSize=2");
        first.TotalCount.ShouldBe(106);
        first.Items.Select(entry => entry.Id).ShouldBe(expected.Take(2));
        second.Items.Select(entry => entry.Id).ShouldBe(expected.Skip(2).Take(2));
        (await TransactionsAsync(client, "?page=1&pageSize=2")).Items.ShouldBe(first.Items);
        var capped = await TransactionsAsync(client, "?page=0&pageSize=2147483647");
        capped.Page.ShouldBe(1);
        capped.PageSize.ShouldBe(100);
        capped.Items.Count.ShouldBe(100);
        var smallest = await TransactionsAsync(client, "?page=-1&pageSize=0");
        smallest.Page.ShouldBe(1);
        smallest.PageSize.ShouldBe(1);
        smallest.Items.Count.ShouldBe(1);
        var distant = await TransactionsAsync(client, "?page=2147483647&pageSize=100");
        distant.TotalCount.ShouldBe(106);
        distant.Items.ShouldBeEmpty();
        (await BalanceAsync(client)).Balance.ShouldBe(108);
    }

    [Fact]
    public async Task BILL_06_Users_Cannot_Select_Another_Owner_Or_Read_As_Anonymous_Or_Inactive()
    {
        await using BandUpApiFactory factory = Factory();
        Learner owner = await LearnerAsync(factory);
        Learner other = await LearnerAsync(factory);
        using HttpClient client = owner.Client;
        using HttpClient otherClient = other.Client;
        var order = await CreateAsync(client, PackageId, Guid.NewGuid(), HttpStatusCode.Created);
        await CompleteAsync(client, order.Order.Id, MockPaymentOutcome.Succeeded);
        (await BalanceAsync(otherClient, $"?userId={owner.Id}")).Balance.ShouldBe(3);
        (await TransactionsAsync(otherClient, $"?userId={owner.Id}")).Items.Single().Reason.ShouldBe(CreditLedgerEntry.SignupBonusReason);
        string[] paths = ["/api/billing/credits", "/api/billing/credits/transactions"];
        using HttpClient anonymous = factory.CreateClient();
        foreach (string path in paths)
        {
            using var response = await anonymous.GetAsync(path);
            response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }
        await using (var db = Context())
        {
            (await db.Users.SingleAsync(user => user.Id == other.Id)).Deactivate();
            await db.SaveChangesAsync();
        }
        foreach (string path in paths)
        {
            using var response = await otherClient.GetAsync(path);
            response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }
    }

    [Fact]
    public async Task BILL_06_Missing_Accounts_Are_Conflicts_And_Real_Zero_Balances_Are_Readable()
    {
        await using BandUpApiFactory factory = Factory();
        Learner missing = await LearnerAsync(factory, false);
        using HttpClient missingClient = missing.Client;
        foreach (string path in new[] { "/api/billing/credits", "/api/billing/credits/transactions" })
        {
            using var response = await missingClient.GetAsync(path);
            response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().ShouldBe("CREDIT_ACCOUNT_NOT_FOUND");
        }
        Learner zero = await LearnerAsync(factory);
        using HttpClient client = zero.Client;
        await using (var db = Context())
        {
            var account = await db.CreditAccounts.SingleAsync(account => account.UserId == zero.Id);
            db.CreditLedger.Add(account.RecordTransaction(3, CreditDelta.Charge, CreditLedgerEntry.WritingChargeReason, account.CreatedAt));
            await db.SaveChangesAsync();
        }
        (await BalanceAsync(client)).Balance.ShouldBe(0);
        var history = await TransactionsAsync(client);
        history.TotalCount.ShouldBe(2);
        history.Items.Sum(entry => entry.Delta).ShouldBe(0);
        history.Items.ShouldContain(entry => entry.Delta == -3);
        await using var stored = Context();
        (await stored.CreditAccounts.AnyAsync(account => account.UserId == missing.Id)).ShouldBeFalse();
    }

    [Theory]
    [InlineData("?page=bad")]
    [InlineData("?pageSize=2147483648")]
    public async Task BILL_06_Unbindable_Pagination_Returns_Bad_Request(string query)
    {
        await using BandUpApiFactory factory = Factory();
        Learner owner = await LearnerAsync(factory);
        using HttpClient client = owner.Client;
        using var response = await client.GetAsync("/api/billing/credits/transactions" + query);
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task BILL_06_Query_Projections_Do_Not_Track_Entities_Or_Write_On_Read()
    {
        await using BandUpApiFactory factory = Factory();
        Learner owner = await LearnerAsync(factory);
        using HttpClient client = owner.Client;
        await using var db = Context();
        CreditQueries queries = new(db);
        (await queries.GetBalanceAsync(owner.Id, CancellationToken.None)).ShouldBe(3);
        (await queries.GetBalanceAsync(Guid.NewGuid(), CancellationToken.None)).ShouldBeNull();
        (await queries.ListTransactionsAsync(owner.Id, new(), CancellationToken.None)).TotalCount.ShouldBe(1);
        (await queries.ListTransactionsAsync(Guid.NewGuid(), new(), CancellationToken.None)).Items.ShouldBeEmpty();
        db.ChangeTracker.Entries().ShouldBeEmpty();
        for (int index = 0; index < 2; index++)
        {
            (await BalanceAsync(client)).Balance.ShouldBe(3);
            (await TransactionsAsync(client)).TotalCount.ShouldBe(1);
        }
        (await db.CreditLedger.CountAsync(entry => entry.UserId == owner.Id)).ShouldBe(1);
    }

    [Fact]
    public async Task BILL_06_OpenApi_Describes_Public_Credit_Responses_And_All_Expected_Statuses()
    {
        await using BandUpApiFactory factory = Factory();
        using HttpClient client = factory.CreateClient();
        var document = await client.GetFromJsonAsync<JsonElement>("/swagger/v1/swagger.json");
        var paths = document.GetProperty("paths");
        var balance = paths.GetProperty("/api/billing/credits").GetProperty("get");
        var history = paths.GetProperty("/api/billing/credits/transactions").GetProperty("get");
        foreach (string status in new[] { "200", "401", "403", "409" })
        {
            balance.GetProperty("responses").TryGetProperty(status, out _).ShouldBeTrue();
            history.GetProperty("responses").TryGetProperty(status, out _).ShouldBeTrue();
        }
        history.GetProperty("responses").TryGetProperty("400", out _).ShouldBeTrue();
        balance.TryGetProperty("requestBody", out _).ShouldBeFalse();
        history.TryGetProperty("requestBody", out _).ShouldBeFalse();
        history.GetProperty("parameters").EnumerateArray().Select(parameter => parameter.GetProperty("name").GetString())
            .Order().ShouldBe(new[] { "page", "pageSize" }.Order());
    }

    private static async Task<CreditBalanceDto> BalanceAsync(HttpClient client, string query = "") =>
        (await client.GetFromJsonAsync<CreditBalanceDto>("/api/billing/credits" + query, JsonSerialization.Options))!;

    private static async Task<PagedResult<CreditTransactionDto>> TransactionsAsync(HttpClient client, string query = "") =>
        (await client.GetFromJsonAsync<PagedResult<CreditTransactionDto>>(
            "/api/billing/credits/transactions" + query, JsonSerialization.Options))!;
}
