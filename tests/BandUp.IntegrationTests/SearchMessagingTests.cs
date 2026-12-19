using BandUp.Application;
using BandUp.Application.Abstractions;
using BandUp.Application.Features.Content.Admin.PublishPassage;
using BandUp.Application.Features.Learning.Admin.EditLesson;
using BandUp.Application.Features.Learning.Admin.PublishLesson;
using BandUp.Application.Features.Search;
using BandUp.Contracts.Messages;
using BandUp.Domain.Content;
using BandUp.Domain.Identity;
using BandUp.Domain.Learning;
using BandUp.Infrastructure;
using BandUp.Infrastructure.Messaging;
using BandUp.Infrastructure.Persistence;
using BandUp.Worker.Consumers;
using BandUp.Worker.Search;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using RabbitMQ.Client;
using Testcontainers.RabbitMq;

namespace BandUp.IntegrationTests;

public sealed class SearchMessagingTests(SearchPostgres postgres) : IClassFixture<SearchPostgres>
{
    [Fact]
    public async Task CommittedChangesSendIdentityOnlyAndRollbackSendsNothing()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct = limit.Token;
        await using var broker = NewBroker();
        await broker.StartAsync(ct);
        await using var provider = CreateProvider(broker, new ProbeEncoder());
        var connections = provider.GetRequiredService<RabbitMqConnectionProvider>();
        await using var channel = await (await connections.GetConnectionAsync(ct)).CreateChannelAsync(cancellationToken: ct);
        await using var db = postgres.CreateContext();
        var lesson = await AddLessonAsync(db, "Draft title", "Draft body", false, ct);

        await using (var scope = provider.CreateAsyncScope())
        {
            var dispatcher = scope.ServiceProvider.GetRequiredService<IDispatcher>();
            Assert.True((await dispatcher.SendAsync<PublishLessonCommand, bool>(new(lesson.Id), ct)).IsSuccess);
        }
        await AssertSignalAsync(channel, lesson.Id, ct);
        Assert.Equal(LessonStatus.Published, await db.Lessons.Where(item => item.Id == lesson.Id).Select(x => x.Status).SingleAsync(ct));

        await EditAsync("Edited", "Committed body");
        await AssertSignalAsync(channel, lesson.Id, ct);
        Assert.Equal("Committed body", await db.Lessons.Where(item => item.Id == lesson.Id).Select(x => x.Body).SingleAsync(ct));

        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE learning.lessons ADD CONSTRAINT search_test_reject_edit CHECK (title <> 'Blocked edit')", ct);
        try
        {
            await Assert.ThrowsAsync<DbUpdateException>(() => EditAsync("Blocked edit", "Rolled back"));
            Assert.Null(await channel.BasicGetAsync(MessageRoutes.SearchIndexingQueue, autoAck: true, cancellationToken: ct));
            Assert.Equal("Committed body", await db.Lessons.Where(item => item.Id == lesson.Id).Select(x => x.Body).SingleAsync(ct));
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE learning.lessons DROP CONSTRAINT search_test_reject_edit", ct);
        }

        var author = User.Create($"{Guid.NewGuid():N}@example.test", "Test author", "hash", DateTimeOffset.UtcNow);
        var passage = Passage.CreateDraft("First revision", "Public passage", "Source note", "Usage basis", author.Id);
        var question = passage.AddQuestion(QuestionType.TrueFalseNotGiven, "Excluded question", 1);
        question.SetAnswerKey("True");
        question.SetExplanation("Private explanation", evidenceSentence: "Public passage");
        question.VerifyAnswerKey(author.Id, DateTimeOffset.UtcNow);
        passage.Publish(DateTimeOffset.UtcNow);
        var revision = passage.CreateRevision(author.Id);
        foreach (var copied in revision.Questions)
        {
            copied.VerifyAnswerKey(author.Id, DateTimeOffset.UtcNow);
        }
        db.AddRange(author, passage, revision);
        await db.SaveChangesAsync(ct);
        await using (var scope = provider.CreateAsyncScope())
        {
            var dispatcher = scope.ServiceProvider.GetRequiredService<IDispatcher>();
            Assert.True((await dispatcher.SendAsync<PublishPassageCommand, bool>(new(revision.Id, true), ct)).IsSuccess);
        }
        await AssertSignalAsync(channel, passage.Id, ct, "ReadingPassage");
        await AssertSignalAsync(channel, revision.Id, ct, "ReadingPassage");
        Assert.Equal(PassageStatus.Archived, await db.Passages.Where(item => item.Id == passage.Id).Select(x => x.Status).SingleAsync(ct));

