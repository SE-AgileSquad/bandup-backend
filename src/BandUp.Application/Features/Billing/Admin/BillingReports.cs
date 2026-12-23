using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Identity;
using BandUp.Domain.Billing;

namespace BandUp.Application.Features.Billing.Admin;

public sealed record BillingReportFilter(Guid? UserId = null, DateOnly? From = null, DateOnly? To = null, string? TimeZone = null);
public sealed record BillingReportPeriod(DateOnly From, DateOnly To, string TimeZone, DateTimeOffset StartUtc, DateTimeOffset EndUtcExclusive, DateTimeOffset GeneratedAt);
public sealed record BillingStatusCount(PurchasePaymentStatus Status, int Count);
public sealed record BillingSales(string Currency, string Provider, int Purchases, int Buyers, decimal AmountMinor, decimal AverageAmountMinor, decimal FulfilledCredits, int AwaitingFulfillment);
public sealed record BillingPackageSales(Guid PackageId, string PackageName, int Credits, long UnitAmountMinor, string Currency, string Provider, int Purchases, int Buyers, decimal AmountMinor);
public sealed record BillingDailySales(DateOnly Date, string Currency, string Provider, int Purchases, int Buyers, decimal AmountMinor);
public sealed record BillingReportDto(BillingReportPeriod Period, Guid? UserId, int Orders, int SuccessfulPurchases, int Buyers,
    IReadOnlyList<BillingStatusCount> Statuses, IReadOnlyList<BillingSales> Sales, IReadOnlyList<BillingPackageSales> Packages, IReadOnlyList<BillingDailySales> Daily);
public sealed record AdminPurchaseRow(Guid Id, Guid UserId, string DisplayName, string Email, Guid PackageId, string PackageName,
    int Credits, long AmountMinor, string Currency, string Provider, PurchasePaymentStatus PaymentStatus, bool IsFulfilled,
    DateTimeOffset CreatedAt, DateTimeOffset? PaymentResolvedAt, DateTimeOffset? FulfilledAt, DateTimeOffset ReportedAt);
public sealed record AdminPurchasePage(BillingReportPeriod Period, Guid? UserId, PagedResult<AdminPurchaseRow> Orders);
public sealed record GetBillingReportQuery(BillingReportFilter Filter) : IQuery<BillingReportDto>;
public sealed record ListAdminPurchasesQuery(BillingReportFilter Filter, PageRequest Page) : IQuery<AdminPurchasePage>;
public interface IAdminBillingQueries
{
    Task<BillingReportDto> ReportAsync(BillingReportPeriod period, Guid? userId, CancellationToken ct);
    Task<AdminPurchasePage> ListAsync(BillingReportPeriod period, Guid? userId, PageRequest page, CancellationToken ct);
}

