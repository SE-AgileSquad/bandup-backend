using BandUp.Application.Common;
using BandUp.Application.Features.Dashboard.User;

namespace BandUp.UnitTests.Features.Dashboard;

public sealed class UserDashboardPolicyTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void DASH_08_Accuracy_Uses_Question_Weighted_Counts_And_One_Decimal_Place()
    {
        Assert.Equal(75m, DashboardMetricRules.AccuracyPercent(8 + 1, 10 + 2));
        Assert.Equal(6.3m, DashboardMetricRules.AccuracyPercent(1, 16));
        Assert.Equal(0m, DashboardMetricRules.AccuracyPercent(0, 10));
        Assert.Null(DashboardMetricRules.AccuracyPercent(0, 0));
        Assert.Equal(100m, DashboardMetricRules.AccuracyPercent(long.MaxValue, long.MaxValue));
        Assert.Throws<ArgumentOutOfRangeException>(() => DashboardMetricRules.AccuracyPercent(2, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => DashboardMetricRules.AccuracyPercent(-1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => DashboardMetricRules.AccuracyPercent(0, -1));
    }

    [Fact]
    public void DASH_09_Missing_Timezone_Uses_UTC_And_Server_Instant_Is_Normalized()
    {
        DateTimeOffset instant = new(2026, 12, 1, 1, 0, 0, TimeSpan.FromHours(3.5));
        DashboardCalendar calendar = DashboardCalendar.Create(null, instant).Value;
        Assert.Equal("UTC", calendar.Context.TimeZone);
        Assert.Equal(new DateOnly(2026, 11, 30), calendar.Context.Today);
        Assert.Equal(instant.ToUniversalTime(), calendar.Context.GeneratedAt);
        Assert.Equal(TimeSpan.Zero, calendar.Context.GeneratedAt.Offset);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("Unknown/Zone")]
    [InlineData("Iran Standard Time")]
    public void DASH_10_Invalid_Or_Windows_Timezone_Is_A_Validation_Failure(string zone)
    {
        Result<DashboardCalendar> result = DashboardCalendar.Create(zone, Now);
        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.Validation, result.Error!.Type);
        Assert.Equal(Error.ValidationCode, result.Error.Code);
        Assert.Contains("timeZone", result.Error.ValidationErrors.Keys);
    }

    [Fact]
    public void DASH_11_Periods_Use_The_Learners_Date_And_Monday_Weeks()
    {
        DateTimeOffset instant = new(2026, 11, 30, 22, 0, 0, TimeSpan.Zero);
        DashboardCalendar calendar = DashboardCalendar.Create("Asia/Tehran", instant).Value;
        Assert.Equal(new DateOnly(2026, 12, 1), calendar.Context.Today);
        Assert.Equal(new DashboardDateRangeDto(new(2026, 11, 2), new(2026, 12, 2)), calendar.AccuracyPeriod);
        Assert.Equal(new DashboardDateRangeDto(new(2026, 10, 12), new(2026, 12, 7)), calendar.TrendPeriod);
        var bounds = calendar.UtcBounds(calendar.AccuracyPeriod);
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 20, 30, 0, TimeSpan.Zero), bounds.StartInclusive);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 20, 30, 0, TimeSpan.Zero), bounds.EndExclusive);
    }

    [Theory]
    [InlineData(2026, 3, 8, 23)]
    [InlineData(2026, 11, 1, 25)]
    public void DASH_12_Calendar_Days_Are_Not_Assumed_To_Be_24_Hours(int year, int month, int day, int hours)
    {
        DashboardCalendar calendar = DashboardCalendar.Create("America/New_York", Now).Value;
        DateOnly date = new(year, month, day);
        var bounds = calendar.UtcBounds(new(date, date.AddDays(1)));
        Assert.Equal(TimeSpan.FromHours(hours), bounds.EndExclusive - bounds.StartInclusive);
    }

    [Fact]
    public void DASH_13_A_Skipped_Midnight_Uses_The_First_Valid_Local_Time()
    {
        DashboardCalendar calendar = DashboardCalendar.Create("America/Sao_Paulo", Now).Value;
        var bounds = calendar.UtcBounds(new(new(2018, 11, 4), new(2018, 11, 5)));
        Assert.Equal(new DateTimeOffset(2018, 11, 4, 3, 0, 0, TimeSpan.Zero), bounds.StartInclusive);
        Assert.Equal(TimeSpan.FromHours(23), bounds.EndExclusive - bounds.StartInclusive);
    }

    [Fact]
    public void DASH_14_An_Ambiguous_Midnight_Selects_The_Earlier_Instant()
    {
        DashboardCalendar calendar = DashboardCalendar.Create("America/Havana", Now).Value;
        var bounds = calendar.UtcBounds(new(new(2018, 11, 4), new(2018, 11, 5)));
        Assert.Equal(new DateTimeOffset(2018, 11, 4, 4, 0, 0, TimeSpan.Zero), bounds.StartInclusive);
        Assert.Equal(TimeSpan.FromHours(25), bounds.EndExclusive - bounds.StartInclusive);
    }

    [Fact]
    public void DASH_16_An_Empty_Date_Range_Is_A_Programming_Error()
    {
        DashboardCalendar calendar = DashboardCalendar.Create(null, Now).Value;
        Assert.Throws<ArgumentException>(() => calendar.UtcBounds(new(new(2026, 12, 1), new(2026, 12, 1))));
        Assert.True(DashboardCalendar.Create(new string('a', 101), Now).IsFailure);
    }
}