        async Task EditAsync(string title, string body)
        {
            await using var scope = provider.CreateAsyncScope();
            var dispatcher = scope.ServiceProvider.GetRequiredService<IDispatcher>();
            Assert.True((await dispatcher.SendAsync<EditLessonCommand, bool>(
                new(lesson.Id, new LessonEditInput(title, body, 1, null)), ct)).IsSuccess);
        }
    }

    [Fact]
    public async Task BrokerRetriesAndDeduplicatesByLiveStateWhileTheSweepBackfillsPastPermanentFailure()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(75));
        var ct = limit.Token;
        await using var broker = NewBroker();
        await broker.StartAsync(ct);
        var encoder = new ProbeEncoder();
        await using var provider = CreateProvider(broker, encoder);
        var store = postgres.CreateStore();
        await using var db = postgres.CreateContext();
        var poison = await AddLessonAsync(db, "Poison source", "poison", true, ct);
        var missed = await AddLessonAsync(db, "Missed source", "backfill", true, ct);
        var notified = await AddLessonAsync(db, "Late notification", "retry", true, ct);
        var exhausted = await AddLessonAsync(db, "Exhaustion signal", "exhaust", true, ct);
        _ = await AddLessonAsync(db, "Draft", "excluded draft", false, ct);
        var archived = await AddLessonAsync(db, "Archived", "excluded archive", true, ct);
        archived.Archive();
        await db.SaveChangesAsync(ct);

        var publisher = provider.GetRequiredService<IDirectMessagePublisher>();
        var oldSignal = new SearchSourceChangedV1("Lesson", notified.Id);
        await publisher.PublishAsync(new SearchSourceChangedV1("Lesson", exhausted.Id), ct);
        await publisher.PublishAsync(oldSignal, ct);
        await publisher.PublishAsync(oldSignal, ct);
        using var consumer = ActivatorUtilities.CreateInstance<SearchIndexingConsumer>(provider);
        using var sweep = ActivatorUtilities.CreateInstance<SearchReconciliationService>(provider);
        await consumer.StartAsync(ct);
        try
        {
            await WaitForStateAsync(notified.Id, SearchIndexState.Current, store, ct);
            Assert.Equal(2, encoder.RetryCalls);
            Assert.Equal(2, encoder.ExhaustCalls);
            notified.Edit(notified.Title, "Edited after the older signal was produced", notified.SortOrder);
            await db.SaveChangesAsync(ct);
            await publisher.PublishAsync(oldSignal, ct);
            await WaitForStateAsync(notified.Id, SearchIndexState.Current, store, ct);

            await sweep.StartAsync(ct);
            await WaitForStateAsync(missed.Id, SearchIndexState.Current, store, ct);
            Assert.True(encoder.PoisonCalls > 0);
            Assert.True(encoder.MaxActive <= 1);
            Assert.Equal(SearchIndexState.Missing, await store.GetStateAsync(new(SearchSourceKind.Lesson, poison.Id), ct));
            Assert.Equal(SearchIndexState.Ineligible, await store.GetStateAsync(new(SearchSourceKind.Lesson, archived.Id), ct));
        }
        finally
        {
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await sweep.StopAsync(stop.Token);
            await consumer.StopAsync(stop.Token);
        }
    }

    [Fact]
    public async Task HostedConsumerShutdownLeavesAnInterruptedDeliveryAvailableForRedelivery()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct = limit.Token;
        await using var broker = NewBroker();
        await broker.StartAsync(ct);
        var encoder = new ProbeEncoder();
        await using var provider = CreateProvider(broker, encoder);
        await using var db = postgres.CreateContext();
        var lesson = await AddLessonAsync(db, "Interrupted delivery", "hold", true, ct);
        var next = await AddLessonAsync(db, "Concurrent sweep source", "from sweep", true, ct);
        var store = postgres.CreateStore();
        await provider.GetRequiredService<IDirectMessagePublisher>()
            .PublishAsync(new SearchSourceChangedV1("Lesson", lesson.Id), ct);
        using (var first = ActivatorUtilities.CreateInstance<SearchIndexingConsumer>(provider))
        {
            await first.StartAsync(ct);
            await encoder.Entered.Task.WaitAsync(ct);
            var sweepAttempt = provider.GetRequiredService<SearchIndexJobRunner>()
                .RunAsync(new(SearchSourceKind.Lesson, next.Id), "sweep", 1, ct);
            Assert.False(sweepAttempt.IsCompleted);
            await first.StopAsync(ct);
            await encoder.Interrupted.Task.WaitAsync(ct);
            Assert.Equal(SearchJobResult.Completed, await sweepAttempt);
            Assert.Equal(1, encoder.MaxActive);
        }
        Assert.Equal(SearchIndexState.Missing, await store.GetStateAsync(new(SearchSourceKind.Lesson, lesson.Id), ct));
        using var restarted = ActivatorUtilities.CreateInstance<SearchIndexingConsumer>(provider);
        await restarted.StartAsync(ct);
        try
        {
            await WaitForStateAsync(lesson.Id, SearchIndexState.Current, store, ct);
        }
        finally
        {
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await restarted.StopAsync(stop.Token);
        }
    }

    private ServiceProvider CreateProvider(RabbitMqContainer broker, ProbeEncoder encoder)
    {
        var config = new ConfigurationManager();
        config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = postgres.ConnectionString,
            ["RabbitMq:Host"] = broker.Hostname,
            ["RabbitMq:Port"] = broker.GetMappedPublicPort(5672).ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["RabbitMq:User"] = "bandup",
            ["RabbitMq:Password"] = "bandup",
            ["Cache:Provider"] = "InMemory",
            ["Email:Provider"] = "InMemory",
            ["AI:Retrieval:Indexing:PublishNotifications"] = "true",
            ["AI:Retrieval:Indexing:Interval"] = "00:00:01",
            ["AI:Retrieval:Indexing:DeliveryAttempts"] = "2",
            ["AI:Retrieval:Indexing:PageSize"] = "1",
            ["AI:Retrieval:Indexing:SourcesPerCycle"] = "1"
        });
        var services = new ServiceCollection().AddLogging().AddApplication().AddInfrastructure(config, initializeBrokerOnStartup: false);
        services.AddSingleton<ISearchChunker>(SearchPersistenceTests.Chunker);
        services.AddSingleton<ISearchIndexEncoder>(encoder);
        services.AddSingleton<SearchIndexJobRunner>();
        return services.BuildServiceProvider();
    }

    private static RabbitMqContainer NewBroker() => new RabbitMqBuilder("rabbitmq:4-management-alpine")
        .WithUsername("bandup").WithPassword("bandup").Build();

    private static async Task AssertSignalAsync(IChannel channel, Guid id, CancellationToken ct, string kind = "Lesson")
    {
        var delivery = await channel.BasicGetAsync(MessageRoutes.SearchIndexingQueue, autoAck: true, cancellationToken: ct);
        Assert.NotNull(delivery);
        Assert.Equal(DeliveryModes.Persistent, delivery.BasicProperties.DeliveryMode);
        using var body = System.Text.Json.JsonDocument.Parse(delivery.Body);
        Assert.Equal(2, body.RootElement.EnumerateObject().Count());
        Assert.Equal(id, body.RootElement.GetProperty("sourceId").GetGuid());
        Assert.Equal(kind, body.RootElement.GetProperty("kind").GetString());
    }

    private static async Task<Lesson> AddLessonAsync(BandUpDbContext db, string title, string text, bool publish, CancellationToken ct)
    {
        var lesson = Lesson.CreateDraft(title, text, QuestionType.TrueFalseNotGiven, 0);
        lesson.AddExample("Public evidence", "Public paraphrase", 1);
        if (publish)
        {
            lesson.Publish();
        }
        db.Add(lesson);
        await db.SaveChangesAsync(ct);
        return lesson;
    }

    private static async Task WaitForStateAsync(Guid id, SearchIndexState expected, ISearchIndexStore store, CancellationToken ct)
    {
        while (await store.GetStateAsync(new(SearchSourceKind.Lesson, id), ct) != expected)
        {
            await Task.Delay(25, ct);
        }
    }

    private sealed class ProbeEncoder : ISearchIndexEncoder
    {
        private int retryCalls;
        private int poisonCalls;
        private int exhaustCalls;
        private int holdCalls;
        private int concurrent;
        private int maxActive;
        internal int RetryCalls => Volatile.Read(ref retryCalls);
        internal int PoisonCalls => Volatile.Read(ref poisonCalls);
        internal int ExhaustCalls => Volatile.Read(ref exhaustCalls);
        internal int MaxActive => Volatile.Read(ref maxActive);
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Interrupted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public SearchIndexVersion Version => SearchPersistenceTests.Chunker.Version;
        public int MaxBatchItems => 8;
        public int MaxTextCharacters => 4096;
        public int MaxBatchCharacters => 32768;
        public int MaxTokens => 256;
        public int Dimensions => 384;

        public async Task<float[][]> EmbedBatchAsync(IReadOnlyList<string> texts, CancellationToken ct)
        {
            int current = Interlocked.Increment(ref concurrent);
            try
            {
                if (current > maxActive)
                {
                    Volatile.Write(ref maxActive, current);
                }
                await Task.Yield();
                ct.ThrowIfCancellationRequested();
                if (texts.Contains("retry") && Interlocked.Increment(ref retryCalls) == 1)
                {
                    throw new InferenceCapacityExceededException();
                }
                if (texts.Contains("exhaust"))
                {
                    Interlocked.Increment(ref exhaustCalls);
                    throw new InferenceCapacityExceededException();
                }
                if (texts.Contains("hold") && Interlocked.Increment(ref holdCalls) == 1)
                {
                    Entered.SetResult();
                    try
                    {
                        await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        Interrupted.SetResult();
                        throw;
                    }
                }
                if (texts.Contains("poison"))
                {
                    Interlocked.Increment(ref poisonCalls);
                    throw new InvalidDataException("Test permanent failure.");
                }
                return texts.Select(_ =>
                {
                    var vector = new float[Dimensions];
                    vector[0] = 1;
                    return vector;
                }).ToArray();
            }
            finally
            {
                Interlocked.Decrement(ref concurrent);
            }
        }
    }
}
