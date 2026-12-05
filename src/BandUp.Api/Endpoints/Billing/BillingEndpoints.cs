using BandUp.Api.Errors;
using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Billing.Purchases;
using BandUp.Application.Features.Billing.Purchases.CompleteMockPayment;
using BandUp.Application.Features.Billing.Purchases.CreatePurchaseOrder;
using BandUp.Application.Features.Billing.Purchases.GetPurchaseOrder;
using BandUp.Application.Features.Billing.Purchases.GetCreditBalance;
using BandUp.Application.Features.Billing.Purchases.ListCreditTransactions;
using BandUp.Application.Features.Billing.Purchases.ListCreditPackages;
using BandUp.Application.Features.Billing.Purchases.ListPurchaseOrders;
using BandUp.Infrastructure.Configuration;
using BandUp.Infrastructure.Billing;
using Microsoft.Extensions.Options;

namespace BandUp.Api.Endpoints.Billing;

public sealed class BillingEndpoints(IOptions<CreditPurchaseSettings> options, IHostEnvironment environment) : IEndpointGroup
{
    public string Prefix => "billing";
    public bool RequiresDiagnostics => false;

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        if (!options.Value.Enabled) { return; }
        RouteGroupBuilder billing = endpoints.MapGroup("").RequireAuthorization();
        billing.MapGet("/packages", ListPackagesAsync).WithName("Billing_Packages")
            .Produces<IReadOnlyList<CreditPackageDto>>()
            .ProducesProblem(401).ProducesProblem(403);
        billing.MapPost("/orders", CreateOrderAsync).WithName("Billing_CreateOrder")
            .Produces<CreatePurchaseOrderResult>(201).Produces<CreatePurchaseOrderResult>(200)
            .ProducesProblem(400).ProducesProblem(401).ProducesProblem(403).ProducesProblem(404)
            .ProducesProblem(409).ProducesProblem(422).ProducesProblem(502);
        billing.MapGet("/orders/{orderId:guid}", GetOrderAsync).WithName("Billing_GetOrder")
            .Produces<PurchaseOrderDto>().ProducesProblem(401).ProducesProblem(403).ProducesProblem(404);
        billing.MapGet("/orders", ListOrdersAsync).WithName("Billing_Orders")
            .Produces<PagedResult<PurchaseOrderDto>>().ProducesProblem(401).ProducesProblem(403);
        billing.MapGet("/credits", GetCreditsAsync).WithName("Billing_Credits")
            .Produces<CreditBalanceDto>().ProducesProblem(401).ProducesProblem(403).ProducesProblem(409);
        billing.MapGet("/credits/transactions", ListCreditTransactionsAsync).WithName("Billing_CreditTransactions")
            .Produces<PagedResult<CreditTransactionDto>>()
            .ProducesProblem(400).ProducesProblem(401).ProducesProblem(403).ProducesProblem(409);
        if (options.Value.Provider == CreditPurchaseSettings.MockProvider &&
            CreditPurchaseSettingsValidator.IsMockAllowed(environment, options.Value))
        {
            billing.MapPost("/mock/orders/{orderId:guid}/complete", CompleteMockAsync).WithName("Billing_CompleteMockPayment")
                .Produces<PurchaseOrderDto>()
                .ProducesProblem(400).ProducesProblem(401).ProducesProblem(403).ProducesProblem(404)
                .ProducesProblem(409).ProducesProblem(422).ProducesProblem(502);
        }
    }

    private static async Task<IResult> ListPackagesAsync(IDispatcher dispatcher, HttpContext http)
    {
        var result = await dispatcher.QueryAsync<ListCreditPackagesQuery, IReadOnlyList<CreditPackageDto>>(
            new ListCreditPackagesQuery(), http.RequestAborted);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : result.ToProblem(http);
    }

    private static async Task<IResult> CreateOrderAsync(
        CreatePurchaseOrderRequest input, IDispatcher dispatcher, HttpContext http)
    {
        var result = await dispatcher.SendAsync<CreatePurchaseOrderCommand, CreatePurchaseOrderResult>(
            new CreatePurchaseOrderCommand(input.PackageId, input.RequestId), http.RequestAborted);
        if (result.IsFailure) { return result.ToProblem(http); }
        return result.Value.IsReplay ? TypedResults.Ok(result.Value)
            : TypedResults.Created($"/api/billing/orders/{result.Value.Order.Id}", result.Value);
    }

    private static async Task<IResult> GetOrderAsync(Guid orderId, IDispatcher dispatcher, HttpContext http)
    {
        var result = await dispatcher.QueryAsync<GetPurchaseOrderQuery, PurchaseOrderDto>(
            new GetPurchaseOrderQuery(orderId), http.RequestAborted);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : result.ToProblem(http);
    }

    private static async Task<IResult> CompleteMockAsync(
        Guid orderId, CompleteMockPaymentRequest input, IDispatcher dispatcher, HttpContext http)
    {
        var result = await dispatcher.SendAsync<CompleteMockPaymentCommand, PurchaseOrderDto>(
            new CompleteMockPaymentCommand(orderId, input.Outcome), http.RequestAborted);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : result.ToProblem(http);
    }

    private static async Task<IResult> ListOrdersAsync(
        int? page, int? pageSize, IDispatcher dispatcher, HttpContext http)
    {
        var result = await dispatcher.QueryAsync<ListPurchaseOrdersQuery, PagedResult<PurchaseOrderDto>>(
            new ListPurchaseOrdersQuery(new PageRequest(page ?? 1, pageSize ?? PageRequest.DefaultPageSize)), http.RequestAborted);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : result.ToProblem(http);
    }

    private static async Task<IResult> GetCreditsAsync(IDispatcher dispatcher, HttpContext http)
    {
        http.Response.Headers.CacheControl = "no-store";
        var result = await dispatcher.QueryAsync<GetCreditBalanceQuery, CreditBalanceDto>(
            new GetCreditBalanceQuery(), http.RequestAborted);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : result.ToProblem(http);
    }

    private static async Task<IResult> ListCreditTransactionsAsync(
        int? page, int? pageSize, IDispatcher dispatcher, HttpContext http)
    {
        http.Response.Headers.CacheControl = "no-store";
        var result = await dispatcher.QueryAsync<ListCreditTransactionsQuery, PagedResult<CreditTransactionDto>>(
            new ListCreditTransactionsQuery(new PageRequest(page ?? 1, pageSize ?? PageRequest.DefaultPageSize)), http.RequestAborted);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : result.ToProblem(http);
    }
}
