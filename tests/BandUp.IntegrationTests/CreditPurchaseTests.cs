using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Billing.Purchases;
using BandUp.Domain.Billing;
using BandUp.Domain.Identity;
using BandUp.Infrastructure;
using BandUp.Infrastructure.Persistence;
using BandUp.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Npgsql;
using Shouldly;

namespace BandUp.IntegrationTests;

[Collection(BandUpCollection.Name)]
public sealed partial class CreditPurchaseTests(BandUpTestEnvironment environment)
{
    private static readonly Guid PackageId = Guid.Parse("20000000-0000-0000-0000-000000000001");
    private static readonly Guid OtherPackageId = Guid.Parse("20000000-0000-0000-0000-000000000002");

    [Theory]
    [InlineData("Development")]
    [InlineData("Testing")]
    public async Task BILL_02_Learner_Can_Browse_Create_Replay_And_Read_Orders_Without_Receiving_Credits(string host)
    {
        await using BandUpApiFactory factory = new(environment, host, Settings());
        Learner owner = await LearnerAsync(factory);
        using HttpClient client = owner.Client;
        var packages = await client.GetFromJsonAsync<CreditPackageDto[]>("/api/billing/packages");
        packages!.ShouldContain(item => item.Id == PackageId && item.Credits == 10 && item.AmountMinor == 500);
        Guid requestId = Guid.NewGuid();
        var created = await CreateAsync(client, PackageId, requestId, HttpStatusCode.Created);
        created.IsReplay.ShouldBeFalse();
        created.Order.PaymentStatus.ShouldBe(PurchasePaymentStatus.Pending);
        created.Order.IsFulfilled.ShouldBeFalse();
        created.Checkout!.Provider.ShouldBe("Mock");
        created.Checkout.CheckoutUrl.ShouldBeNull();
        var replay = await CreateAsync(client, PackageId, requestId, HttpStatusCode.OK);
        replay.IsReplay.ShouldBeTrue();
        replay.Order.ShouldBe(created.Order);
        var detail = await client.GetFromJsonAsync<PurchaseOrderDto>($"/api/billing/orders/{created.Order.Id}", JsonSerialization.Options);
        detail.ShouldBe(created.Order);
        var page = await client.GetFromJsonAsync<PagedResult<PurchaseOrderDto>>("/api/billing/orders?pageSize=1", JsonSerialization.Options);
        page!.TotalCount.ShouldBe(1);
        page.Items.Single().Id.ShouldBe(created.Order.Id);
        var farPage = await client.GetFromJsonAsync<PagedResult<PurchaseOrderDto>>(
            "/api/billing/orders?page=2147483647&pageSize=100", JsonSerialization.Options);
        farPage!.Items.ShouldBeEmpty();
        await RejectAsync(client, OtherPackageId, requestId, HttpStatusCode.Conflict, "PURCHASE_REQUEST_CONFLICT");
        await using var db = Context();
        (await db.CreditAccounts.SingleAsync(account => account.UserId == owner.Id)).Balance.ShouldBe(3);
        (await db.CreditLedger.CountAsync(entry => entry.UserId == owner.Id)).ShouldBe(1);
    }

    [Fact]
    public async Task BILL_02_Concurrent_Retries_Create_Exactly_One_Order_And_Request_Ids_Are_Owner_Scoped()
    {
        await using BandUpApiFactory factory = Factory();
        Learner owner = await LearnerAsync(factory);
        using HttpClient client = owner.Client;
        Guid requestId = Guid.NewGuid();
        HttpResponseMessage[] responses = await Task.WhenAll(Enumerable.Range(0, 6)
            .Select(_ => client.PostAsJsonAsync("/api/billing/orders", new CreatePurchaseOrderRequest(PackageId, requestId))));
        try
        {
            responses.Count(response => response.StatusCode == HttpStatusCode.Created).ShouldBe(1);
            responses.Count(response => response.StatusCode == HttpStatusCode.OK).ShouldBe(5);
            var results = await Task.WhenAll(responses.Select(ReadAsync));
            results.Select(result => result.Order.Id).Distinct().Count().ShouldBe(1);
        }
        finally { foreach (var response in responses) { response.Dispose(); } }
        Learner other = await LearnerAsync(factory);
        using HttpClient otherClient = other.Client;
        await CreateAsync(otherClient, PackageId, requestId, HttpStatusCode.Created);
        await using var db = Context();
        (await db.PurchaseOrders.CountAsync(order => order.UserId == owner.Id && order.RequestId == requestId)).ShouldBe(1);
        (await db.PurchaseOrders.CountAsync(order => order.UserId == other.Id && order.RequestId == requestId)).ShouldBe(1);
    }

