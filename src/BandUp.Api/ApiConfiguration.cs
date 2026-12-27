using BandUp.Api.Endpoints.Search;
using BandUp.Api.Endpoints.Assistant;
using BandUp.Api.Auth;
using BandUp.Api.Endpoints.Profile;
using BandUp.Api.Endpoints.Media;
using BandUp.Api.Errors;
using BandUp.Api.Endpoints.Dashboard;
using BandUp.Api.Endpoints.Writing;
using BandUp.Api.Health;
using BandUp.Api.Middleware;
using BandUp.Application.Abstractions;
using BandUp.Infrastructure;
using BandUp.Infrastructure.Configuration;
using BandUp.Infrastructure.Logging;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using Sentry;
using Serilog.Context;

namespace BandUp.Api;

/// <summary>
/// Host-level wiring: the pieces that describe how this process is exposed rather than what
/// it does. Kept out of <c>Program.cs</c> so the composition root stays readable.
/// </summary>
public static class ApiConfiguration
{
    public const string CorsPolicy = "frontend";

    private static readonly string[] AllowedMethods = ["GET", "POST", "PUT", "PATCH", "DELETE", "OPTIONS"];

    private static readonly string[] AllowedHeaders =
    [
        "Content-Type",
        "Accept",
        "Authorization",
        "X-Request-Id",
        "X-Requested-With",
        "Idempotency-Key",
    ];

