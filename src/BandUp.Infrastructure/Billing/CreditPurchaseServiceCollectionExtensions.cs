using BandUp.Application.Features.Billing.Purchases;
using BandUp.Infrastructure.Configuration;
using BandUp.Infrastructure.Persistence;
using BandUp.Infrastructure.Persistence.Queries.Billing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace BandUp.Infrastructure.Billing;

internal static class CreditPurchaseServiceCollectionExtensions
{
    internal static IServiceCollection AddCreditPurchases(this IServiceCollection services)
    {
        services.AddSingleton<IValidateOptions<CreditPurchaseSettings>, CreditPurchaseSettingsValidator>();
        services.AddOptions<CreditPurchaseSettings>().BindConfiguration(CreditPurchaseSettings.SectionName).ValidateOnStart();
        services.AddSingleton(provider => new CreditPurchasePolicy(
            provider.GetRequiredService<IOptions<CreditPurchaseSettings>>().Value.OrderLifetimeMinutes));
        services.AddSingleton<ICreditPackageCatalog, ConfiguredCreditPackageCatalog>();
        services.AddScoped<IPurchaseOrderRepository, EfPurchaseOrderRepository>();
        services.AddScoped<IPurchaseOrderQueries, PurchaseOrderQueries>();
        services.AddScoped<ICreditQueries, CreditQueries>();
        services.AddScoped<MockPaymentGateway>();
        services.AddScoped<IPaymentGateway>(provider => provider.GetRequiredService<MockPaymentGateway>());
        services.AddScoped<IMockPaymentSimulator>(provider => provider.GetRequiredService<MockPaymentGateway>());
        services.AddScoped<PurchaseUserAccess>();
        services.AddScoped<PurchasePaymentProcessor>();
        return services;
    }
}
