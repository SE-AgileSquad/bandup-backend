using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Assistant;
using BandUp.Application.Features.Dashboard.User;
using BandUp.Application.Features.Writing;
using BandUp.Application.Features.Writing.Evaluation;
using BandUp.Application.Features.Writing.Finalization;
using BandUp.Application.Features.Writing.Publishing;
using BandUp.Contracts.Messages;
using BandUp.Infrastructure.AI;
using BandUp.Infrastructure.Configuration;
using BandUp.Infrastructure.Messaging;
using BandUp.IntegrationTests.Infrastructure;
using BandUp.Worker;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Sentry;
using Sentry.AspNetCore;
using Sentry.Extensions.Logging;
using Sentry.Extensibility;
using Sentry.Protocol.Envelopes;

namespace BandUp.IntegrationTests;

[Collection(BandUpCollection.Name)]
public sealed class WritingSentryPrivacyTests(BandUpTestEnvironment environment) : WritingAcceptanceFixture(environment)
{
    private const string OfflineDsn = "http://public@127.0.0.1:1/42";
    private const string ApiPrivate = "synthetic_private_api";
    private const string Malformed = "synthetic_private_malformed";
    private const string Boundary = "synthetic_private_boundary";
    private const string DashboardPrivate = "synthetic_private_dashboard";
    private const string DashboardBoundary = "synthetic_private_dashboard_boundary";
    private const string Publication = "synthetic_private_publication";
    private const string Expiration = "synthetic_private_expiration";
    private const string EvaluationQuestion = "synthetic_private_task_question";
    private const string EvaluationEssay = "synthetic_private_essay";
    private const string EvaluationResponse = "synthetic_private_provider_response";
    private const string EvaluationKey = "synthetic-private-provider-key";
    private const string ExecutionFeedback = "synthetic_private_execution_feedback";