    [Fact]
    public async Task BILL_02_A_Restart_And_Disabled_Offer_Preserve_The_Order_And_Checkout_Identity()
    {
        await using BandUpApiFactory first = Factory();
        Learner owner = await LearnerAsync(first);
        using HttpClient client = owner.Client;
        Guid requestId = Guid.NewGuid();
        var original = await CreateAsync(client, PackageId, requestId, HttpStatusCode.Created);
        string reference;
        await using (var db = Context()) { reference = (await db.PurchaseOrders.SingleAsync(order => order.Id == original.Order.Id)).PaymentReference!; }

        await using BandUpApiFactory restarted = Factory(new()
        {
            ["CreditPurchases:Packages:0:Enabled"] = "false",
            ["CreditPurchases:Packages:0:Name"] = "Changed offer",
            ["CreditPurchases:Packages:0:AmountMinor"] = "1500",
            ["CreditPurchases:OrderLifetimeMinutes"] = "30",
        });
        using HttpClient retry = Client(restarted, owner.Cookie);
        var replay = await CreateAsync(retry, PackageId, requestId, HttpStatusCode.OK);
        replay.Order.ShouldBe(original.Order);
        replay.Checkout.ShouldBe(original.Checkout);
        await RejectAsync(retry, PackageId, Guid.NewGuid(), HttpStatusCode.NotFound, "CREDIT_PACKAGE_NOT_FOUND");
        using AsyncServiceScope scope = restarted.Services.CreateAsyncScope();
        var gateway = scope.ServiceProvider.GetRequiredService<IPaymentGateway>();
        var verified = await gateway.VerifyAsync(new(original.Order.Id, reference), CancellationToken.None);
        verified.Value.Status.ShouldBe(PurchasePaymentStatus.Pending);
        verified.Value.OrderId.ShouldBe(original.Order.Id);
        (await gateway.VerifyAsync(new(original.Order.Id, "forged-reference"), CancellationToken.None)).IsFailure.ShouldBeTrue();
    }

    [Fact]
    public async Task BILL_04_Expiry_Is_Projected_Without_Writes_And_Replay_Does_Not_Extend_The_Deadline()
    {
        TestClock clock = new();
        await using BandUpApiFactory factory = Factory(new() { ["CreditPurchases:OrderLifetimeMinutes"] = "1" }, clock);
        Learner owner = await LearnerAsync(factory);
        using HttpClient client = owner.Client;
        Guid requestId = Guid.NewGuid();
        var created = await CreateAsync(client, PackageId, requestId, HttpStatusCode.Created);
        clock.Advance(TimeSpan.FromMinutes(1));
        var detail = await client.GetFromJsonAsync<PurchaseOrderDto>($"/api/billing/orders/{created.Order.Id}", JsonSerialization.Options);
        detail!.PaymentStatus.ShouldBe(PurchasePaymentStatus.Expired);
        detail.ExpiresAt.ShouldBe(created.Order.ExpiresAt);
        var replay = await CreateAsync(client, PackageId, requestId, HttpStatusCode.OK);
        replay.Checkout.ShouldBeNull();
        replay.Order.PaymentStatus.ShouldBe(PurchasePaymentStatus.Expired);
        await using var db = Context();
        var stored = await db.PurchaseOrders.SingleAsync(order => order.Id == created.Order.Id);
        stored.PaymentStatus.ShouldBe(PurchasePaymentStatus.Pending);
        stored.PaymentResolvedAt.ShouldBeNull();
    }

