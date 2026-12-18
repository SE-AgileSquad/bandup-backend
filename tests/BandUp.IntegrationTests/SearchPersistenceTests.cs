using BandUp.Application.Features.Search;
using BandUp.Domain.Content;
using BandUp.Domain.Identity;
using BandUp.Domain.Learning;
using BandUp.Infrastructure.AI.Retrieval;
using BandUp.Infrastructure.Persistence;
using BandUp.Infrastructure.Persistence.Search;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Pgvector;
using Pgvector.EntityFrameworkCore;
using Testcontainers.PostgreSql;

namespace BandUp.IntegrationTests;

public sealed class SearchPersistenceTests(SearchPostgres postgres) : IClassFixture<SearchPostgres>
{
    internal static readonly SearchChunker Chunker = new(4096, Count);

    [Fact]
    public async Task BudgetGuardsDeferOversizedPublicationsAndRejectTheirOldIndexRows()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = postgres.CreateContext();
        var caller = User.Create($"{Guid.CreateVersion7():N}@example.test", "Budget learner", "hash", DateTimeOffset.UtcNow);
        db.Add(caller);
        await db.SaveChangesAsync(ct);
        var lesson = await AddLessonAsync(db, "Index budget test", "Original penguin evidence");
        var key = Key(lesson);
        var reader = new EfSearchSourceReader(db);
        var index = postgres.CreateStore();
        var active = await postgres.ActiveAsync();
        var original = await ReadAsync(db, key);
        Assert.Equal(SearchReplacementResult.Replaced, await index.ReplaceAsync(original, active, Embed(original), ct));

        for (int i = 2; i <= SearchIndexBudget.Examples + 1; i++)
        {
            lesson.AddExample("Public evidence", "Public paraphrase", i);
        }
        await db.SaveChangesAsync(ct);
        var examples = await Assert.ThrowsAsync<SearchIndexBudgetExceededException>(() => reader.ReadAsync(key, ct));
        Assert.Equal(nameof(SearchIndexBudget.Examples), examples.Limit);
        var store = new EfSearchCandidateStore(db, new EfSearchProcessingAuthority(db, Chunker), reader);
        var hits = await store.FindAsync(caller.Id, active, "penguin", Unit(1), new(), ct);
        Assert.Equal(SearchRetrievalStatus.Completed, hits.Status);
        Assert.DoesNotContain(hits.Semantic.Concat(hits.Lexical), hit => hit.Candidate.Chunk.Source == key);
        Assert.Equal(original.ContentFingerprint, await db.Set<IndexedSourceRow>().Where(row => row.SourceId == key.Id)
            .Select(row => row.ContentFingerprint).SingleAsync(ct));

        var passage = Passage.CreateDraft("Large text", "Public text", "Source note", "Usage basis", caller.Id);
        var question = passage.AddQuestion(QuestionType.TrueFalseNotGiven, "A reading question", 1);
        question.SetAnswerKey("True");
        question.SetExplanation("Explanation", evidenceSentence: "Public text");
        question.VerifyAnswerKey(caller.Id, DateTimeOffset.UtcNow);
        passage.Publish(DateTimeOffset.UtcNow);
        db.Add(passage);
        await db.SaveChangesAsync(ct);
        var passageKey = new SearchSourceKey(SearchSourceKind.ReadingPassage, passage.Id);

