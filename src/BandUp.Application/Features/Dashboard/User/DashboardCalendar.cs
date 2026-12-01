using BandUp.Application.Common;

namespace BandUp.Application.Features.Dashboard.User;

/// <summary>One server-supplied instant and learner calendar for a dashboard response.</summary>
public sealed class DashboardCalendar
{
    private readonly TimeZoneInfo _zone;

    private DashboardCalendar(TimeZoneInfo zone, DateTimeOffset now)
    {
        _zone = zone;
        Context = new(now.ToUniversalTime(), zone.Id,
            DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime));
    }

    public DashboardContextDto Context { get; }

    public DashboardDateRangeDto AccuracyPeriod =>
        new(Context.Today.AddDays(1 - DashboardMetricRules.AccuracyDays), Context.Today.AddDays(1));

    public DashboardDateRangeDto TrendPeriod
    {
        get
        {
            int daysSinceMonday = ((int)Context.Today.DayOfWeek + 6) % 7;
            DateOnly monday = Context.Today.AddDays(-daysSinceMonday);
            return new(monday.AddDays(-7 * (DashboardMetricRules.TrendWeeks - 1)), monday.AddDays(7));
        }
    }

    public static Result<DashboardCalendar> Create(string? timeZone, DateTimeOffset now)
    {
        string id = timeZone ?? "UTC";
        if (id.Length is 0 or > 100 ||
            (id != "UTC" && !TimeZoneInfo.TryConvertIanaIdToWindowsId(id, out _)) ||
            !TimeZoneInfo.TryFindSystemTimeZoneById(id, out TimeZoneInfo? zone))
        {
            return Result<DashboardCalendar>.Failure(Error.Validation(
                new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["timeZone"] = ["Send a valid IANA timezone, or omit timeZone to use UTC."],
                }));
        }

        return Result<DashboardCalendar>.Success(new(zone, now));
    }

    public (DateTimeOffset StartInclusive, DateTimeOffset EndExclusive) UtcBounds(DashboardDateRangeDto range)
    {
        if (range.EndDateExclusive <= range.StartDate)
        {
            throw new ArgumentException("The end date must follow the start date.", nameof(range));
        }

        return (StartOfDayUtc(range.StartDate), StartOfDayUtc(range.EndDateExclusive));
    }

    private DateTimeOffset StartOfDayUtc(DateOnly date)
    {
        DateTime local = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        // Some zones change clocks at midnight rather than later in the morning.
        while (_zone.IsInvalidTime(local))
        {
            local = local.AddMinutes(1);
        }

        TimeSpan offset = _zone.IsAmbiguousTime(local)
            ? _zone.GetAmbiguousTimeOffsets(local).Max()
            : _zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }
}
