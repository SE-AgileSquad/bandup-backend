using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Billing.Admin;

namespace BandUp.Api.Endpoints.Admin;

public sealed class AdminBillingEndpoints : IEndpointGroup
{
    public string Prefix => "admin/billing";
    public bool RequiresDiagnostics => false;
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var billing = AdminContentHttp.RequireSuperAdmin(endpoints);
        billing.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "private, no-store";
            return await next(context);
        });
        billing.MapGet("/report", (Guid? userId, DateOnly? from, DateOnly? to, string? timeZone, IDispatcher dispatcher, HttpContext http) =>
            AdminContentHttp.ReadAsync<GetBillingReportQuery, BillingReportDto>(new(new(userId, from, to, timeZone)), dispatcher, http))
            .WithName("Admin_GetBillingReport").Produces<BillingReportDto>().ProducesProblem(400).ProducesProblem(401).ProducesProblem(403).ProducesProblem(404);
        billing.MapGet("/purchases", (Guid? userId, DateOnly? from, DateOnly? to, string? timeZone, int? page, int? pageSize, IDispatcher dispatcher, HttpContext http) =>
            AdminContentHttp.ReadAsync<ListAdminPurchasesQuery, AdminPurchasePage>(new(new(userId, from, to, timeZone), new PageRequest(page ?? 1, pageSize ?? 20)), dispatcher, http))
            .WithName("Admin_ListPurchases").Produces<AdminPurchasePage>().ProducesProblem(400).ProducesProblem(401).ProducesProblem(403).ProducesProblem(404);
    }
}