        // Test the database byte bound and the exact UTF-16 bound independently.
        foreach (var oversizedBody in new[] { new string('a', SearchIndexBudget.SourceBytes + 1),
                     string.Concat(Enumerable.Repeat("\U0001F600", SearchIndexBudget.SourceCharacters / 2 + 1)) })
        {
            await db.Database.ExecuteSqlAsync($"UPDATE content.passages SET body = {oversizedBody} WHERE id = {passage.Id}", ct);
            var size = await Assert.ThrowsAsync<SearchIndexBudgetExceededException>(() => reader.ReadAsync(passageKey, ct));
            Assert.Equal(nameof(SearchIndexBudget.SourceCharacters), size.Limit);
        }
    }

    [Fact]
    public async Task IsolatedMigrationSupportsExactCosineEnglishSearchAndConstraints()
    {
        await using var db = postgres.CreateContext();
        Assert.False(db.Database.HasPendingModelChanges());
        Assert.Contains(await db.Database.GetAppliedMigrationsAsync(), name => name.EndsWith("_AddSearchPersistence", StringComparison.Ordinal));
        var lesson = await AddLessonAsync(db, "Forest ecology", "Foxes are running in the woods.");
        var key = Key(lesson);
        var source = await ReadAsync(db, key);
        var index = postgres.CreateStore();
        Assert.Equal(SearchIndexState.Missing, await index.GetStateAsync(key));
        var chunks = Embed(source);
        var active = await postgres.ActiveAsync();
        Assert.Equal(SearchReplacementResult.Replaced, await index.ReplaceAsync(source, active, chunks));
        Assert.Equal(SearchIndexState.Current, await index.GetStateAsync(key));
        var wrongVersion = new SearchChunker(2048, Count);
        Assert.Equal(SearchIndexState.Incompatible, await postgres.CreateStore(wrongVersion).GetStateAsync(key));

        var query = new Vector(Unit(1));
        var candidates = db.Set<SearchChunkRow>().Where(row =>
            db.Set<IndexedSourceRow>().Any(owner => owner.Id == row.IndexedSourceId && owner.SourceId == key.Id));
        var distances = await candidates.OrderBy(row => row.Embedding.CosineDistance(query))
            .ThenBy(row => row.Ordinal).Select(row => row.Embedding.CosineDistance(query)).ToListAsync();
        Assert.Equal(0d, distances[0], 6);
        Assert.Equal(1d, distances[1], 6);
        var lexical = await candidates.Where(row => row.SearchText.Matches(EF.Functions.PlainToTsQuery("english", "run fox")))
            .SingleAsync();
        Assert.Equal(SearchCitationField.Body, lexical.CitationField);
        Assert.Equal("Foxes are running in the woods.", lexical.Text);
        Assert.Equal(source.Sections[1].Text.Length, lexical.CitationLength);

        var gin = await db.Database.SqlQuery<string>($"""
            SELECT indexdef AS "Value" FROM pg_indexes
            WHERE schemaname = 'search' AND tablename = 'search_chunks' AND indexdef LIKE '%USING gin%'
            """).SingleAsync();
        Assert.Contains("(search_text)", gin);
        await Assert.ThrowsAsync<ArgumentException>(() => index.ReplaceAsync(source, active,
            [chunks[0] with { Vector = new float[383] }, .. chunks.Skip(1)]));
        float[] invalid = Unit(1);
        invalid[0] = float.NaN;
        await Assert.ThrowsAsync<ArgumentException>(() => index.ReplaceAsync(source, active,
            [chunks[0] with { Vector = invalid }, .. chunks.Skip(1)]));
        var wrongOwner = chunks[0].Chunk with { Source = new(SearchSourceKind.Lesson, Guid.CreateVersion7()) };
        await Assert.ThrowsAsync<ArgumentException>(() => index.ReplaceAsync(source, active,
            [chunks[0] with { Chunk = wrongOwner }, .. chunks.Skip(1)]));
    }

    [Fact]
    public async Task OnlyPublishedPassageAndLessonFieldsEnterTheProjection()
    {
        await using var db = postgres.CreateContext();
        var author = User.Create($"{Guid.CreateVersion7():N}@example.test", "Private Author", "hash", DateTimeOffset.UtcNow);
        var passage = Passage.CreateDraft("Public passage", "Public passage body", "Restricted source note",
            "Restricted usage basis", author.Id);
        var question = passage.AddQuestion(QuestionType.TrueFalseNotGiven, "Excluded question", 1);
        question.SetAnswerKey("True");
        question.SetExplanation("Private grading explanation", evidenceSentence: "Public passage body");
        question.VerifyAnswerKey(author.Id, DateTimeOffset.UtcNow);
        var passageKey = new SearchSourceKey(SearchSourceKind.ReadingPassage, passage.Id);
        var reader = new EfSearchSourceReader(db);
        var active = await postgres.ActiveAsync();
        var draftLesson = Lesson.CreateDraft("Draft lesson", "Draft material", QuestionType.TrueFalseNotGiven, 0);
        db.AddRange(author, passage, draftLesson);
        await db.SaveChangesAsync();
        Assert.Null(await reader.ReadAsync(passageKey));
        Assert.Null(await reader.ReadAsync(Key(draftLesson)));

        passage.Publish(DateTimeOffset.UtcNow);
        await db.SaveChangesAsync();
        var published = await ReadAsync(db, passageKey);
        Assert.Equal(1, published.Revision);
        Assert.Equal(new[] { "Public passage", "Public passage body" }, published.Sections.Select(section => section.Text));
        Assert.Equal(published.ContentFingerprint, (await ReadAsync(db, passageKey)).ContentFingerprint);
        var index = postgres.CreateStore();
        Assert.Equal(SearchReplacementResult.Replaced, await index.ReplaceAsync(published, active, Embed(published)));
        // A cleanup request based on the earlier draft observation arrives after publication and indexing.
        Assert.Equal(SearchRemovalResult.SourceEligible, await index.RemoveIfIneligibleAsync(passageKey, active));
        Assert.Equal(SearchIndexState.Current, await index.GetStateAsync(passageKey));

        var revision = passage.CreateRevision(author.Id);
        var revisionKey = new SearchSourceKey(SearchSourceKind.ReadingPassage, revision.Id);
        db.Add(revision);
        await db.SaveChangesAsync();
        Assert.Null(await reader.ReadAsync(revisionKey));
        foreach (var copied in revision.Questions)
        {
            copied.VerifyAnswerKey(author.Id, DateTimeOffset.UtcNow);
        }
        revision.Publish(DateTimeOffset.UtcNow);
        passage.Archive();
        await db.SaveChangesAsync();
        Assert.Null(await reader.ReadAsync(passageKey));
        Assert.Equal(SearchIndexState.Ineligible, await index.GetStateAsync(passageKey));
        Assert.Equal(SearchReplacementResult.SourceChanged, await index.ReplaceAsync(published, active, Embed(published)));
        Assert.Equal(2, (await ReadAsync(db, revisionKey)).Revision);

        var lesson = await AddLessonAsync(db, "Public lesson", "Public technique");
        var lessonKey = Key(lesson);
        var before = await ReadAsync(db, lessonKey);
        Assert.Null(before.Revision);
        Assert.Equal(new[] { "Public lesson", "Public technique", "Public worked evidence\nPublic worked paraphrase" },
            before.Sections.Select(section => section.Text));
        Assert.Equal(lesson.Examples[0].Id, before.Sections[2].ExampleId);
        lesson.Examples[0].Edit("Edited evidence", "Edited paraphrase", 2);
        await db.SaveChangesAsync();
        Assert.NotEqual(before.ContentFingerprint, (await ReadAsync(db, lessonKey)).ContentFingerprint);
        lesson.Archive();
        await db.SaveChangesAsync();
        Assert.Null(await reader.ReadAsync(lessonKey));
        db.Remove(lesson);
        await db.SaveChangesAsync();
        Assert.Null(await reader.ReadAsync(lessonKey));
    }

    [Fact]
    public async Task ReplacementRollsBackOnInsertFailureAndDeletionIsIdempotent()
    {
        await using var db = postgres.CreateContext();
        var lesson = await AddLessonAsync(db, "Current title", "Original body.");
        var key = Key(lesson);
        var original = await ReadAsync(db, key);
        var store = postgres.CreateStore();
        var active = await postgres.ActiveAsync();
        var firstWrite = store.ReplaceAsync(original, active, Embed(original));
        var secondWrite = store.ReplaceAsync(original, active, Embed(original));
        Assert.Equal(
            new[] { SearchReplacementResult.Replaced, SearchReplacementResult.AlreadyCurrent }.Order(),
            (await Task.WhenAll(firstWrite, secondWrite)).Order());
        Assert.Equal(1, await db.Set<IndexedSourceRow>().CountAsync(row => row.SourceId == key.Id));

        lesson.Edit(lesson.Title, "Rollback probe.", lesson.SortOrder);
        await db.SaveChangesAsync();
        var edited = await ReadAsync(db, key);
        Assert.Equal(SearchIndexState.Stale, await store.GetStateAsync(key));
        await db.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION search.reject_test_chunk() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF NEW.text = 'Rollback probe.' THEN RAISE EXCEPTION 'test insert failure'; END IF;
                RETURN NEW;
            END $$;
            CREATE TRIGGER reject_test_chunk BEFORE INSERT ON search.search_chunks
            FOR EACH ROW EXECUTE FUNCTION search.reject_test_chunk();
            """);
        try
        {
            await Assert.ThrowsAsync<DbUpdateException>(() => store.ReplaceAsync(edited, active, Embed(edited)));
            var oldRow = await db.Set<IndexedSourceRow>().AsNoTracking().SingleAsync(row => row.SourceId == key.Id);
            Assert.Equal(original.ContentFingerprint, oldRow.ContentFingerprint);
            Assert.Contains("Original body.", await db.Set<SearchChunkRow>()
                .Where(row => row.IndexedSourceId == oldRow.Id).Select(row => row.Text).ToListAsync());
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("""
                DROP TRIGGER reject_test_chunk ON search.search_chunks;
                DROP FUNCTION search.reject_test_chunk();
                """);
        }

        Assert.Equal(SearchReplacementResult.Replaced, await store.ReplaceAsync(edited, active, Embed(edited)));
        Assert.Equal(SearchReplacementResult.SourceChanged, await store.ReplaceAsync(original, active, Embed(original)));
        var newId = await db.Set<IndexedSourceRow>().Where(row => row.SourceId == key.Id).Select(row => row.Id).SingleAsync();
        Assert.Equal(SearchRemovalResult.SourceEligible, await store.RemoveIfIneligibleAsync(key, active));
        Assert.Equal(SearchIndexState.Current, await store.GetStateAsync(key));
        lesson.Archive();
        await db.SaveChangesAsync();
        Assert.Equal(SearchRemovalResult.RemovedOrAbsent, await store.RemoveIfIneligibleAsync(key, active));
        Assert.Equal(SearchRemovalResult.RemovedOrAbsent, await store.RemoveIfIneligibleAsync(key, active));
        Assert.Equal(SearchIndexState.Ineligible, await store.GetStateAsync(key));
        Assert.False(await db.Set<SearchChunkRow>().AnyAsync(row => row.IndexedSourceId == newId));
    }

    [Theory]
    [InlineData(false, "learning.lesson_examples")]
    [InlineData(true, "learning.lessons")]
    public async Task ConcurrentExampleEditOrInsertionInvalidatesInFlightWork(bool insert, string lockedTable)
    {
        await using var db = postgres.CreateContext();
        var lesson = await AddLessonAsync(db, "Current title", "Article body.");
        var key = Key(lesson);
        var original = await ReadAsync(db, key);
        await using var transaction = await db.Database.BeginTransactionAsync();
        if (insert)
        {
            lesson.AddExample("New evidence", "New paraphrase", 2);
        }
        else
        {
            lesson.Examples[0].Edit("Edited evidence", "Edited paraphrase", 1);
        }
        db.ChangeTracker.DetectChanges();
        Assert.Equal(EntityState.Unchanged, db.Entry(lesson).State);
        await db.SaveChangesAsync();

        var store = postgres.CreateStore();
        var active = await postgres.ActiveAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        Task<SearchReplacementResult> replace = store.ReplaceAsync(original, active, Embed(original), timeout.Token);
        await using var observer = new NpgsqlConnection(postgres.ConnectionString);
        await observer.OpenAsync(timeout.Token);
        await using var waiting = new NpgsqlCommand("""
            SELECT EXISTS (SELECT 1 FROM pg_stat_activity WHERE datname = current_database()
                AND wait_event_type = 'Lock' AND query LIKE $1 AND query LIKE '%FOR UPDATE%')
            """, observer);
        waiting.Parameters.Add(new NpgsqlParameter { Value = $"%FROM {lockedTable} %" });
        while (!(bool)(await waiting.ExecuteScalarAsync(timeout.Token))!)
        {
            Assert.False(replace.IsCompleted);
            await Task.Delay(20, timeout.Token);
        }
        await transaction.CommitAsync(timeout.Token);
        Assert.Equal(SearchReplacementResult.SourceChanged, await replace);
        Assert.Equal(SearchIndexState.Missing, await store.GetStateAsync(key));
    }

    [Fact]
    public async Task ActivationWaitsForReplacementAndAnOldWorkerCannotOverwriteTheNewIndex()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var ct = limit.Token;
        await using var db = postgres.CreateContext();
        await using var control = postgres.CreateContext();
        var old = await postgres.ActiveAsync();
        var newer = new SearchChunker(2048, Count);
        var authority = new EfSearchProcessingAuthority(control, newer);
        var lesson = await AddLessonAsync(db, "Processing version test", "Current content");
        var key = Key(lesson);
        var source = await ReadAsync(db, key);
        var oldStore = postgres.CreateStore();
        await using var held = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT id FROM learning.lessons WHERE id = {lesson.Id} FOR UPDATE", ct);
        var replacement = oldStore.ReplaceAsync(source, old, Embed(source), ct);
        await WaitForLockAsync("%FROM learning.lessons%FOR UPDATE%", ct);
        var activation = authority.TryActivateAsync(old.Generation, ct);
        await WaitForLockAsync("%UPDATE search.processing_authority%", ct);
        await held.CommitAsync(ct);
        Assert.Equal(SearchReplacementResult.Replaced, await replacement);
        var active = Assert.IsType<ActiveSearchVersion>(await activation);
        try
        {
            var newChunks = newer.Chunk(source).Select(chunk => new EmbeddedSearchChunk(chunk, Unit(chunk.Ordinal))).ToArray();
            Assert.Equal(SearchReplacementResult.Replaced, await postgres.CreateStore(newer).ReplaceAsync(source, active, newChunks, ct));
            Assert.Equal(SearchReplacementResult.Obsolete, await oldStore.ReplaceAsync(source, old, Embed(source), ct));
            Assert.Equal(SearchRemovalResult.Obsolete, await oldStore.RemoveIfIneligibleAsync(key, old, ct));
            Assert.Equal(SearchIndexState.Current, await postgres.CreateStore(newer).GetStateAsync(key, ct));
            Assert.Null(await authority.TryActivateAsync(old.Generation, ct));
        }
        finally
        {
            var restored = await new EfSearchProcessingAuthority(control, Chunker).TryActivateAsync(active.Generation, default);
            Assert.NotNull(restored);
            Assert.Equal(SearchReplacementResult.Obsolete, await oldStore.ReplaceAsync(source, old, Embed(source)));
        }
    }

    [Fact]
    public async Task UpgradeKeepsPublishedContentAndExistingIndexWithoutActivatingAWorkerVersion()
    {
        string database = $"search_upgrade_{Guid.NewGuid():N}";
        await using var admin = new NpgsqlConnection(postgres.ConnectionString);
        await admin.OpenAsync();
        await using var create = new NpgsqlCommand($"""CREATE DATABASE "{database}" """, admin);
        await create.ExecuteNonQueryAsync();
        try
        {
            var settings = new NpgsqlConnectionStringBuilder(postgres.ConnectionString) { Database = database, Pooling = false };
            await using var db = new BandUpDbContext(new DbContextOptionsBuilder<BandUpDbContext>()
                .UseNpgsql(settings.ConnectionString).Options);
            await db.GetService<IMigrator>().MigrateAsync("20261214134504_AddSearchPersistence");
            var lesson = await AddLessonAsync(db, "Previous migration", "Existing content");
            var source = await ReadAsync(db, Key(lesson));
            var version = Chunker.Version;
            db.Add(new IndexedSourceRow
            {
                Id = Guid.CreateVersion7(), SourceId = lesson.Id, SourceKind = SearchSourceKind.Lesson,
                ContentFingerprint = source.ContentFingerprint, Model = version.Model, ModelRevision = version.ModelRevision,
                EncoderVersion = version.EncoderVersion, ChunkerVersion = version.ChunkerVersion, IndexedAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
            await db.Database.MigrateAsync();
            Assert.False(db.Database.HasPendingModelChanges());
            Assert.Equal(source.ContentFingerprint, (await ReadAsync(db, Key(lesson))).ContentFingerprint);
            Assert.Equal(source.ContentFingerprint, (await db.Set<IndexedSourceRow>().SingleAsync()).ContentFingerprint);
            Assert.Null(await new EfSearchProcessingAuthority(db, Chunker).ReadAsync(default));
        }
        finally
        {
            await using var drop = new NpgsqlCommand($"""DROP DATABASE "{database}" """, admin);
            await drop.ExecuteNonQueryAsync();
        }
    }

    [Theory]
    [InlineData("body")]
    [InlineData("example")]
    [InlineData("archive")]
    [InlineData("delete")]
    public async Task ChangesDuringEmbeddingAreReconciledFromTheLiveSource(string change)
    {
        await using var db = postgres.CreateContext();
        await using var indexContext = postgres.CreateContext();
        var lesson = await AddLessonAsync(db, "In-flight edit", "Original body.");
        var key = Key(lesson);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = limit.Token;
        var embedder = new SearchIndexEncoder(new GateModel(entered, resume), Chunker,
            Microsoft.Extensions.Options.Options.Create(new EmbeddingOptions()), indexContext);
        var store = postgres.CreateStore();
        var workflow = new SearchIndexingWorkflow(new EfSearchSourceReader(indexContext), store,
            new EfSearchProcessingAuthority(indexContext, Chunker), Chunker, embedder);
        var indexing = workflow.ReconcileAsync(key, 2, ct);
        await entered.Task.WaitAsync(ct);
        try
        {
            switch (change)
            {
                case "body": lesson.Edit(lesson.Title, "New body.", lesson.SortOrder); break;
                case "example": lesson.Examples[0].Edit("Changed evidence", "Changed paraphrase", 1); break;
                case "archive": lesson.Archive(); break;
                case "delete": db.Remove(lesson); break;
                default: throw new ArgumentOutOfRangeException(nameof(change));
            }
            // This commit completes while inference is paused. The workflow holds no publication locks.
            await db.SaveChangesAsync(ct);
        }
        finally
        {
            resume.TrySetResult();
        }

        bool eligible = change is "body" or "example";
        Assert.Equal(eligible ? SearchIndexingOutcome.Indexed : SearchIndexingOutcome.RemovedOrAbsent, await indexing);
        Assert.Equal(eligible ? SearchIndexState.Current : SearchIndexState.Ineligible, await store.GetStateAsync(key, ct));
        if (change == "body")
        {
            Assert.False(await db.Set<SearchChunkRow>().AnyAsync(row => row.Text == "Original body." &&
                db.Set<IndexedSourceRow>().Any(owner => owner.Id == row.IndexedSourceId && owner.SourceId == key.Id), ct));
        }
    }

    public static bool ModelDirectoryConfigured => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BANDUP_ONNX_TEST_MODELS"));

    [Fact(SkipUnless = nameof(ModelDirectoryConfigured), Skip = "Set BANDUP_ONNX_TEST_MODELS to opt in.")]
    public async Task RealEncoderPersistsVectorsInExactChunkOrderAndRejectsAnOpenTransaction()
    {
        var embedding = Microsoft.Extensions.Options.Options.Create(new EmbeddingOptions
        {
            Enabled = true,
            ArtifactPath = Path.Combine(Environment.GetEnvironmentVariable("BANDUP_ONNX_TEST_MODELS")!, "minilm")
        });
        var realChunker = new SearchChunker(embedding, Microsoft.Extensions.Options.Options.Create(new RerankingOptions()));
        using var model = new LocalEmbeddingModel(embedding.Value);
        await using var db = postgres.CreateContext();
        var encoder = new SearchIndexEncoder(model, realChunker, embedding, db);
        var lesson = await AddLessonAsync(db, "Forest ecology",
            string.Join("\n\n", Enumerable.Range(1, 10).Select(i => $"Habitat number {i} has a different rainfall.")));
        var key = Key(lesson);
        var store = postgres.CreateStore(realChunker);
        var workflow = new SearchIndexingWorkflow(new EfSearchSourceReader(db), store,
            new EfSearchProcessingAuthority(db, realChunker), realChunker, encoder);
        Assert.Equal(SearchIndexingOutcome.Indexed, await workflow.ReconcileAsync(key, 2, default));
        var planned = realChunker.Chunk(await ReadAsync(db, key));
        var stored = await db.Set<SearchChunkRow>().Where(row =>
            db.Set<IndexedSourceRow>().Any(owner => owner.Id == row.IndexedSourceId && owner.SourceId == key.Id))
            .OrderBy(row => row.Ordinal).ToListAsync();
        Assert.Equal(planned.Count, stored.Count);
        Assert.True(stored.Count > 8);
        foreach (var (chunk, row) in planned.Zip(stored))
        {
            Assert.Equal(chunk.Text, row.Text);
            float[] expected = await model.EmbedAsync(chunk.Text);
            Assert.InRange(expected.Zip(row.Embedding.ToArray(), (a, b) => Math.Abs(a - b)).Max(), 0, 0.0001f);
        }
        await using var transaction = await db.Database.BeginTransactionAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await encoder.EmbedBatchAsync(["boundary"], default));
    }

    private sealed class GateModel(TaskCompletionSource entered, TaskCompletionSource resume) : IEmbeddingModel
    {
        private int attempts;
        public int Dimensions => 384;
        public Task<float[]> EmbedAsync(string text, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public async Task<float[][]> EmbedBatchAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken)
        {
            Assert.Null(System.Transactions.Transaction.Current);
            if (Interlocked.Increment(ref attempts) == 1)
            {
                entered.SetResult();
                await resume.Task.WaitAsync(cancellationToken);
            }
            return Enumerable.Range(0, texts.Count).Select(Unit).ToArray();
        }
    }

    private async Task WaitForLockAsync(string query, CancellationToken ct)
    {
        await using var observer = new NpgsqlConnection(postgres.ConnectionString);
        await observer.OpenAsync(ct);
        await using var command = new NpgsqlCommand("""
            SELECT EXISTS (SELECT 1 FROM pg_stat_activity WHERE datname = current_database()
                AND wait_event_type = 'Lock' AND query LIKE $1)
            """, observer);
        command.Parameters.Add(new NpgsqlParameter { Value = query });
        while (!(bool)(await command.ExecuteScalarAsync(ct))!)
        {
            await Task.Delay(20, ct);
        }
    }

    private static SearchSourceKey Key(Lesson lesson) => new(SearchSourceKind.Lesson, lesson.Id);

    private static async Task<Lesson> AddLessonAsync(BandUpDbContext db, string title, string body)
    {
        var lesson = Lesson.CreateDraft(title, body, QuestionType.TrueFalseNotGiven, 0);
        lesson.AddExample("Public worked evidence", "Public worked paraphrase", 1);
        lesson.Publish();
        db.Add(lesson);
        await db.SaveChangesAsync();
        return lesson;
    }

    private static async Task<SearchSourceSnapshot> ReadAsync(BandUpDbContext db, SearchSourceKey source) =>
        Assert.IsType<SearchSourceSnapshot>(await new EfSearchSourceReader(db).ReadAsync(source));

    private static EmbeddedSearchChunk[] Embed(SearchSourceSnapshot source) =>
        Chunker.Chunk(source).Select(chunk => new EmbeddedSearchChunk(chunk, Unit(chunk.Ordinal))).ToArray();

    private static float[] Unit(int dimension)
    {
        var values = new float[384];
        values[dimension] = 1;
        return values;
    }

    // Store tests isolate persistence behavior from the separate pinned-tokenizer test.
    private static int? Count(string text, int limit, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        int count = 2 + text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        return count <= limit ? count : null;
    }
}

public sealed class SearchPostgres : IAsyncLifetime
{
    private readonly PostgreSqlContainer container = new PostgreSqlBuilder("pgvector/pgvector:pg17").Build();

    internal string ConnectionString => container.GetConnectionString();

    public async ValueTask InitializeAsync()
    {
        await container.StartAsync();
        await using var context = CreateContext();
        await context.Database.MigrateAsync();
        Assert.NotNull(await new EfSearchProcessingAuthority(context, SearchPersistenceTests.Chunker)
            .TryActivateAsync(null, default));
    }

    internal BandUpDbContext CreateContext() => new(Options());

    internal async Task<ActiveSearchVersion> ActiveAsync()
    {
        await using var context = CreateContext();
        return Assert.IsType<ActiveSearchVersion>(await new EfSearchProcessingAuthority(context, SearchPersistenceTests.Chunker)
            .ReadAsync(default));
    }

    internal ISearchIndexStore CreateStore(ISearchChunker? chunker = null) =>
        new EfSearchIndexStore(Options(), chunker ?? SearchPersistenceTests.Chunker, TimeProvider.System);

    public ValueTask DisposeAsync() => container.DisposeAsync();

    private DbContextOptions<BandUpDbContext> Options() =>
        new DbContextOptionsBuilder<BandUpDbContext>().UseNpgsql(ConnectionString).Options;
}
