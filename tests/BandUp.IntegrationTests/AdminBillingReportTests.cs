using Microsoft.EntityFrameworkCore;
using System.Net;
using System.Net.Http.Json;
using BandUp.Application.Abstractions;
using BandUp.Application.Features.Billing.Admin;
using BandUp.Domain.Billing;
using BandUp.Domain.Identity;
using BandUp.Infrastructure.Persistence;
using BandUp.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace BandUp.IntegrationTests;

[Collection(BandUpCollection.Name)]
public sealed class AdminBillingReportTests(BandUpTestEnvironment environment)
{
    [Theory]
    [InlineData("report", false, Role.User)]
    [InlineData("purchases", false, Role.User)]
    [InlineData("report", true, Role.User)]
    [InlineData("report", true, Role.Admin)]
    [InlineData("purchases", true, Role.Admin)]
    public async Task Only_Actual_SuperAdmins_May_Read_Reports(string path, bool authenticated, Role role)
    {
        await using var factory = new BandUpApiFactory(environment);
        using var client = authenticated ? await ClientAsync(factory, role) : ContentTestData.CreateClient(factory);
        using var response = await client.GetAsync("/api/admin/billing/" + path);
        response.StatusCode.ShouldBe(authenticated ? HttpStatusCode.Forbidden : HttpStatusCode.Unauthorized);
        response.Headers.CacheControl!.NoStore.ShouldBeTrue();
    }

    [Fact]
    public async Task Reports_Use_Local_Payment_Day_Separate_Currencies_And_Filter_By_User()
    {
        await using var factory = new BandUpApiFactory(environment);
        using var client = await ClientAsync(factory, Role.SuperAdmin);
        Guid a, b;
        await using (var db = Context())
        {
            var now = new DateTimeOffset(2026, 1, 1, 19, 0, 0, TimeSpan.Zero);
            var user = User.Create($"{Guid.NewGuid():N}@example.test", "Buyer A", "hash", now);
            var other = User.Create($"{Guid.NewGuid():N}@example.test", "Buyer B", "hash", now);
            user.Deactivate(); a = user.Id; b = other.Id;
            var pack = CreditPackage.Create(Guid.NewGuid(), "Historical package", 2, 3_000_000_000, "IRR");
            var usd = CreditPackage.Create(Guid.NewGuid(), "USD package", 3, 20, "USD");
            db.AddRange(user, other,
                Order(a, pack, now, new(2026,1,1,20,30,0,TimeSpan.Zero)),
                Order(a, pack, now, new(2026,1,2,10,0,0,TimeSpan.Zero)),
                Order(b, usd, now, new(2026,1,2,11,0,0,TimeSpan.Zero), provider: "gateway"),
                Order(a, pack, now, new(2026,1,2,12,0,0,TimeSpan.Zero), PurchasePaymentStatus.Failed),
                Order(a, pack, now, new(2026,1,2,20,30,0,TimeSpan.Zero)));
            var pending = PurchaseOrder.Create(a, Guid.NewGuid(), pack, "mock", new(2026,1,2,8,0,0,TimeSpan.Zero), new(2026,1,2,9,0,0,TimeSpan.Zero));
            db.Add(pending);
            await db.SaveChangesAsync();
        }
        string query = "?from=2026-01-02&to=2026-01-02&timeZone=Asia/Tehran";
        var all = await ReadAsync<BillingReportDto>(client, "/api/admin/billing/report" + query);
        all!.SuccessfulPurchases.ShouldBe(3); all.Buyers.ShouldBe(2); all.Orders.ShouldBe(5);
        all.Sales.Single(s => s.Currency == "IRR").AmountMinor.ShouldBe(6_000_000_000m);
        all.Sales.Single(s => s.Currency == "USD").AmountMinor.ShouldBe(20);
        all.Sales.Single(s => s.Currency == "USD").Provider.ShouldBe("gateway");
        all.Sales.ShouldAllBe(s => s.FulfilledCredits == 0 && s.AwaitingFulfillment == s.Purchases);
        all.Packages.Single(p => p.Currency == "IRR").Purchases.ShouldBe(2);
        all.Daily.ShouldAllBe(d => d.Date == new DateOnly(2026,1,2));
        all.Statuses.Single(s => s.Status == PurchasePaymentStatus.Expired).Count.ShouldBe(1);
        var mine = await ReadAsync<BillingReportDto>(client, "/api/admin/billing/report" + query + "&userId=" + a);
        mine!.SuccessfulPurchases.ShouldBe(2); mine.Buyers.ShouldBe(1); mine.Sales.Single().AmountMinor.ShouldBe(6_000_000_000m);
        await using (var db = Context())
        {
            var order = await db.PurchaseOrders.Where(o => o.UserId == a && o.PaymentStatus == PurchasePaymentStatus.Succeeded)
                .OrderBy(o => o.PaymentResolvedAt).FirstAsync();
            var now = DateTimeOffset.UtcNow;
            var account = CreditAccount.Open(a, 0, now);
            var entry = account.RecordTransaction(order.Credits, CreditDelta.Grant, CreditLedgerEntry.PurchaseGrantReason, now, order.Id);
            order.MarkFulfilled(entry, now);
            db.AddRange(account, entry); await db.SaveChangesAsync();
        }
        var fulfilled = await ReadAsync<BillingReportDto>(client, "/api/admin/billing/report" + query + "&userId=" + a);
        fulfilled!.Sales.Single().FulfilledCredits.ShouldBe(2);
        fulfilled.Sales.Single().AwaitingFulfillment.ShouldBe(1);
        fulfilled.Sales.Single().AmountMinor.ShouldBe(6_000_000_000m);
        var page = await ReadAsync<AdminPurchasePage>(client, "/api/admin/billing/purchases" + query + $"&userId={a}&pageSize=1");
        page!.Orders.TotalCount.ShouldBe(4); page.Orders.Items.Count.ShouldBe(1); page.Orders.Items.ShouldAllBe(o => o.UserId == a);
        var range = await ReadAsync<BillingReportDto>(client, "/api/admin/billing/report?from=2025-12-31&to=2026-01-02&timeZone=Asia/Tehran");
        range!.Daily.Count.ShouldBe(6); range.Daily.Where(d => d.Date == new DateOnly(2025,12,31)).ShouldAllBe(d => d.Purchases == 0);
        var empty = await ReadAsync<BillingReportDto>(client, "/api/admin/billing/report?from=2020-01-01&to=2020-01-01");
        empty!.Orders.ShouldBe(0); empty.Sales.ShouldBeEmpty(); empty.Statuses.ShouldAllBe(s => s.Count == 0);
    }