    [Fact]
    public async Task BILL_02_Orders_Are_Private_And_Every_Route_Rejects_Anonymous_And_Inactive_Users()
    {
        await using BandUpApiFactory factory = Factory();
        Learner owner = await LearnerAsync(factory);
        using HttpClient client = owner.Client;
        var created = await CreateAsync(client, PackageId, Guid.NewGuid(), HttpStatusCode.Created);
        Learner other = await LearnerAsync(factory);
        using HttpClient otherClient = other.Client;
        using var hidden = await otherClient.GetAsync($"/api/billing/orders/{created.Order.Id}");
        hidden.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var history = await otherClient.GetFromJsonAsync<PagedResult<PurchaseOrderDto>>("/api/billing/orders", JsonSerialization.Options);
        history!.TotalCount.ShouldBe(0);
        using HttpClient anonymous = factory.CreateClient();
        foreach (string path in new[] { "/api/billing/packages", "/api/billing/orders", $"/api/billing/orders/{created.Order.Id}" })
        {
            using var response = await anonymous.GetAsync(path);
            response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }
        using var anonymousPost = await anonymous.PostAsJsonAsync("/api/billing/orders", new CreatePurchaseOrderRequest(PackageId, Guid.NewGuid()));
        anonymousPost.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        await using (var db = Context())
        {
            (await db.Users.SingleAsync(user => user.Id == owner.Id)).Deactivate();
            await db.SaveChangesAsync();
        }
        foreach (string path in new[] { "/api/billing/packages", "/api/billing/orders", $"/api/billing/orders/{created.Order.Id}" })
        {
            using var response = await client.GetAsync(path);
            response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }
        await RejectAsync(client, PackageId, Guid.NewGuid(), HttpStatusCode.Unauthorized, Error.UnauthorizedCode);
    }