    [Fact]
    public async Task ApiTransportDropsPrivateFailuresMalformedRequestsAndBoundaryCaptures()
    {
        var transport = new OfflineTransport();
        try
        {
            await using var factory = new BandUpApiFactory(TestEnvironment, overrides: new()
            {
                ["Sentry:Dsn"] = OfflineDsn,
                ["Features:WritingSubmissionEnabled"] = "true",
            }, configureServices: services =>
            {
                services.PostConfigure<SentryAspNetCoreOptions>(options => OfflineOptions(options, transport));
                services.AddSingleton<BoundaryProbe>();
                services.AddSingleton<IStartupFilter>(sp => sp.GetRequiredService<BoundaryProbe>());
                services.AddScoped<IPipelineBehavior<ListWritingPromptsQuery, WritingPromptListDto>, ApiProbe>();
                services.AddScoped<IPipelineBehavior<GetDashboardLatestWritingQuery, DashboardLatestWritingResponse>, DashboardProbe>();
            });
            using var client = ContentTestData.CreateClient(factory);
            Assert.True(SentrySdk.IsEnabled);
            var owner = await ContentTestData.RegisterAndLoginAsync(factory, client, "sentry-synthetic");
            using var prompts = ContentTestData.Get("/api/writing/prompts", owner);
            using var failure = await client.SendAsync(prompts);
            Assert.Equal(HttpStatusCode.InternalServerError, failure.StatusCode);

            using var malformed = ContentTestData.Send(HttpMethod.Post, "/api/writing/submissions", owner);
            malformed.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
            malformed.Headers.Add("X-Synthetic-Private", Malformed);
            malformed.Content = new StringContent($"{{\"{Malformed}\":", Encoding.UTF8, "application/json");
            using var rejected = await client.SendAsync(malformed);
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);

            using var dashboard = ContentTestData.Get("/api/dashboard/latest-writing/?timeZone=UTC", owner);
            using var dashboardFailure = await client.SendAsync(dashboard);
            Assert.Equal(HttpStatusCode.InternalServerError, dashboardFailure.StatusCode);
            Assert.True(dashboardFailure.Headers.CacheControl?.NoStore);
            Assert.DoesNotContain(DashboardPrivate, await dashboardFailure.Content.ReadAsStringAsync(), StringComparison.Ordinal);

            using var ordinary = await client.GetAsync("/api/system/time");
            Assert.Equal(HttpStatusCode.OK, ordinary.StatusCode);
            var boundary = factory.Services.GetRequiredService<BoundaryProbe>();
            await Task.WhenAll(boundary.WritingRequestsCaptured.Task, boundary.AllowedCaptured.Task)
                .WaitAsync(TimeSpan.FromSeconds(10));
            CaptureAllowed("api");
            await SentrySdk.FlushAsync(TimeSpan.FromSeconds(10));
            AssertExport(transport, "api", ApiPrivate, Malformed, Boundary, DashboardPrivate, DashboardBoundary);
            Assert.Contains(transport.Payloads, payload => payload.Contains("allowed-after-writing-request", StringComparison.Ordinal));
        }
        finally
        {
            SentrySdk.Close();
        }
    }

    [Fact]
    public async Task AssistantSuppressesSensitiveTelemetryAcrossAuthBindingPipelineAndUnwind()
    {
        const string privateRequestId = "synthetic-private-assistant-request-id";
        const string privateQuestion = "synthetic-private-assistant-question";
        const string malformed = "synthetic-private-assistant-binding";
        const string path = "/api/assistant/ask";
        var transport = new OfflineTransport();
        var logs = new TestLogSink();
        try
        {
            await using var factory = new BandUpApiFactory(TestEnvironment, logSink: logs, overrides: new()
            {
                ["Sentry:Dsn"] = OfflineDsn,
                ["AI:Assistant:Enabled"] = "true",
                ["AI:Assistant:AvalAI:ApiKey"] = "synthetic-assistant-config-key",
            }, configureServices: services =>
            {
                services.PostConfigure<SentryAspNetCoreOptions>(options => OfflineOptions(options, transport));
                services.AddSingleton<AssistantBoundaryProbe>();
                services.AddSingleton<IStartupFilter>(sp => sp.GetRequiredService<AssistantBoundaryProbe>());
                services.AddScoped<IPipelineBehavior<AskAssistantQuery, AssistantAnswer>, AssistantPrivateProbe>();
            });
            using var client = ContentTestData.CreateClient(factory);
            var user = await ContentTestData.RegisterAndLoginAsync(factory, client, "assistant-privacy");
            logs.Clear();
            using var anonymous = await client.PostAsync(path, new StringContent(malformed));
            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
            Assert.True(anonymous.Headers.CacheControl?.NoStore);

            using var malformedRequest = ContentTestData.Send(HttpMethod.Post, path, user);
            malformedRequest.Content = new StringContent($"{{\"{malformed}\":", Encoding.UTF8, "application/json");
            using var rejected = await client.SendAsync(malformedRequest);
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
            Assert.True(rejected.Headers.CacheControl?.NoStore);

            using var request = ContentTestData.Send(HttpMethod.Post, path + "/", user, new { question = privateQuestion });
            request.Headers.Add("X-Request-Id", privateRequestId);
            using var failed = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
            Assert.True(failed.Headers.CacheControl?.NoStore);
            Assert.DoesNotContain(privateQuestion, await failed.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            Assert.NotEqual(privateRequestId, Assert.Single(failed.Headers.GetValues("X-Request-Id")));

            await factory.Services.GetRequiredService<AssistantBoundaryProbe>().Captured.Task.WaitAsync(TimeSpan.FromSeconds(10));
            CaptureAllowed("assistant-api");
            await SentrySdk.FlushAsync(TimeSpan.FromSeconds(10));
            string[] sensitive = [privateQuestion, malformed, privateRequestId, AssistantBoundaryProbe.Marker,
                .. AssistantPrivateProbe.Markers];
            AssertExport(transport, "assistant-api", sensitive);
            Assert.NotNull(await logs.WaitForAsync(evt => evt.Properties.TryGetValue("route", out var route) &&
                route.ToString().Contains(path, StringComparison.Ordinal)));
            foreach (var item in logs.Events)
            {
                Assert.DoesNotContain(sensitive, marker => item.RenderMessage().Contains(marker, StringComparison.Ordinal) ||
                    item.Properties.Values.Any(value => value.ToString().Contains(marker, StringComparison.Ordinal)));
                Assert.False(item.Properties.ContainsKey("userId"));
            }
        }
        finally
        {
            SentrySdk.Close();
        }
    }

    [Fact]
    public async Task RealWorkerTransportDropsWritingCycleFailuresWithoutContaminatingAllowedTelemetry()
    {
        var clock = new TestClock();
        var probes = new WorkerProbes();
        // Seed through acceptance with Sentry disabled before initializing the Worker hub.
        await using (var setup = Factory(clock))
        {
            var (owner, command) = await Seed(setup, balance: 2);
            using var scope = Scope(setup, owner);
            var accepted = (await Send(scope, command)).Value;
            probes.Submission = accepted.SubmissionId;
            clock.Advance(TimeSpan.FromMinutes(5));
            probes.EvaluationSubmission = (await Send(scope, command with { IdempotencyKey = Guid.NewGuid() })).Value.SubmissionId;
        }

        var transport = new OfflineTransport();
        var settings = TestEnvironment.SettingsFor(MigratedConnectionString);
        settings["Sentry:Dsn"] = OfflineDsn;
        settings["Features:WritingSubmissionEnabled"] = "false";
        settings["Writing:Publishing:ExpirationBatchSize"] = "100";
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var logs = new TestLogSink();
        using var worker = WorkerHost.Build([], logs, configure: builder =>
        {
            builder.Configuration.AddInMemoryCollection(settings);
            builder.Services.AddSingleton<TimeProvider>(clock);
            builder.Services.AddSingleton(probes);
            builder.Services.AddSingleton<ILanguageModelClient, PrivateExecutionModel>();
            builder.Services.PostConfigure<SentryLoggingOptions>(options => OfflineOptions(options, transport));
            builder.Services.AddScoped<IPipelineBehavior<ReserveWritingPublication, WritingPublishReservation?>, PublicationProbe>();
            builder.Services.AddScoped<IPipelineBehavior<ExpireWriting, bool>, ExpirationProbe>();
            builder.Services.AddScoped<IPipelineBehavior<CompleteWriting, bool>, PrivateCompletionProbe>();
        });
        await worker.StartAsync(limit.Token);
        try
        {
            Assert.True(SentrySdk.IsEnabled);
            await probes.PublicationSeen.Task.WaitAsync(limit.Token);
            await probes.ExpirationSeen.Task.WaitAsync(limit.Token);
            using var providerHttp = new HttpClient(new PrivateEvaluationHandler(
                worker.Services.GetRequiredService<ILoggerFactory>().CreateLogger("SyntheticProvider")));
            ILanguageModelClient client = new WritingLanguageModelClient(new(providerHttp,
                Microsoft.Extensions.Options.Options.Create(new AvalAiSettings { ApiKey = EvaluationKey }),
                new WritingProcessingOptions().RequestTimeout, clock));
            var evaluation = await client.GenerateAsync(WritingEvaluationPrompt.Create(EvaluationQuestion, EvaluationEssay),
                TimeSpan.FromSeconds(5), limit.Token);
            Assert.Equal(LanguageModelFailure.InvalidFeedback, evaluation.Failure);
            Assert.Null(evaluation.Json);
            await worker.Services.GetRequiredService<IDirectMessagePublisher>()
                .PublishAsync(new WritingEvaluationRequestedV1(probes.EvaluationSubmission), limit.Token);
            await probes.EvaluationCompleted.Task.WaitAsync(limit.Token);
            worker.Services.GetRequiredService<ILoggerFactory>().CreateLogger("WritingPrivacyTest")
                .LogInformation("Allowed Worker log after evaluation");
            CaptureAllowed("worker");
        }
        finally
        {
            using var shutdown = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await worker.StopAsync(shutdown.Token);
        }
        Assert.False(SentrySdk.IsEnabled);
        AssertExport(transport, "worker", Publication, Expiration,
            EvaluationQuestion, EvaluationEssay, EvaluationResponse, EvaluationKey, ExecutionFeedback);
        var rendered = string.Join("\n", logs.Events.Select(entry => entry.RenderMessage()));
        Assert.Contains("Allowed Worker log after evaluation", rendered, StringComparison.Ordinal);
        foreach (var marker in new[] { EvaluationQuestion, EvaluationEssay, EvaluationResponse, EvaluationKey, ExecutionFeedback })
        {
            Assert.DoesNotContain(marker, rendered, StringComparison.Ordinal);
        }
    }

    private sealed class PrivateEvaluationHandler(ILogger logger) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            using var input = JsonDocument.Parse(body.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!);
            string[] markers =
            [
                input.RootElement.GetProperty("taskQuestion").GetString()!,
                input.RootElement.GetProperty("essay").GetString()!,
                request.Headers.Authorization!.ToString(),
                EvaluationResponse
            ];
            foreach (var marker in markers)
            {
                CapturePrivate(marker);
                logger.LogError("{SyntheticPrivatePayload}", marker);
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(EvaluationResponse) };
        }
    }

    private static void OfflineOptions(SentryOptions options, OfflineTransport transport)
    {
        options.Dsn = OfflineDsn;
        options.Transport = transport;
        options.EnableBackpressureHandling = false;
        options.DisableFileWrite = true;
        options.TracesSampleRate = 1;
        options.EnableLogs = true;
        options.CreateHttpMessageHandler = () => new RejectNetwork();
    }

    private static void CaptureAllowed(string host)
    {
        using var scope = SentrySdk.PushScope();
        SentrySdk.AddBreadcrumb($"allowed-breadcrumb-{host}");
        SentrySdk.CaptureMessage($"allowed-event-{host}");
        SentrySdk.StartTransaction($"allowed-transaction-{host}", "privacy-test").Finish();
        SentrySdk.Logger.LogInfo($"allowed-log-{host}");
        SentrySdk.Metrics.EmitCounter($"allowed_counter_{host}", 1);
    }

    private static void CapturePrivate(string marker)
    {
        SentrySdk.AddBreadcrumb(marker);
        SentrySdk.CaptureEvent(PrivateEvent(marker, "http://localhost/api/writing/submissions"));
        SentrySdk.StartTransaction(marker, "privacy-test").Finish();
        SentrySdk.Logger.LogError(marker);
        SentrySdk.Metrics.EmitCounter(marker, 1);
    }

    private static SentryEvent PrivateEvent(string marker, string url)
    {
        var request = new SentryRequest { Url = url, Data = marker };
        request.Headers["X-Synthetic-Private"] = marker;
        return new SentryEvent(new InvalidOperationException(marker)) { Request = request };
    }

    private static void AssertExport(OfflineTransport transport, string host, params string[] privateMarkers)
    {
        var exported = string.Join("\n", transport.Payloads);
        Assert.Contains($"allowed-event-{host}", exported, StringComparison.Ordinal);
        Assert.Contains($"allowed-breadcrumb-{host}", exported, StringComparison.Ordinal);
        Assert.Contains($"allowed-transaction-{host}", exported, StringComparison.Ordinal);
        Assert.Contains($"allowed-log-{host}", exported, StringComparison.Ordinal);
        Assert.Contains($"allowed_counter_{host}", exported, StringComparison.Ordinal);
        foreach (var marker in privateMarkers)
        {
            Assert.DoesNotContain(marker, exported, StringComparison.Ordinal);
        }
    }

    private sealed class BoundaryProbe : IStartupFilter
    {
        private int _writingCaptures;
        public TaskCompletionSource WritingRequestsCaptured { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource AllowedCaptured { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, invoke) =>
            {
                bool dashboard = context.Request.Path.Value?.TrimEnd('/') == "/api/dashboard/latest-writing";
                if (!dashboard && !context.Request.Path.StartsWithSegments("/api/writing"))
                {
                    await invoke(context);
                    if (context.Request.Path == "/api/system/time")
                    {
                        SentrySdk.CaptureMessage("allowed-after-writing-request");
                        AllowedCaptured.TrySetResult();
                    }
                    return;
                }

                var url = $"http://localhost{context.Request.Path}{context.Request.QueryString}";
                string marker = dashboard ? DashboardBoundary : Boundary;
                SentrySdk.AddBreadcrumb(marker, data: new Dictionary<string, string> { ["url"] = url });
                await invoke(context);
                // Simulate the outer ASP.NET integration capturing after the private scope unwinds.
                SentrySdk.CaptureEvent(PrivateEvent(marker, url));
                if (Interlocked.Increment(ref _writingCaptures) == 3)
                {
                    WritingRequestsCaptured.TrySetResult();
                }
            });
            next(app);
        };
    }

    private sealed class ApiProbe : IPipelineBehavior<ListWritingPromptsQuery, WritingPromptListDto>
    {
        public Task<Result<WritingPromptListDto>> HandleAsync(ListWritingPromptsQuery query, CancellationToken ct,
            RequestHandlerDelegate<WritingPromptListDto> next)
        {
            CapturePrivate(ApiPrivate);
            throw new InvalidOperationException(ApiPrivate);
        }
    }

    private sealed class AssistantBoundaryProbe : IStartupFilter
    {
        public const string Marker = "synthetic-private-assistant-boundary";
        private int requests;
        public TaskCompletionSource Captured { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, invoke) =>
            {
                if (!context.Request.Path.StartsWithSegments("/api/assistant"))
                {
                    await invoke(context);
                    return;
                }

                var url = $"http://localhost{context.Request.Path}";
                SentrySdk.AddBreadcrumb(Marker, data: new Dictionary<string, string> { ["url"] = url });
                await invoke(context);
                SentrySdk.CaptureEvent(PrivateEvent(Marker, url));
                if (Interlocked.Increment(ref requests) == 3)
                {
                    Captured.TrySetResult();
                }
            });
            next(app);
        };
    }

    private sealed class AssistantPrivateProbe(ILogger<AssistantPrivateProbe> logger)
        : IPipelineBehavior<AskAssistantQuery, AssistantAnswer>
    {
        public static string[] Markers { get; } = ["synthetic-private-evidence", "synthetic-private-answer",
            "synthetic-private-learner-metrics", "synthetic-private-provider-payload", "synthetic-assistant-config-key"];

        public Task<Result<AssistantAnswer>> HandleAsync(AskAssistantQuery query, CancellationToken ct,
            RequestHandlerDelegate<AssistantAnswer> next)
        {
            foreach (var marker in Markers.Append(query.Question))
            {
                SentrySdk.AddBreadcrumb(marker);
                SentrySdk.CaptureMessage(marker);
                SentrySdk.Logger.LogError(marker);
                SentrySdk.Metrics.EmitCounter(marker, 1);
                logger.LogError("{PrivateData}", marker);
            }
            throw new InvalidOperationException(query.Question);
        }
    }

    private sealed class DashboardProbe : IPipelineBehavior<GetDashboardLatestWritingQuery, DashboardLatestWritingResponse>
    {
        public Task<Result<DashboardLatestWritingResponse>> HandleAsync(GetDashboardLatestWritingQuery query,
            CancellationToken ct, RequestHandlerDelegate<DashboardLatestWritingResponse> next)
        {
            CapturePrivate(DashboardPrivate);
            throw new InvalidOperationException(DashboardPrivate);
        }
    }

    private sealed class WorkerProbes
    {
        public Guid Submission { get; set; }
        public Guid EvaluationSubmission { get; set; }
        public TaskCompletionSource PublicationSeen { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ExpirationSeen { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource EvaluationCompleted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class PrivateExecutionModel(ILogger<PrivateExecutionModel> logger) : ILanguageModelClient
    {
        public Task<LanguageModelResult> GenerateAsync(LanguageModelRequest request, TimeSpan budget, CancellationToken ct)
        {
            CapturePrivate(ExecutionFeedback);
            logger.LogError("{SyntheticPrivatePayload}", ExecutionFeedback);
            var criterion = new
            {
                score = 6, explanation = "Specific explanation", strengths = Array.Empty<string>(),
                areasForImprovement = Array.Empty<string>(), recommendations = new[] { "Add a concrete example." }
            };
            return Task.FromResult(LanguageModelResult.Success(JsonSerializer.Serialize(new
            {
                summary = ExecutionFeedback, criteria = new { tr = criterion, cc = criterion, lr = criterion, gra = criterion }
            })));
        }
    }

    private sealed class PrivateCompletionProbe(WorkerProbes probes, ILogger<PrivateCompletionProbe> logger)
        : IPipelineBehavior<CompleteWriting, bool>
    {
        public async Task<Result<bool>> HandleAsync(CompleteWriting command, CancellationToken ct, RequestHandlerDelegate<bool> next)
        {
            if (command.SubmissionId == probes.EvaluationSubmission)
            {
                CapturePrivate(command.Feedback.Summary);
                logger.LogError("{SyntheticPrivatePayload}", command.Feedback.Summary);
            }
            var result = await next();
            if (command.SubmissionId == probes.EvaluationSubmission && result.IsSuccess)
            {
                probes.EvaluationCompleted.TrySetResult();
            }
            return result;
        }
    }

    private sealed class PublicationProbe(WorkerProbes probes) : IPipelineBehavior<ReserveWritingPublication, WritingPublishReservation?>
    {
        public Task<Result<WritingPublishReservation?>> HandleAsync(ReserveWritingPublication command, CancellationToken ct,
            RequestHandlerDelegate<WritingPublishReservation?> next)
        {
            if (probes.PublicationSeen.Task.IsCompleted)
            {
                return Task.FromResult(Result<WritingPublishReservation?>.Success(null));
            }
            CapturePrivate(Publication);
            probes.PublicationSeen.TrySetResult();
            throw new IOException(Publication);
        }
    }

    private sealed class ExpirationProbe(WorkerProbes probes) : IPipelineBehavior<ExpireWriting, bool>
    {
        public Task<Result<bool>> HandleAsync(ExpireWriting command, CancellationToken ct, RequestHandlerDelegate<bool> next)
        {
            if (command.SubmissionId != probes.Submission || probes.ExpirationSeen.Task.IsCompleted)
            {
                return Task.FromResult(Result<bool>.Success(false));
            }
            CapturePrivate(Expiration);
            probes.ExpirationSeen.TrySetResult();
            throw new IOException(Expiration);
        }
    }

    private sealed class OfflineTransport : ITransport
    {
        public ConcurrentQueue<string> Payloads { get; } = new();

        public async Task SendEnvelopeAsync(Envelope envelope, CancellationToken cancellationToken = default)
        {
            using MemoryStream bytes = new();
            await envelope.SerializeAsync(bytes, null, cancellationToken);
            Payloads.Enqueue(Encoding.UTF8.GetString(bytes.ToArray()));
        }
    }

    private sealed class RejectNetwork : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Sentry tests only permit the in-memory transport.");
    }
}