    public static IServiceCollection AddApiConfiguration(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services
            .AddOptions<CorsSettings>()
            .BindConfiguration(CorsSettings.SectionName)
            .Validate(
                settings => Uri.TryCreate(settings.AllowedOrigin, UriKind.Absolute, out _),
                $"{CorsSettings.SectionName}:AllowedOrigin must be an absolute URI.")
            .ValidateOnStart();

        services
            .AddOptions<SwaggerSettings>()
            .BindConfiguration(SwaggerSettings.SectionName)
            .ValidateOnStart();

        services
            .AddOptions<ForwardedHeadersSettings>()
            .BindConfiguration(ForwardedHeadersSettings.SectionName)
            .ValidateOnStart();

        services
            .AddOptions<FeaturesSettings>()
            .BindConfiguration(FeaturesSettings.SectionName)
            .ValidateOnStart();

        services
            .AddOptions<SentrySettings>()
            .BindConfiguration(SentrySettings.SectionName)
            .ValidateOnStart();

        // Fail-fast on a bad signing key at API boot. The rules live with the binding in
        // Infrastructure; this host opts into running them at startup. The Worker never resolves
        // ITokenService, so it does not inherit the requirement for a key it would never use.
        services.AddOptions<AuthSettings>().ValidateOnStart();
        services.AddOptions<PasswordResetSettings>().ValidateOnStart();
        services.AddOptions<OtpLoginSettings>().ValidateOnStart();

        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentUser, CurrentUser>();

        services.AddCookieJwtAuthentication();
        services.AddProfileRateLimiting();
        services.AddRateLimiter(options => options.AddPolicy<string, SearchRateLimitPolicy>(SearchEndpoints.RateLimitPolicy));
        AssistantRateLimitPolicy.Add(services);

        // Singleton: the service is stateless, and endpoint groups are singletons.
        services.AddSingleton<AuthCookieService>();

        services.AddCors(options => options.AddPolicy(CorsPolicy, policy =>
        {
            string? origin = configuration[$"{CorsSettings.SectionName}:AllowedOrigin"];

            if (!string.IsNullOrWhiteSpace(origin))
            {
                policy
                    .WithOrigins(origin)
                    .AllowCredentials()
                    .WithMethods(AllowedMethods)
                    .WithHeaders(AllowedHeaders)
                    .WithExposedHeaders("Location");
            }
        }));

        services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;

            // The proxy is trusted by configuration alone: enabling the middleware is the
            // explicit decision, so known networks must not be limited to loopback.
            options.KnownIPNetworks.Clear();
            options.KnownProxies.Clear();
        });

        services.AddEndpointsApiExplorer();
        services.AddSwaggerGen(options =>
        {
            options.SwaggerDoc("v1", new OpenApiInfo
            {
                Title = "BandUp API",
                Version = "v1",
                Description = "IELTS Reading and Writing preparation platform.",
            });
            options.AddSecurityDefinition(WritingOpenApiFilter.SessionScheme, new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.ApiKey,
                In = ParameterLocation.Cookie,
                Name = configuration[$"{AuthSettings.SectionName}:AccessCookieName"] ?? new AuthSettings().AccessCookieName,
                Description = "Access cookie issued by the existing BandUp sign-in flow.",
            });
            options.OperationFilter<WritingOpenApiFilter>();
            options.OperationFilter<DashboardOpenApiFilter>();
            options.OperationFilter<ProfileOpenApiFilter>();
            options.OperationFilter<SearchOpenApiFilter>();
            options.OperationFilter<AssistantOpenApiFilter>();
            options.OperationFilter<LearnerPhotoOpenApiFilter>();
        });

        services.AddProblemDetails();
        services.AddExceptionHandler<BandUpExceptionHandler>();

        services
            .AddHealthChecks()
            .AddCheck<PostgresHealthCheck>(
                HealthCheckNames.Postgres,
                failureStatus: null,
                tags: [HealthCheckNames.DependencyTag],
                timeout: HealthCheckNames.Timeout)
            .AddCheck<CacheHealthCheck>(
                HealthCheckNames.Cache,
                failureStatus: null,
                tags: [HealthCheckNames.DependencyTag],
                timeout: HealthCheckNames.Timeout)
            .AddCheck<RabbitMqHealthCheck>(
                HealthCheckNames.RabbitMq,
                failureStatus: null,
                tags: [HealthCheckNames.DependencyTag],
                timeout: HealthCheckNames.Timeout)
            .AddCheck<PendingMigrationsHealthCheck>(
                HealthCheckNames.Migrations,
                failureStatus: null,
                tags: [HealthCheckNames.ReadyTag],
                timeout: HealthCheckNames.Timeout);

        return services;
    }

    public static WebApplication UseApiConfiguration(
        this WebApplication app,
        IConfiguration configuration)
    {
        IOptions<ForwardedHeadersSettings> forwarded =
            app.Services.GetRequiredService<IOptions<ForwardedHeadersSettings>>();

        if (forwarded.Value.Enabled)
        {
            app.UseForwardedHeaders();
        }

        app.Use(async (context, next) =>
        {
            if (context.GetEndpoint()?.Metadata.GetMetadata<PrivateLearnerPhotoResponse>() is not null)
            {
                context.Response.OnStarting(() =>
                {
                    context.Response.Headers.CacheControl = "private, no-store";
                    context.Response.Headers.XContentTypeOptions = "nosniff";
                    return Task.CompletedTask;
                });
            }
            await next(context);
        });

        app.Use(async (context, next) =>
        {
            if (context.GetEndpoint()?.Metadata.GetMetadata<PrivateLearnerResponse>() is not null ||
                context.Request.Path.StartsWithSegments("/api/dashboard") ||
                context.Request.Path.StartsWithSegments("/api/admin/billing") ||
                context.Request.Path.StartsWithSegments("/api/profile") ||
                context.Request.Path.Equals("/api/auth/me"))
            {
                // Run before authorization so challenges and exception responses are private too.
                context.Response.OnStarting(() =>
                {
                    context.Response.Headers.CacheControl = "no-store";
                    return Task.CompletedTask;
                });
            }
            await next(context);
        });

        app.Use(async (context, next) =>
        {
            bool assistant = context.GetEndpoint()?.Metadata.GetMetadata<AssistantRequestMetadata>() is not null ||
                WritingTelemetryBoundary.IsAssistantUrl(context.Request.Path.Value);
            if (!assistant && context.GetEndpoint()?.Metadata.GetMetadata<PrivateWritingResponse>() is null &&
                !WritingTelemetryBoundary.IsWritingUrl(context.Request.Path.Value))
            {
                await next(context);
                return;
            }

            // Cover authentication, data access and exception handling with the same privacy boundary.
            using var privacy = WritingTelemetryBoundary.Enter();
            string tag = assistant ? BandUpLogProperties.PrivateAssistantRequest : BandUpLogProperties.PrivateWritingRequest;
            using var logScope = LogContext.PushProperty(tag, true);
            using var telemetryScope = SentrySdk.PushScope();
            SentrySdk.ConfigureScope(scope =>
            {
                scope.SetTag(tag, "true");
                scope.Transaction?.SetTag(tag, "true");
            });
            context.Response.OnStarting(() =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return Task.CompletedTask;
            });
            await next(context);
        });
        app.UseExceptionHandler();
        app.UseMiddleware<RequestIdMiddleware>();
        app.UseMiddleware<RequestLoggingMiddleware>();
        app.UseCors(CorsPolicy);
        app.UseAuthentication();
        app.UseAuthorization();

        // Keep preflights and authorization ahead of CSRF checks for state-changing requests.
        app.UseMiddleware<CsrfMiddleware>();
        app.UseRateLimiter();

        IOptions<SwaggerSettings> swagger = app.Services.GetRequiredService<IOptions<SwaggerSettings>>();

        if (swagger.Value.Enabled)
        {
            app.UseSwagger();
            app.UseSwaggerUI(options =>
            {
                options.RoutePrefix = "swagger";

                if (app.Environment.IsDevelopment())
                {
                    options.UseRequestInterceptor("""
                        function (request) {
                            const url = new URL(request.url, window.location.href);
                            const method = (request.method || 'GET').toUpperCase();
                            const headers = request.headers || {};
                            let contentType = Object.entries(headers).find(([name]) => name.toLowerCase() === 'content-type');
                            if (url.origin === window.location.origin && url.pathname.startsWith('/api/') &&
                                !['GET', 'HEAD', 'OPTIONS', 'TRACE'].includes(method)) {
                                const emptyBody = request.body == null || request.body === '';
                                if (!contentType && emptyBody) {
                                    headers['Content-Type'] = 'application/json';
                                    contentType = ['Content-Type', 'application/json'];
                                }
                                if (contentType && String(contentType[1]).toLowerCase().startsWith('application/json')) {
                                    if (emptyBody) {
                                        request.body = '{}';
                                    }
                                    headers['X-Requested-With'] = 'bandup';
                                    request.headers = headers;
                                }
                                else if (contentType && String(contentType[1]).toLowerCase().startsWith('multipart/form-data')) {
                                    headers['X-Requested-With'] = 'bandup';
                                    request.headers = headers;
                                }
                            }
                            return request;
                        }
                        """);
                }
            });

            app.MapGet("/", () => Results.Redirect("/swagger"))
                .ExcludeFromDescription();
        }

        return app;
    }
}
