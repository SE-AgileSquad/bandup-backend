namespace BandUp.Application.Common;

public static class LearnerTimeZone
{
    public static Result<TimeZoneInfo> Resolve(string? timeZone)
    {
        string id = timeZone ?? "UTC";
        if (id.Length is 0 or > 100 ||
            (id != "UTC" && !TimeZoneInfo.TryConvertIanaIdToWindowsId(id, out _)) ||
            !TimeZoneInfo.TryFindSystemTimeZoneById(id, out TimeZoneInfo? zone))
        {
            return Result<TimeZoneInfo>.Failure(Error.Validation(
                new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["timeZone"] = ["Send a valid IANA timezone, or omit timeZone to use UTC."],
                }));
        }

        return Result<TimeZoneInfo>.Success(zone);
    }

    public static DateOnly DateAt(DateTimeOffset instant, TimeZoneInfo zone) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, zone).DateTime);
}
