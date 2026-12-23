using BandUp.Application.Features.Billing.Admin;
using Shouldly;
namespace BandUp.UnitTests.Features.Billing;
public sealed class AdminBillingCalendarTests
{
    private static readonly DateTimeOffset Now = new(2026, 4, 1, 0, 0, 0, TimeSpan.Zero);
    [Fact]
    public void Same_Date_Selects_One_Whole_Tehran_Day()
    {
        var result = BillingReportCalendar.Resolve(new(From: new(2026,1,2), To: new(2026,1,2)), Now);
        result.IsSuccess.ShouldBeTrue();
        result.Value.StartUtc.ShouldBe(new DateTimeOffset(2026,1,1,20,30,0,TimeSpan.Zero));
        result.Value.EndUtcExclusive.ShouldBe(result.Value.StartUtc.AddDays(1));
    }
    [Theory]
    [InlineData(2026,3,8,23)]
    [InlineData(2026,11,1,25)]
    public void Local_Days_Are_Not_Always_24_Hours(int year, int month, int day, int hours)
    {
        var date = new DateOnly(year,month,day);
        var result = BillingReportCalendar.Resolve(new(From: date, To: date, TimeZone: "America/New_York"), Now);
        result.IsSuccess.ShouldBeTrue();
        (result.Value.EndUtcExclusive - result.Value.StartUtc).TotalHours.ShouldBe(hours);
    }
    [Fact]
    public void Defaults_Are_Thirty_Days_And_From_Only_Extends_To_Today()
    {
        var defaults = BillingReportCalendar.Resolve(new(), Now).Value;
        (defaults.To.DayNumber - defaults.From.DayNumber).ShouldBe(29);
        var from = BillingReportCalendar.Resolve(new(From: defaults.To.AddDays(-2)), Now).Value;
        from.To.ShouldBe(defaults.To);
    }
    [Fact]
    public void Leap_Year_Inclusive_Window_Has_366_Days_And_Rejects_Larger_Ranges()
    {
        BillingReportCalendar.Resolve(new(From: new(2024,1,1), To: new(2024,12,31)), Now).IsSuccess.ShouldBeTrue();
        BillingReportCalendar.Resolve(new(From: new(2024,1,1), To: new(2025,1,1)), Now).IsFailure.ShouldBeTrue();
    }
}
