using BandUp.Application.Abstractions;
using BandUp.Application.Features.Assistant;
using BandUp.Application.Features.Writing.Finalization;
using BandUp.Infrastructure.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace BandUp.Infrastructure.AI;

internal static class LanguageModelRegistration
{
    internal const string HttpClientName = "AvalAI";

    internal static void AddLanguageModelClients(this IServiceCollection services)
    {
        services.AddOptions<AvalAiSettings>().BindConfiguration(AvalAiSettings.SectionName);
        services.AddOptions<AssistantSettings>().BindConfiguration(AssistantSettings.SectionName)
            .Validate(settings => settings.IsValid(), "Invalid Assistant provider or timeout settings.")
            .ValidateOnStart();
        services.AddSingleton(provider =>
        {
            var settings = provider.GetRequiredService<IOptions<AssistantSettings>>().Value;
            return new AssistantExecutionOptions(settings.Enabled, settings.RequestTimeout);
        });

        services.AddHttpClient(HttpClientName, client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                // Skip the HTTP diagnostic handler, which can publish raw request and response objects.
                ActivityHeadersPropagator = null,
                AllowAutoRedirect = false,
                UseCookies = false,
                MaxResponseDrainSize = 0,
            })
            .RemoveAllLoggers();

        services.TryAddTransient<ILanguageModelClient>(provider => new WritingLanguageModelClient(Create(
            provider,
            provider.GetRequiredService<IOptions<AvalAiSettings>>(),
            provider.GetRequiredService<WritingProcessingOptions>().RequestTimeout)));

        services.AddKeyedTransient<ILanguageModelClient>(AssistantModelResponse.ClientKey, (provider, _) =>
        {
            var settings = provider.GetRequiredService<IOptions<AssistantSettings>>().Value;
            return Create(provider, Options.Create(settings.AvalAI), settings.RequestTimeout, settings.Enabled);
        });
    }

    private static AvalAiLanguageModelClient Create(IServiceProvider services, IOptions<AvalAiSettings> settings,
        TimeSpan requestTimeout, bool enabled = true) => new(
        services.GetRequiredService<IHttpClientFactory>().CreateClient(HttpClientName),
        settings, requestTimeout, services.GetRequiredService<TimeProvider>(), enabled);
}
