using System.Globalization;
using System.Threading.RateLimiting;
using BandUp.Api.Auth;
using BandUp.Api.Errors;
using BandUp.Application.Common;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace BandUp.Api.Endpoints.Assistant;

internal sealed class AssistantLimits
{
    public int RequestsPerMinute { get; set; } = 6;
    public int MaxConcurrentRequests { get; set; } = 2;
}

internal sealed class AssistantRateLimitPolicy(IOptions<AssistantLimits> limits) : IRateLimiterPolicy<string>
{
    internal static void Add(IServiceCollection services)
    {
        services.AddOptions<AssistantLimits>().BindConfiguration("AI:Assistant")
            .Validate(options => options.RequestsPerMinute is >= 1 and <= 120 && options.MaxConcurrentRequests is >= 1 and <= 8,
                "Assistant rate and concurrency limits are out of range.").ValidateOnStart();
        services.AddRateLimiter(options =>
            options.AddPolicy<string, AssistantRateLimitPolicy>(AssistantEndpoints.RateLimitPolicy));
        services.AddKeyedSingleton<ConcurrencyLimiter>(AssistantEndpoints.RateLimitPolicy, (provider, _) =>
            new(new ConcurrencyLimiterOptions
            {
                PermitLimit = provider.GetRequiredService<IOptions<AssistantLimits>>().Value.MaxConcurrentRequests,
                QueueLimit = 0,
            }));
    }

    public RateLimitPartition<string> GetPartition(HttpContext httpContext) =>
        RateLimitPartition.GetFixedWindowLimiter(AccessTokenClaims.Read(httpContext.User)?.UserId.ToString() ?? "anonymous",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = limits.Value.RequestsPerMinute,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true,
            });

    public Func<OnRejectedContext, CancellationToken, ValueTask>? OnRejected => async (context, _) =>
    {
        var http = context.HttpContext;
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retry))
        {
            http.Response.Headers.RetryAfter = Math.Ceiling(retry.TotalSeconds).ToString(CultureInfo.InvariantCulture);
        }
        await new Error("ASSISTANT_RATE_LIMITED", "Too many Assistant requests. Try again later.",
            ErrorType.TooManyRequests).ToProblem(http).ExecuteAsync(http);
    };
}