    [Fact]
    public async Task BILL_02_Validation_Csrf_And_Missing_Accounts_Do_Not_Create_Orders()
    {
        await using BandUpApiFactory factory = Factory();
        Learner owner = await LearnerAsync(factory);
        using HttpClient client = owner.Client;
        await RejectAsync(client, Guid.Empty, Guid.Empty, HttpStatusCode.BadRequest, Error.ValidationCode);
        await RejectAsync(client, Guid.NewGuid(), Guid.NewGuid(), HttpStatusCode.NotFound, "CREDIT_PACKAGE_NOT_FOUND");
        client.DefaultRequestHeaders.Remove("X-Requested-With");
        await RejectAsync(client, PackageId, Guid.NewGuid(), HttpStatusCode.BadRequest, Error.ValidationCode);
        Learner missingAccount = await LearnerAsync(factory, false);
        using HttpClient noAccount = missingAccount.Client;
        await RejectAsync(noAccount, PackageId, Guid.NewGuid(), HttpStatusCode.Conflict, "CREDIT_ACCOUNT_NOT_FOUND");
        await using var db = Context();
        (await db.PurchaseOrders.CountAsync(order => order.UserId == owner.Id || order.UserId == missingAccount.Id)).ShouldBe(0);
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public async Task BILL_02_Enabled_Mock_Fails_Outside_Allowed_Environments(string host)
    {
        await using BandUpApiFactory factory = new(environment, host, Settings());
        var exception = Should.Throw<OptionsValidationException>(() => factory.CreateClient());
        exception.Message.ShouldContain("CreditPurchases:Enabled");
    }

    [Theory]
    [InlineData("Production", false)]
    [InlineData("Production", true)]
    [InlineData("Development", false)]
    [InlineData("Staging", true)]
    public async Task BILL_02_Disabled_Purchases_Have_No_Http_Or_OpenApi_Surface(string host, bool allowMock)
    {
        var settings = Settings();
        settings["CreditPurchases:Enabled"] = "false";
        settings["CreditPurchases:AllowMockInProduction"] = allowMock ? "true" : "false";
        await using BandUpApiFactory factory = new(environment, host, settings);
        using HttpClient client = factory.CreateClient();
        using var response = await client.GetAsync("/api/billing/packages");
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        foreach (string path in new[] { "/api/billing/credits", "/api/billing/credits/transactions" })
        {
            using var creditRead = await client.GetAsync(path);
            creditRead.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }
        using var completion = await client.PostAsJsonAsync($"/api/billing/mock/orders/{Guid.NewGuid()}/complete",
            new CompleteMockPaymentRequest(MockPaymentOutcome.Succeeded));
        completion.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        JsonElement swagger = await client.GetFromJsonAsync<JsonElement>("/swagger/v1/swagger.json");
        swagger.GetProperty("paths").EnumerateObject().ShouldNotContain(path => path.Name.StartsWith("/api/billing/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task BILL_03_OpenApi_Describes_Order_Creation_And_Mock_Completion()
    {
        await using BandUpApiFactory factory = Factory();
        using HttpClient client = factory.CreateClient();
        JsonElement document = await client.GetFromJsonAsync<JsonElement>("/swagger/v1/swagger.json");
        var paths = document.GetProperty("paths");
        paths.GetProperty("/api/billing/packages").GetProperty("get").GetProperty("responses").TryGetProperty("200", out _).ShouldBeTrue();
        var responses = paths.GetProperty("/api/billing/orders").GetProperty("post").GetProperty("responses");
        foreach (string status in new[] { "200", "201", "400", "401", "403", "404", "409", "422", "502" })
        {
            responses.TryGetProperty(status, out _).ShouldBeTrue();
        }
        var completion = paths.GetProperty("/api/billing/mock/orders/{orderId}/complete").GetProperty("post");
        completion.GetProperty("requestBody").GetProperty("content").TryGetProperty("application/json", out _).ShouldBeTrue();
        foreach (string status in new[] { "200", "400", "401", "403", "404", "409", "422", "502" })
        {
            completion.GetProperty("responses").TryGetProperty(status, out _).ShouldBeTrue();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BILL_02_Save_Or_Commit_Failure_Leaves_No_Order_And_The_Request_Can_Be_Retried(bool failSave)
    {
        await using BandUpApiFactory broken = Factory(configure: services =>
        {
            services.RemoveAll<IUnitOfWork>();
            services.AddScoped<IUnitOfWork>(provider => new FailingUnitOfWork(provider.GetRequiredService<BandUpDbContext>(), failSave));
        });
        Learner owner = await LearnerAsync(broken);
        using HttpClient client = owner.Client;
        Guid requestId = Guid.NewGuid();
        await RejectAsync(client, PackageId, requestId, HttpStatusCode.InternalServerError, Error.InternalErrorCode);
        await using (var db = Context())
        {
            (await db.PurchaseOrders.AnyAsync(order => order.UserId == owner.Id)).ShouldBeFalse();
            (await db.CreditAccounts.SingleAsync(account => account.UserId == owner.Id)).Balance.ShouldBe(3);
        }
        await using BandUpApiFactory healthy = Factory();
        using HttpClient retry = Client(healthy, owner.Cookie);
        await CreateAsync(retry, PackageId, requestId, HttpStatusCode.Created);
    }

    [Fact]
    public async Task BILL_02_Postgres_Enforces_Uniqueness_And_Order_Stores_Require_Transactions()
    {
        await using BandUpApiFactory factory = Factory();
        Learner owner = await LearnerAsync(factory);
        using HttpClient client = owner.Client;
        Guid requestId = Guid.NewGuid();
        var created = await CreateAsync(client, PackageId, requestId, HttpStatusCode.Created);
        await using (var db = Context())
        {
            EfPurchaseOrderRepository store = new(db);
            await Should.ThrowAsync<InvalidOperationException>(() => store.FindForUpdateAsync(owner.Id, created.Order.Id, CancellationToken.None));
            await using var transaction = await db.Database.BeginTransactionAsync();
            var order = await store.FindForUpdateAsync(owner.Id, created.Order.Id, CancellationToken.None);
            order.ShouldNotBeNull();
            db.Entry(order).Property<uint>("Version").CurrentValue.ShouldBeGreaterThan(0u);
            order.Expire(order.ExpiresAt);
            await db.SaveChangesAsync();
            await transaction.RollbackAsync();
        }
        await using (var db = Context())
        {
            var order = PurchaseOrder.Create(owner.Id, requestId, CreditPackage.Create(PackageId, "Duplicate", 10, 500, "USD"),
                "Mock", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(15));
            db.PurchaseOrders.Add(order);
            var error = await Should.ThrowAsync<DbUpdateException>(() => db.SaveChangesAsync());
            ((PostgresException)error.InnerException!).ConstraintName.ShouldBe("ux_purchase_order_user_request");
        }
        await using (var db = Context())
        {
            var error = await Should.ThrowAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE billing.purchase_orders SET currency = 'usd' WHERE id = {created.Order.Id}"));
            error.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        }
    }

    private BandUpApiFactory Factory(Dictionary<string, string?>? overrides = null, TimeProvider? clock = null,
        Action<IServiceCollection>? configure = null)
    {
        var settings = Settings();
        foreach (var item in overrides ?? []) { settings[item.Key] = item.Value; }
        return new(environment, overrides: settings, configureServices: services =>
        {
            if (clock is not null) { services.RemoveAll<TimeProvider>(); services.AddSingleton(clock); }
            configure?.Invoke(services);
        });
    }

    private static Dictionary<string, string?> Settings()
    {
        Dictionary<string, string?> settings = new()
        {
            ["CreditPurchases:Enabled"] = "true",
            ["CreditPurchases:Provider"] = "Mock",
            ["CreditPurchases:AllowMockInProduction"] = "false",
            ["CreditPurchases:OrderLifetimeMinutes"] = "15",
        };
        string[] names = ["Starter", "Practice", "Intensive"];
        int[] credits = [10, 25, 50];
        long[] prices = [500, 1000, 1800];
        for (int index = 0; index < names.Length; index++)
        {
            string key = $"CreditPurchases:Packages:{index}:";
            settings[key + "Id"] = $"20000000-0000-0000-0000-{index + 1:000000000000}";
            settings[key + "Name"] = names[index];
            settings[key + "Credits"] = credits[index].ToString(System.Globalization.CultureInfo.InvariantCulture);
            settings[key + "AmountMinor"] = prices[index].ToString(System.Globalization.CultureInfo.InvariantCulture);
            settings[key + "Currency"] = "USD";
            settings[key + "Enabled"] = "true";
        }
        return settings;
    }

    private sealed record Learner(Guid Id, string Cookie, HttpClient Client);

    private static async Task<Learner> LearnerAsync(BandUpApiFactory factory, bool account = true, Role role = Role.User)
    {
        using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        var clock = scope.ServiceProvider.GetRequiredService<TimeProvider>();
        User user = User.Create($"purchase-{Guid.NewGuid():N}@example.test", "Purchase learner", "test-hash", clock.GetUtcNow());
        user.ChangeRole(role);
        var db = scope.ServiceProvider.GetRequiredService<BandUpDbContext>();
        db.Users.Add(user);
        if (account) { await scope.ServiceProvider.GetRequiredService<ICreditService>().OpenSignupAccountAsync(user.Id, CancellationToken.None); }
        await db.SaveChangesAsync();
        string cookie = "bu_at=" + scope.ServiceProvider.GetRequiredService<ITokenService>()
            .CreateAccessToken(user.Id, user.Role.ToString(), clock.GetUtcNow()).Value;
        return new(user.Id, cookie, Client(factory, cookie));
    }

    private static HttpClient Client(BandUpApiFactory factory, string cookie)
    {
        HttpClient client = ContentTestData.CreateClient(factory);
        client.DefaultRequestHeaders.Add("Cookie", cookie);
        client.DefaultRequestHeaders.Add("X-Requested-With", "bandup");
        return client;
    }

    private static async Task<CreatePurchaseOrderResult> CreateAsync(HttpClient client, Guid package, Guid request, HttpStatusCode status)
    {
        using var response = await client.PostAsJsonAsync("/api/billing/orders", new CreatePurchaseOrderRequest(package, request));
        response.StatusCode.ShouldBe(status, await response.Content.ReadAsStringAsync());
        return await ReadAsync(response);
    }

    private static async Task<CreatePurchaseOrderResult> ReadAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<CreatePurchaseOrderResult>(JsonSerialization.Options))!;

    private static async Task RejectAsync(HttpClient client, Guid package, Guid request, HttpStatusCode status, string code)
    {
        using var response = await client.PostAsJsonAsync("/api/billing/orders", new CreatePurchaseOrderRequest(package, request));
        response.StatusCode.ShouldBe(status, await response.Content.ReadAsStringAsync());
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().ShouldBe(code);
    }

    private BandUpDbContext Context() => BandUpTestEnvironment.CreateContext(environment.MigratedConnectionString);

    private sealed class FailingUnitOfWork(BandUpDbContext db, bool failSave) : IUnitOfWork
    {
        private readonly EfUnitOfWork _inner = new(db);
        public Task BeginTransactionAsync(CancellationToken cancellationToken) => _inner.BeginTransactionAsync(cancellationToken);
        public Task RollbackTransactionAsync(CancellationToken cancellationToken) => _inner.RollbackTransactionAsync(cancellationToken);
        public Task<int> SaveChangesAsync(CancellationToken cancellationToken) => failSave
            ? Task.FromException<int>(new InvalidOperationException("Purchase test save failure.")) : _inner.SaveChangesAsync(cancellationToken);
        public Task CommitTransactionAsync(CancellationToken cancellationToken) => failSave
            ? _inner.CommitTransactionAsync(cancellationToken) : Task.FromException(new InvalidOperationException("Purchase test commit failure."));
    }
}
