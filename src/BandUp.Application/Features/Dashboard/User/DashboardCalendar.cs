using BandUp.Application.Common;

namespace BandUp.Application.Features.Dashboard.User;

/// <summary>One server-supplied instant and learner calendar for a dashboard response.</summary>
public sealed class DashboardCalendar
{
    private readonly TimeZoneInfo _zone;

    private DashboardCalendar(TimeZoneInfo zone, DateTimeOffset now)
    {
        _zone = zone;
        Context = new(now.ToUniversalTime(), zone.Id, LearnerTimeZone.DateAt(now, zone));
    }

    public DashboardContextDto Context { get; }

    public DashboardDateRangeDto AccuracyPeriod =>
        new(Context.Today.AddDays(1 - DashboardMetricRules.AccuracyDays), Context.Today.AddDays(1));

    public DashboardDateRangeDto CurrentWeek
    {
        get
        {
            int daysSinceMonday = ((int)Context.Today.DayOfWeek + 6) % 7;
            DateOnly monday = Context.Today.AddDays(-daysSinceMonday);
            return new(monday, monday.AddDays(7));
        }
    }

    public DashboardDateRangeDto TrendPeriod
    {
        get
        {
            DashboardDateRangeDto week = CurrentWeek;
            return new(week.StartDate.AddDays(-7 * (DashboardMetricRules.TrendWeeks - 1)), week.EndDateExclusive);
        }
    }

    public static Result<DashboardCalendar> Create(string? timeZone, DateTimeOffset now)
    {
        Result<TimeZoneInfo> zone = LearnerTimeZone.Resolve(timeZone);
        return zone.IsSuccess ? Result<DashboardCalendar>.Success(new(zone.Value, now))
            : Result<DashboardCalendar>.Failure(zone.Error!);
    }

    public (DateTimeOffset StartInclusive, DateTimeOffset EndExclusive) UtcBounds(DashboardDateRangeDto range)
    {
        if (range.EndDateExclusive <= range.StartDate)
        {
            throw new ArgumentException("The end date must follow the start date.", nameof(range));
        }

        return (UtcDayStart(range.StartDate), UtcDayStart(range.EndDateExclusive));
    }

    public DateTimeOffset UtcDayStart(DateOnly date)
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
