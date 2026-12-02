using System.Text.Json;
using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Writing.Evaluation;
using BandUp.Application.Features.Writing.Finalization;
using BandUp.Contracts.Messages;
using BandUp.Domain.Billing;
using BandUp.Domain.Writing;
using BandUp.Infrastructure.Messaging;
using BandUp.Infrastructure.Persistence;
using BandUp.IntegrationTests.Infrastructure;
using BandUp.Worker;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using RabbitMQ.Client;
using Testcontainers.RabbitMq;

namespace BandUp.IntegrationTests;

[Collection(BandUpCollection.Name)]
public sealed class WritingEvaluationWorkerTests(BandUpTestEnvironment environment) : WritingAcceptanceFixture(environment)
{
    [Fact]
    public async Task BrokerRedeliveryAfterClaimFailureAndCompetingWorkersPersistOneFeedback()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var ct = limit.Token;
        var database = await TestEnvironment.CreateIsolatedMigratedDatabaseAsync(ct);
        var clock = NewClock();
        await using var api = Factory(clock, database);
        var (owner, id) = await AcceptAsync(api, ct);
        await using var broker = await StartBrokerAsync(ct);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var probe = new ClaimProbe(id);
        var model = new Model(async (request, budget, token) =>
        {
            using var input = JsonDocument.Parse(request.InputJson);
            Assert.Equal(Essay, input.RootElement.GetProperty("essay").GetString());
            Assert.Equal("Discuss growth.", input.RootElement.GetProperty("taskQuestion").GetString());
            Assert.Equal(TimeSpan.FromSeconds(45), budget);
            Assert.Null(System.Transactions.Transaction.Current);
            await using var db = BandUpTestEnvironment.CreateContext(database);
            // A second transaction can lock the already-committed claim during the model request.
            await using var tx = await db.Database.BeginTransactionAsync(token);
            var locked = await db.Database.SqlQuery<Guid>($"""
                SELECT id AS "Value" FROM writing.writing_submissions
                WHERE id = {id} AND status = 'Processing' FOR UPDATE NOWAIT
                """).ToListAsync(token);
            Assert.Equal(id, Assert.Single(locked));
            await tx.RollbackAsync(token);
            entered.TrySetResult();
            await release.Task.WaitAsync(token);
            return Feedback("Delivered");
        });
        using var first = Worker(database, clock, model, broker, probe: probe);
        using var second = Worker(database, clock, model, broker, probe: probe);
        await first.StartAsync(ct);
        try
        {
            // The lone accepted submission is published by the real background publisher.
            await entered.Task.WaitAsync(ct);
            Assert.Equal(2, probe.ClaimCalls);
            await second.StartAsync(ct);
            try
            {
                var connection = await second.Services.GetRequiredService<RabbitMqConnectionProvider>().GetConnectionAsync(ct);
                await using var channel = await connection.CreateChannelAsync(cancellationToken: ct);
                await EventuallyAsync(async () =>
                    (await channel.QueueDeclarePassiveAsync(MessageRoutes.WritingEvaluationQueue, ct)).ConsumerCount == 2, ct);
                await PublishMalformedAsync(channel, "{"u8.ToArray(), ct);
                await PublishMalformedAsync(channel, JsonSerializer.SerializeToUtf8Bytes(new WritingEvaluationRequestedV1(Guid.Empty)), ct);
                var publisher = second.Services.GetRequiredService<IDirectMessagePublisher>();
                await publisher.PublishAsync(new WritingEvaluationRequestedV1(id), ct);
                await probe.DuplicateWhileProcessing.Task.WaitAsync(ct);
                Assert.Equal(1, model.Calls);
                release.TrySetResult();
                await EventuallyAsync(async () => (await ReadAsync(database, id, ct)).Status == WritingEvaluationStatus.Succeeded, ct);
                await publisher.PublishAsync(new WritingEvaluationRequestedV1(id), ct);
                await probe.DuplicateAfterSettlement.Task.WaitAsync(ct);
                Assert.Equal(1, model.Calls);
                await AssertOutcomeAsync(database, owner, id, WritingEvaluationStatus.Succeeded, 1, ct);
            }
            finally
            {
                await second.StopAsync(Ct);
            }
        }
        finally
        {
            release.TrySetResult();
            await first.StopAsync(Ct);
        }
    }

    [Fact]
    public async Task BrokerAndRecoveryShareCapacityWhileTerminalRecoveryKeepsRunning()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var ct = limit.Token;
        var database = await TestEnvironment.CreateIsolatedMigratedDatabaseAsync(ct);
        var clock = NewClock();
        await using var api = Factory(clock, database);
        var (expiringOwner, expiring) = await AcceptAsync(api, ct);
        clock.Advance(TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(1));
        var (_, first) = await AcceptAsync(api, ct);
        var (retryOwner, retry) = await AcceptAsync(api, ct);
        var (legacyOwner, legacy) = await AcceptAsync(api, ct);
        var retryClaim = await CommandAsync<ClaimWriting, WritingProcessingClaim>(api, new(retry), ct);
        await CommandAsync<RetryWriting, bool>(api, new(retry, retryClaim.LeaseId), ct);
        await using var broker = await StartBrokerAsync(ct);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        var model = new Model(async (_, _, token) =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                entered.TrySetResult();
                await release.Task.WaitAsync(token);
            }
            return Feedback("Recovered");
        });
        // Simulate already published rows so both expiration paths can run independently of delivery.
        await using (var db = BandUpTestEnvironment.CreateContext(database))
        {
            var now = clock.GetUtcNow();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE writing.writing_submissions SET published_at = {now} WHERE id IN ({legacy}, {expiring})
                """, ct);
        }
        using var worker = Worker(database, clock, model, broker);
        await worker.StartAsync(ct);
        try
        {
            await entered.Task.WaitAsync(ct);
            Assert.Equal(WritingEvaluationStatus.Processing, (await ReadAsync(database, first, ct)).Status);
            clock.Advance(TimeSpan.FromSeconds(2));
            await using (var db = BandUpTestEnvironment.CreateContext(database))
            {
                var now = clock.GetUtcNow();
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE writing.writing_submissions SET status = 'Processing', started_at = {now} WHERE id = {legacy}
                    """, ct);
            }
            await EventuallyAsync(async () => (await ReadAsync(database, legacy, ct)).Status == WritingEvaluationStatus.Failed, ct);
            await AssertOutcomeAsync(database, legacyOwner, legacy, WritingEvaluationStatus.Failed, 0, ct);
            await EventuallyAsync(async () => (await ReadAsync(database, expiring, ct)).Status == WritingEvaluationStatus.Failed, ct);
            await AssertOutcomeAsync(database, expiringOwner, expiring, WritingEvaluationStatus.Failed, 0, ct);
            Assert.Equal(1, model.Calls);
            Assert.Equal(1, (await ReadAsync(database, retry, ct)).ProcessingAttempts);

            release.TrySetResult();
            await EventuallyAsync(async () => (await ReadAsync(database, retry, ct)).Status == WritingEvaluationStatus.Succeeded, ct);
            await AssertOutcomeAsync(database, retryOwner, retry, WritingEvaluationStatus.Succeeded, 2, ct);
            Assert.Equal(2, model.Calls);
        }
        finally
        {
            release.TrySetResult();
            await worker.StopAsync(Ct);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecoveryWithoutBrokerOrRedisReclaimsCancelledOrStaleAttempt(bool cancel)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var ct = limit.Token;
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var database = await TestEnvironment.CreateIsolatedMigratedDatabaseAsync(ct);
        var clock = NewClock();
        await using var api = Factory(clock, database);
        var (owner, id) = await AcceptAsync(api, ct);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reclaimed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseReplacement = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var original = new Model(async (_, _, token) =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(token);
            return Feedback("Stale response");
        });
        var replacement = new Model(async (_, _, token) =>
        {
            reclaimed.TrySetResult();
            await releaseReplacement.Task.WaitAsync(token);
            return Feedback("Replacement response");
        });
        using var first = Worker(database, clock, original);
        using var recovery = Worker(database, clock, replacement, redisOffline: true);
        var attempt = first.Services.GetRequiredService<IWritingEvaluation>().EvaluateAsync(id, caller.Token);
        try
        {
            await entered.Task.WaitAsync(ct);
            if (cancel)
            {
                await caller.CancelAsync();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => attempt);
            }
            Assert.Equal(WritingEvaluationStatus.Processing, (await ReadAsync(database, id, ct)).Status);
            clock.Advance(TimeSpan.FromSeconds(60));
            await recovery.StartAsync(ct);
            try
            {
                await reclaimed.Task.WaitAsync(ct);
                if (!cancel)
                {
                    release.TrySetResult();
                    await attempt.WaitAsync(ct);
                    var pending = await ReadAsync(database, id, ct);
                    Assert.Equal(WritingEvaluationStatus.Processing, pending.Status);
                    Assert.Equal(2, pending.ProcessingAttempts);
                    await using var check = BandUpTestEnvironment.CreateContext(database);
                    Assert.False(await check.WritingFeedbacks.AnyAsync(f => f.Id == id, ct));
                }
                releaseReplacement.TrySetResult();
                await EventuallyAsync(async () => (await ReadAsync(database, id, ct)).Status == WritingEvaluationStatus.Succeeded, ct);
                await using var db = BandUpTestEnvironment.CreateContext(database);
                Assert.Equal("Replacement response", (await db.WritingFeedbacks.SingleAsync(f => f.Id == id, ct)).Summary);
                await AssertOutcomeAsync(database, owner, id, WritingEvaluationStatus.Succeeded, 2, ct);
                Assert.Equal(1, original.Calls);
                Assert.Equal(1, replacement.Calls);
            }
            finally
            {
                releaseReplacement.TrySetResult();
                await recovery.StopAsync(Ct);
            }
        }
        finally
        {
            release.TrySetResult();
            if (!caller.IsCancellationRequested)
            {
                await attempt;
            }
        }
    }

    [Theory]
    [InlineData(LanguageModelFailure.Retryable, 0, 2, true)]
    [InlineData(LanguageModelFailure.Retryable, 8, 8, true)]
    [InlineData(LanguageModelFailure.Retryable, 71, 0, false)]
    [InlineData(LanguageModelFailure.InvalidFeedback, 0, 2, true)]
    [InlineData(LanguageModelFailure.RateLimited, 1, 2, true)]
    [InlineData(LanguageModelFailure.RateLimited, 8, 8, true)]
    [InlineData(LanguageModelFailure.RateLimited, int.MaxValue, 0, false)]
    [InlineData(LanguageModelFailure.Terminal, 0, 0, false)]
    [InlineData(LanguageModelFailure.Timeout, 0, 2, false)]
    public async Task DurableRetryAndTerminalOutcomesUseFencedSettlement(LanguageModelFailure failure,
        int providerDelay, int scheduledDelay, bool succeedsAfterRetry)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var ct = limit.Token;
        var database = await TestEnvironment.CreateIsolatedMigratedDatabaseAsync(ct);
        var clock = NewClock();
        await using var api = Factory(clock, database);
        var (owner, id) = await AcceptAsync(api, ct);
        int attempt = 0;
        var delay = providerDelay == int.MaxValue ? TimeSpan.MaxValue : TimeSpan.FromSeconds(providerDelay);
        var firstResponse = failure == LanguageModelFailure.InvalidFeedback
            ? LanguageModelResult.Success("""{"summary":"Missing criteria"}""")
            : LanguageModelResult.Failed(failure, delay);
        var model = new Model((_, _, _) => Task.FromResult(Interlocked.Increment(ref attempt) > 1 && succeedsAfterRetry
            ? Feedback("Retried") : firstResponse));
        using var worker = Worker(database, clock, model);
        var evaluation = worker.Services.GetRequiredService<IWritingEvaluation>();

        Assert.Equal(WritingDeliveryOutcome.Durable, await evaluation.EvaluateAsync(id, ct));
        if (scheduledDelay > 0)
        {
            Assert.Equal(clock.GetUtcNow().AddSeconds(scheduledDelay), (await ReadAsync(database, id, ct)).NextProcessingAttemptAt);
            Assert.Equal(WritingDeliveryOutcome.Durable, await evaluation.EvaluateAsync(id, ct));
            Assert.Equal(1, model.Calls);
            clock.Advance(TimeSpan.FromSeconds(scheduledDelay) - TimeSpan.FromMicroseconds(1));
            Assert.False(await evaluation.RecoverOrCheckAttemptAsync(id, ct));
            Assert.Equal(WritingDeliveryOutcome.Durable, await evaluation.EvaluateAsync(id, ct));
            Assert.Equal(1, model.Calls);
            clock.Advance(TimeSpan.FromMicroseconds(1));
            Assert.True(await evaluation.RecoverOrCheckAttemptAsync(id, ct));
            Assert.Equal(WritingDeliveryOutcome.Durable, await evaluation.EvaluateAsync(id, ct));
        }
        Assert.Equal(WritingDeliveryOutcome.Durable, await evaluation.EvaluateAsync(id, ct));
        Assert.Equal(scheduledDelay > 0 ? 2 : 1, model.Calls);
        await AssertOutcomeAsync(database, owner, id, succeedsAfterRetry ? WritingEvaluationStatus.Succeeded : WritingEvaluationStatus.Failed,
            scheduledDelay > 0 ? 2 : 1, ct);
    }

    private IHost Worker(string database, TimeProvider clock, Model model, RabbitMqContainer? broker = null,
        bool redisOffline = false, ClaimProbe? probe = null)
    {
        var settings = TestEnvironment.SettingsFor(database);
        settings["RabbitMq:Port"] = (broker?.GetMappedPublicPort(5672) ?? BandUpTestEnvironment.UnreachablePort)
            .ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (broker is not null)
        {
            settings["RabbitMq:Host"] = broker.Hostname;
        }
        if (redisOffline)
        {
            settings["Redis:ConnectionString"] = $"127.0.0.1:{BandUpTestEnvironment.UnreachablePort},connectTimeout=250,connectRetry=0";
        }
        settings["Features:WritingSubmissionEnabled"] = "false";
        settings["Writing:Processing:RecoveryPollInterval"] = "00:00:00.050";
        return WorkerHost.Build([], configure: builder =>
        {
            builder.Configuration.AddInMemoryCollection(settings);
            builder.Services.AddSingleton(clock);
            builder.Services.AddSingleton<ILanguageModelClient>(model);
            if (probe is not null)
            {
                builder.Services.AddSingleton(probe);
                builder.Services.AddScoped<IPipelineBehavior<ClaimWriting, WritingProcessingClaim>, ClaimFault>();
            }
        });
    }

    private static async Task<RabbitMqContainer> StartBrokerAsync(CancellationToken ct)
    {
        var broker = new RabbitMqBuilder("rabbitmq:4-management-alpine")
            .WithUsername(BandUpTestEnvironment.UserName).WithPassword(BandUpTestEnvironment.Password).Build();
        try
        {
            await broker.StartAsync(ct);
            return broker;
        }
        catch
        {
            await broker.DisposeAsync();
            throw;
        }
    }

    private static Task PublishMalformedAsync(IChannel channel, byte[] payload, CancellationToken ct) =>
        channel.BasicPublishAsync(RabbitMqTopology.ExchangeName, MessageRoutes.WritingEvaluationRoutingKey,
            mandatory: true, basicProperties: new BasicProperties { MessageId = Guid.NewGuid().ToString() },
            body: payload, cancellationToken: ct).AsTask();

    private static TestClock NewClock()
    {
        var clock = new TestClock();
        clock.Advance(TimeSpan.FromTicks(-(clock.GetUtcNow().Ticks % TimeSpan.TicksPerMicrosecond)));
        return clock;
    }

    private static async Task<(Guid Owner, Guid Id)> AcceptAsync(BandUpApiFactory api, CancellationToken ct)
    {
        var (owner, command) = await Seed(api);
        using var scope = Scope(api, owner);
        return (owner, (await Send(scope, command, ct)).Value.SubmissionId);
    }

    private static async Task<TResult> CommandAsync<TCommand, TResult>(BandUpApiFactory api, TCommand command, CancellationToken ct)
        where TCommand : ICommand<TResult>
    {
        await using var scope = api.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<IDispatcher>().SendAsync<TCommand, TResult>(command, ct)).Value;
    }

    private static async Task<WritingSubmission> ReadAsync(string database, Guid id, CancellationToken ct)
    {
        await using var db = BandUpTestEnvironment.CreateContext(database);
        return await db.WritingSubmissions.AsNoTracking().SingleAsync(s => s.Id == id, ct);
    }

    private static async Task AssertOutcomeAsync(string database, Guid owner, Guid id, WritingEvaluationStatus status,
        int attempts, CancellationToken ct)
    {
        await using var db = BandUpTestEnvironment.CreateContext(database);
        var row = await db.WritingSubmissions.SingleAsync(s => s.Id == id, ct);
        Assert.Equal(status, row.Status);
        Assert.Equal(attempts, row.ProcessingAttempts);
        Assert.Null(row.ProcessingLeaseId);
        var account = await db.CreditAccounts.SingleAsync(a => a.UserId == owner, ct);
        var succeeded = status == WritingEvaluationStatus.Succeeded;
        Assert.Equal(succeeded ? 0 : 1, account.Balance);
        Assert.Equal(0, account.ReservedRefundCapacity);
        Assert.Equal(succeeded ? 0 : 1, await db.CreditLedger.CountAsync(e =>
            e.ReferenceId == id && e.Reason == CreditLedgerEntry.WritingRefundReason, ct));
        Assert.Equal(succeeded, await db.WritingFeedbacks.AnyAsync(f => f.Id == id, ct));
    }

    private static async Task EventuallyAsync(Func<Task<bool>> condition, CancellationToken ct)
    {
        while (!await condition())
        {
            await Task.Delay(TimeSpan.FromMilliseconds(50), ct);
        }
    }

    private static LanguageModelResult Feedback(string summary)
    {
        var criterion = new
        {
            score = 6.5m,
            explanation = "Specific explanation",
            strengths = Array.Empty<string>(),
            areasForImprovement = Array.Empty<string>(),
            recommendations = new[] { "Add a concrete example." }
        };
        return LanguageModelResult.Success(JsonSerializer.Serialize(new
        {
            summary, criteria = new { tr = criterion, cc = criterion, lr = criterion, gra = criterion }
        }));
    }

    private sealed class Model(Func<LanguageModelRequest, TimeSpan, CancellationToken, Task<LanguageModelResult>> generate)
        : ILanguageModelClient
    {
        private int _calls;
        public int Calls => Volatile.Read(ref _calls);

        public Task<LanguageModelResult> GenerateAsync(LanguageModelRequest request, TimeSpan budget, CancellationToken ct)
        {
            Interlocked.Increment(ref _calls);
            return generate(request, budget, ct);
        }
    }

    private sealed class ClaimProbe(Guid id)
    {
        public Guid Id { get; } = id;
        public int ClaimCalls;
        public TaskCompletionSource DuplicateWhileProcessing { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource DuplicateAfterSettlement { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class ClaimFault(ClaimProbe probe) : IPipelineBehavior<ClaimWriting, WritingProcessingClaim>
    {
        public async Task<Result<WritingProcessingClaim>> HandleAsync(ClaimWriting request, CancellationToken ct,
            RequestHandlerDelegate<WritingProcessingClaim> next)
        {
            if (request.SubmissionId == probe.Id && Interlocked.Increment(ref probe.ClaimCalls) == 1)
            {
                throw new NpgsqlException("Synthetic database connection failure before claim");
            }
            var result = await next();
            if (request.SubmissionId == probe.Id && result.Error?.Code == WritingExecutionErrors.AlreadyDurable)
            {
                if (!probe.DuplicateWhileProcessing.TrySetResult())
                {
                    probe.DuplicateAfterSettlement.TrySetResult();
                }
            }
            return result;
        }
    }
}
