using BandUp.Application.Common;

namespace BandUp.Api.Endpoints;

internal static class TimeZoneQueryParameter
{
    public static Result<string?> Read(HttpRequest request, string? timeZone)
    {
        if (!request.Query.TryGetValue("timeZone", out var values))
        {
            return Result<string?>.Success(timeZone);
        }
        if (values.Count != 1)
        {
            return Result<string?>.Failure(Error.Validation(
                new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["timeZone"] = ["Send one IANA timezone value."],
                }));
        }
        return Result<string?>.Success(values[0] ?? string.Empty);
    }
}