    [Theory]
    [InlineData("from=2026-02-01&to=2026-01-01")]
    [InlineData("from=2020-01-01&to=2026-01-01")]
    [InlineData("timeZone=invalid-zone")]
    [InlineData("userId=00000000-0000-0000-0000-000000000000")]
    public async Task Invalid_Filters_Return_400(string filter)
    {
        await using var factory = new BandUpApiFactory(environment);
        using var client = await ClientAsync(factory, Role.SuperAdmin);
        (await client.GetAsync("/api/admin/billing/report?" + filter)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await client.GetAsync("/api/admin/billing/purchases?" + filter)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }
    [Fact]
    public async Task Unknown_User_Is_Not_Reported_As_An_Empty_Account()
    {
        await using var factory = new BandUpApiFactory(environment);
        using var client = await ClientAsync(factory, Role.SuperAdmin);
        (await client.GetAsync("/api/admin/billing/report?userId=" + Guid.NewGuid())).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }
    private static PurchaseOrder Order(Guid user, CreditPackage pack, DateTimeOffset created, DateTimeOffset paid, PurchasePaymentStatus status = PurchasePaymentStatus.Succeeded, string provider = "mock")
    {
        var order = PurchaseOrder.Create(user, Guid.NewGuid(), pack, provider, created, created.AddDays(3));
        var reference = Guid.NewGuid().ToString("N"); order.AttachPayment(reference, created);
        order.RecordPaymentOutcome(provider, reference, pack.AmountMinor, pack.Currency, status, paid); return order;
    }
    private async Task<HttpClient> ClientAsync(BandUpApiFactory factory, Role role)
    {
        var user = User.Create($"{Guid.NewGuid():N}@example.test", "Report reader", "hash", DateTimeOffset.UtcNow);
        user.ChangeRole(role); await using var db = Context(); db.Users.Add(user); await db.SaveChangesAsync();
        var client = ContentTestData.CreateClient(factory);
        // A forged stale SuperAdmin role claim does not grant an actual Admin access.
        client.DefaultRequestHeaders.Add("Cookie", "bu_at=" + factory.Services.GetRequiredService<ITokenService>().CreateAccessToken(user.Id, "SuperAdmin", DateTimeOffset.UtcNow).Value);
        return client;
    }
    private static Task<T?> ReadAsync<T>(HttpClient client, string path) => client.GetFromJsonAsync<T>(path, BandUp.Infrastructure.JsonSerialization.Options);
    private BandUpDbContext Context() => BandUpTestEnvironment.CreateContext(environment.MigratedConnectionString);
}
