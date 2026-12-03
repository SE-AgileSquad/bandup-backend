using BandUp.Application.Features.Identity.Registration;
using BandUp.Infrastructure.Configuration;
using BandUp.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace BandUp.Infrastructure.Security;

internal static class RegistrationServiceCollectionExtensions
{
    internal static IServiceCollection AddRegistrationVerification(this IServiceCollection services)
    {
        // Separate MAC purposes and quota namespaces reuse the already configured master key/provider.
        services.AddSingleton<IRegistrationCodeProtector, RegistrationCodeProtector>();
        services.AddSingleton<RegistrationRateLimitKeys>();
        services.AddSingleton<IRegistrationRateLimiter>(provider =>
            string.Equals(provider.GetRequiredService<IOptions<OtpLoginSettings>>().Value.RateLimitProvider,
                ServiceProviders.InMemory, StringComparison.OrdinalIgnoreCase)
                ? new InMemoryRegistrationRateLimiter(provider.GetRequiredService<RegistrationRateLimitKeys>(), provider.GetRequiredService<TimeProvider>())
                : new RedisRegistrationRateLimiter(provider.GetRequiredService<IConnectionMultiplexer>(), provider.GetRequiredService<RegistrationRateLimitKeys>()));
        services.AddScoped<IRegistrationStore, EfRegistrationStore>();
        return services;
    }
}
