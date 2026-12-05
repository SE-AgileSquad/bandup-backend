using System.Globalization;
using System.Threading.RateLimiting;
using BandUp.Api.Auth;
using BandUp.Api.Errors;
using BandUp.Application.Common;

namespace BandUp.Api.Endpoints.Profile;

internal static class ProfileRateLimiting
{
    public const string PolicyName = "profile-password-change";

    public static IServiceCollection AddProfileRateLimiting(this IServiceCollection services) =>
        services.AddRateLimiter(options =>
        {
            options.AddPolicy(PolicyName, http => RateLimitPartition.GetFixedWindowLimiter(
                AccessTokenClaims.Read(http.User)?.UserId.ToString() ?? "anonymous",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 5, Window = TimeSpan.FromMinutes(1), QueueLimit = 0, AutoReplenishment = true,
                }));
            options.OnRejected = async (context, ct) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retry))
                {
                    context.HttpContext.Response.Headers.RetryAfter = Math.Ceiling(retry.TotalSeconds).ToString(CultureInfo.InvariantCulture);
                }
                await new Error("PASSWORD_CHANGE_RATE_LIMITED", "Too many password-change attempts. Try again later.",
                    ErrorType.TooManyRequests).ToProblem(context.HttpContext).ExecuteAsync(context.HttpContext);
            };
        });
}