public static class BillingReportCalendar
{
    public static Result<BillingReportPeriod> Resolve(BillingReportFilter filter, DateTimeOffset now)
    {
        TimeZoneInfo zone;
        try { zone = TimeZoneInfo.FindSystemTimeZoneById(string.IsNullOrWhiteSpace(filter.TimeZone) ? "Asia/Tehran" : filter.TimeZone); }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        { return Invalid("timeZone", "Use a supported IANA time zone, for example Asia/Tehran or UTC."); }
        string name = zone.Id;
        if (TimeZoneInfo.TryConvertWindowsIdToIanaId(name, out string? iana)) { name = iana; }
        DateOnly today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var to = filter.To ?? today;
        var from = filter.From ?? (to.DayNumber >= 29 ? to.AddDays(-29) : DateOnly.MinValue);
        if (filter.UserId == Guid.Empty) { return Invalid("userId", "User ID cannot be empty."); }
        if (from > to) { return Invalid("to", "End date must be on or after start date."); }
        if (to == DateOnly.MaxValue || to.DayNumber - from.DayNumber >= 366)
        { return Invalid("to", "Select at most 366 inclusive days and an end date before 9999-12-31."); }
        DateTime a = from.ToDateTime(TimeOnly.MinValue), b = to.AddDays(1).ToDateTime(TimeOnly.MinValue);
        try { return Result<BillingReportPeriod>.Success(new(from, to, name, DayStart(a, zone), DayStart(b, zone), now)); }
        catch (ArgumentException) { return Invalid("from", "The date range cannot be represented in UTC."); }
    }
    private static DateTimeOffset DayStart(DateTime local, TimeZoneInfo zone)
    {
        // Some historical zones jump at midnight; start at the first valid instant.
        for (int minute = 0; zone.IsInvalidTime(local) && minute < 1440; minute++) { local = local.AddMinutes(1); }
        if (zone.IsInvalidTime(local)) { throw new ArgumentException("No valid local day boundary."); }
        if (zone.IsAmbiguousTime(local)) { return new DateTimeOffset(local, zone.GetAmbiguousTimeOffsets(local).Max()).ToUniversalTime(); }
        return TimeZoneInfo.ConvertTimeToUtc(local, zone);
    }
    private static Result<BillingReportPeriod> Invalid(string key, string value) => Result<BillingReportPeriod>.Failure(
        Error.Validation(new Dictionary<string, string[]> { [key] = [value] }));
}

public sealed class GetBillingReportHandler(ICurrentUser actor, IUserRepository users, IAdminBillingQueries queries, TimeProvider clock)
    : IQueryHandler<GetBillingReportQuery, BillingReportDto>
{
    public async Task<Result<BillingReportDto>> HandleAsync(GetBillingReportQuery query, CancellationToken ct)
    {
        if (!actor.IsAuthenticated || actor.UserId is not { } id) { return Result<BillingReportDto>.Failure(Error.Unauthorized("Sign in.")); }
        if (!await users.IsActiveSuperAdminAsync(id, ct)) { return Result<BillingReportDto>.Failure(Error.Forbidden("SuperAdmin access required.")); }
        var period = BillingReportCalendar.Resolve(query.Filter, clock.GetUtcNow());
        if (period.IsFailure) { return Result<BillingReportDto>.Failure(period.Error!); }
        if (query.Filter.UserId is { } userId && await users.GetByIdAsync(userId, ct) is null) { return Result<BillingReportDto>.Failure(Error.NotFound("User not found.")); }
        return Result<BillingReportDto>.Success(await queries.ReportAsync(period.Value, query.Filter.UserId, ct));
    }
}
public sealed class ListAdminPurchasesHandler(ICurrentUser actor, IUserRepository users, IAdminBillingQueries queries, TimeProvider clock)
    : IQueryHandler<ListAdminPurchasesQuery, AdminPurchasePage>
{
    public async Task<Result<AdminPurchasePage>> HandleAsync(ListAdminPurchasesQuery query, CancellationToken ct)
    {
        if (!actor.IsAuthenticated || actor.UserId is not { } id) { return Result<AdminPurchasePage>.Failure(Error.Unauthorized("Sign in.")); }
        if (!await users.IsActiveSuperAdminAsync(id, ct)) { return Result<AdminPurchasePage>.Failure(Error.Forbidden("SuperAdmin access required.")); }
        var period = BillingReportCalendar.Resolve(query.Filter, clock.GetUtcNow());
        if (period.IsFailure) { return Result<AdminPurchasePage>.Failure(period.Error!); }
        if (query.Filter.UserId is { } userId && await users.GetByIdAsync(userId, ct) is null) { return Result<AdminPurchasePage>.Failure(Error.NotFound("User not found.")); }
        if ((long)(query.Page.Page - 1) * query.Page.PageSize > int.MaxValue)
        { return Result<AdminPurchasePage>.Failure(Error.Validation(new Dictionary<string, string[]> { ["page"] = ["The requested page is too large."] })); }
        return Result<AdminPurchasePage>.Success(await queries.ListAsync(period.Value, query.Filter.UserId, query.Page, ct));
    }
}
