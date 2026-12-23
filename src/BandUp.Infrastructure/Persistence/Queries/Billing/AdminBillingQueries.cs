using System.Data;
using BandUp.Application.Common;
using BandUp.Application.Features.Billing.Admin;
using BandUp.Domain.Billing;
using Microsoft.EntityFrameworkCore;

namespace BandUp.Infrastructure.Persistence.Queries.Billing;

public sealed class AdminBillingQueries(BandUpDbContext db) : IAdminBillingQueries
{
    private IQueryable<PurchaseOrder> Filter(BillingReportPeriod p, Guid? userId) => db.PurchaseOrders.AsNoTracking()
        .Where(o => (!userId.HasValue || o.UserId == userId.Value)
            && (o.PaymentResolvedAt ?? o.CreatedAt) >= p.StartUtc && (o.PaymentResolvedAt ?? o.CreatedAt) < p.EndUtcExclusive
            && (o.PaymentResolvedAt ?? o.CreatedAt) <= p.GeneratedAt);

    public async Task<BillingReportDto> ReportAsync(BillingReportPeriod p, Guid? userId, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var orders = Filter(p, userId);
        var statuses = await orders.GroupBy(o => o.PaymentStatus == PurchasePaymentStatus.Pending && o.ExpiresAt <= p.GeneratedAt ? PurchasePaymentStatus.Expired : o.PaymentStatus)
            .Select(g => new BillingStatusCount(g.Key, g.Count())).ToListAsync(ct);
        var paid = orders.Where(o => o.PaymentStatus == PurchasePaymentStatus.Succeeded);
        int count = await paid.CountAsync(ct), buyers = await paid.Select(o => o.UserId).Distinct().CountAsync(ct);
        var sales = await paid.GroupBy(o => new { o.Currency, o.Provider }).OrderBy(g => g.Key.Currency).ThenBy(g => g.Key.Provider)
            .Select(g => new BillingSales(g.Key.Currency, g.Key.Provider, g.Count(), g.Select(o => o.UserId).Distinct().Count(),
                g.Sum(o => (decimal)o.AmountMinor), g.Average(o => (decimal)o.AmountMinor),
                g.Sum(o => o.FulfilledAt.HasValue ? (decimal)o.Credits : 0m), g.Count(o => !o.FulfilledAt.HasValue)))
            .ToListAsync(ct);
        var packages = await paid.GroupBy(o => new { o.PackageId, o.PackageName, o.Credits, o.AmountMinor, o.Currency, o.Provider })
            .OrderBy(g => g.Key.Currency).ThenBy(g => g.Key.Provider).ThenBy(g => g.Key.PackageName).ThenBy(g => g.Key.PackageId).ThenBy(g => g.Key.AmountMinor).ThenBy(g => g.Key.Credits)
            .Select(g => new BillingPackageSales(g.Key.PackageId, g.Key.PackageName, g.Key.Credits, g.Key.AmountMinor, g.Key.Currency, g.Key.Provider,
                g.Count(), g.Select(o => o.UserId).Distinct().Count(), g.Sum(o => (decimal)o.AmountMinor)))
            .ToListAsync(ct);
        var daily = await db.Database.SqlQuery<BillingDailySales>($"""
            SELECT (payment_resolved_at AT TIME ZONE {p.TimeZone})::date AS "Date",
                   currency AS "Currency", provider AS "Provider", COUNT(*)::int AS "Purchases",
                   COUNT(DISTINCT user_id)::int AS "Buyers", SUM(amount_minor::numeric) AS "AmountMinor"
            FROM billing.purchase_orders
            WHERE payment_status = 'Succeeded'
              AND ({userId}::uuid IS NULL OR user_id = {userId})
              AND payment_resolved_at >= {p.StartUtc} AND payment_resolved_at < {p.EndUtcExclusive}
              AND payment_resolved_at <= {p.GeneratedAt}
            GROUP BY 1, currency, provider
            """).ToListAsync(ct);
        var lookup = daily.ToDictionary(x => (x.Date, x.Currency, x.Provider));
        var series = new List<BillingDailySales>();
        for (var day = p.From; day <= p.To; day = day.AddDays(1))
        { foreach (var group in sales) { series.Add(lookup.GetValueOrDefault((day, group.Currency, group.Provider)) ?? new(day, group.Currency, group.Provider, 0, 0, 0)); } }
        await tx.CommitAsync(ct);
        return new(p, userId, statuses.Sum(s => s.Count), count, buyers,
            Enum.GetValues<PurchasePaymentStatus>().Select(s => new BillingStatusCount(s, statuses.SingleOrDefault(x => x.Status == s)?.Count ?? 0)).ToArray(), sales, packages, series);
    }
    public async Task<AdminPurchasePage> ListAsync(BillingReportPeriod p, Guid? userId, PageRequest page, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var orders = Filter(p, userId);
        int count = await orders.CountAsync(ct);
        var rows = await (from o in orders join u in db.Users on o.UserId equals u.Id
            orderby (o.PaymentResolvedAt ?? o.CreatedAt) descending, o.Id descending
            select new AdminPurchaseRow(o.Id, o.UserId, u.DisplayName, u.Email, o.PackageId, o.PackageName, o.Credits, o.AmountMinor, o.Currency, o.Provider,
                o.PaymentStatus == PurchasePaymentStatus.Pending && o.ExpiresAt <= p.GeneratedAt ? PurchasePaymentStatus.Expired : o.PaymentStatus,
                o.FulfilledAt.HasValue, o.CreatedAt, o.PaymentResolvedAt, o.FulfilledAt, o.PaymentResolvedAt ?? o.CreatedAt))
            .Skip(page.Skip).Take(page.PageSize).ToListAsync(ct);
        await tx.CommitAsync(ct);
        return new(p, userId, PagedResult<AdminPurchaseRow>.Create(rows, page, count));
    }
}
