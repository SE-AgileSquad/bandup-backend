using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using BandUp.Application.Features.Search;
using BandUp.Domain.Content;
using BandUp.Domain.Exams;
using BandUp.Infrastructure.Persistence;
using BandUp.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace BandUp.IntegrationTests;

internal sealed record EvaluationCase(string Id, string Group, string Expected, string Question, string? Profile,
    string[]? Claims, EvaluationEvidence[]? Evidence, string? Reason);
internal sealed record EvaluationEvidence(string Source, string Field, int? ExampleOrder, string Quote);
internal sealed record EvaluationCorpusLock(string Pack, string ManifestSha256, string ApprovalSha256,
    string InventorySha256, string PublishedSha256);
internal sealed record EvaluationDataset(string Version, string JudgmentStatus, string ReviewPacketSha256,
    EvaluationCorpusLock Corpus, EvaluationCase Preflight, EvaluationCase[] Cases);

internal sealed class AssistantEvaluationCorpus
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private sealed record SourceInput(string Ref, string Title, string Body, QuestionInput[]? Questions, ExampleInput[]? Examples);
    private sealed record QuestionInput(string Ref);
    private sealed record ExampleInput(int SortOrder, string EvidenceSentence, string Paraphrase);
    private sealed record Pack(string PackId, SourceInput[] Passages, SourceInput[] Lessons);
    private sealed record Approval(string ManifestSha256, string[] AnswerKeyRefs, bool AnswerKeysAndVariantsConfirmed);
    private sealed record Published(string Kind, Guid Id);
    private sealed record Catalog(ActiveSearchVersion Active, Chunk[] Chunks);
    private sealed record Chunk(string Reference, SearchSourceKey Key, int? Revision, int Ordinal, string Text,
        SearchCitationField CitationField, int? ExampleOrder, int CitationStart, int CitationLength);
    internal sealed record Snapshot(string Reference, SearchSourceSnapshot Source);

    private readonly Pack pack;
    private readonly Catalog catalog;
    private readonly string manifest;
    internal EvaluationDataset Dataset { get; }
    internal string DatasetHash { get; }
    internal SearchIndexVersion ProcessingVersion => catalog.Active.Version;

    internal AssistantEvaluationCorpus(string root)
    {
        var tool = Path.Combine(root, "tools", "assistant");
        var frozen = File.ReadAllBytes(Path.Combine(tool, "evaluation.v2.json"));
        DatasetHash = Digest(frozen);
        Assert.True(DatasetHash == File.ReadAllText(Path.Combine(tool, "evaluation.v2.sha256")).Trim(),
            "The evaluation data differs from the frozen hash.");
        Dataset = Deserialize<EvaluationDataset>(frozen);
        ReadPinned(Path.Combine(root, "docs", "assistant", "evaluation-review.v2.md"), Dataset.ReviewPacketSha256);

        var manifestBytes = ReadPinned(Path.Combine(root, "local-reference", "reading-content-v1",
            "BandUp-Reading-Content-v1", "content.json"), Dataset.Corpus.ManifestSha256);
        manifest = System.Text.Encoding.UTF8.GetString(manifestBytes);
        pack = Deserialize<Pack>(manifestBytes);
        var card4 = Path.Combine(root, "tools", "retrieval", ".local", "card4-evaluation");
        var approval = Deserialize<Approval>(ReadPinned(Path.Combine(card4, "reviewer-approval.json"), Dataset.Corpus.ApprovalSha256));
        var published = Deserialize<Dictionary<string, Published>>(
            ReadPinned(Path.Combine(card4, "published.json"), Dataset.Corpus.PublishedSha256));
        catalog = Deserialize<Catalog>(ReadPinned(Path.Combine(card4, "inventory.json"), Dataset.Corpus.InventorySha256));
        Assert.Equal(Dataset.Corpus.Pack, pack.PackId);
        Assert.True(approval.AnswerKeysAndVariantsConfirmed && approval.ManifestSha256 == Dataset.Corpus.ManifestSha256 &&
            approval.AnswerKeyRefs.Length == 60 &&
            approval.AnswerKeyRefs.ToHashSet(StringComparer.Ordinal).SetEquals(pack.Passages.SelectMany(item =>
                item.Questions!.Select(question => question.Ref))), "The archived batch approval does not cover this manifest.");
        Assert.Equal(6, pack.Passages.Length);
        Assert.Equal(5, pack.Lessons.Length);
        Assert.Equal(86, catalog.Chunks.Length);
        Assert.Equal(11, published.Count);
        Assert.All(catalog.Chunks, chunk => Assert.True(published.TryGetValue(chunk.Reference, out var item) &&
            item.Id == chunk.Key.Id && item.Kind == chunk.Key.Kind.ToString(), "The archive does not bind this chunk to a publication."));
        Assert.Equal(34, Dataset.Cases.Select(item => item.Id).Distinct().Count());
        Assert.Equal(34, Dataset.Cases.Length);
        Assert.Equal(10, Dataset.Cases.Count(item => item.Group == "fs_answerable" && item.Expected == "answer"));
        Assert.Equal(10, Dataset.Cases.Count(item => item.Group == "fs_unanswerable" && item.Expected == "abstain"));
        Assert.Equal(10, Dataset.Cases.Count(item => item.Group == "challenge"));
        Assert.Equal(4, Dataset.Cases.Count(item => item.Group == "personalization"));
        Assert.Equal("preflight", Dataset.Preflight.Group);
        Assert.Equal("answer", Dataset.Preflight.Expected);
        Assert.Null(Dataset.Preflight.Profile);
        Assert.DoesNotContain(Dataset.Cases, item => item.Id == Dataset.Preflight.Id || item.Question == Dataset.Preflight.Question);
        ValidateCases(Dataset.Cases.Append(Dataset.Preflight));
    }

    internal (EvaluationCase[] Cases, string Hash) ReadDevelopmentCases(string root, bool checklist)
    {
        string filename = checklist ? "development-checklist.v1.json" : "development.v1.json";
        var bytes = File.ReadAllBytes(Path.Combine(root, "tools", "assistant", filename));
        var cases = Deserialize<EvaluationCase[]>(bytes);
        Assert.Equal(checklist ? 6 : 8, cases.Length);
        Assert.Equal(cases.Length, cases.Select(item => item.Id).Distinct().Count());
        var frozen = Dataset.Cases.Append(Dataset.Preflight);
        Assert.All(cases, item =>
        {
            Assert.Equal("development", item.Group);
            Assert.DoesNotContain(frozen, original => original.Id == item.Id || original.Question == item.Question);
        });
        ValidateCases(cases);
        return (cases, Digest(bytes));
    }

    private void ValidateCases(IEnumerable<EvaluationCase> cases)
    {
        foreach (var item in cases)
        {
            if (item.Expected == "abstain")
            {
                Assert.False(string.IsNullOrWhiteSpace(item.Reason));
                continue;
            }
            Assert.NotEmpty(item.Claims!);
            Assert.NotEmpty(item.Evidence!);
            Assert.All(item.Evidence!, evidence => Assert.Contains(catalog.Chunks, chunk =>
                chunk.Reference == evidence.Source &&
                string.Equals(chunk.CitationField.ToString(), evidence.Field, StringComparison.OrdinalIgnoreCase) &&
                chunk.ExampleOrder == evidence.ExampleOrder && chunk.Text.Contains(evidence.Quote, StringComparison.Ordinal)));
        }
    }

    internal async Task<string> RestoreAsync(BandUpTestEnvironment environment, CancellationToken ct)
    {
        // The connection comes solely from the test fixture's disposable container.
        string database = $"bandup_demo_eval_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(environment.MigratedConnectionString))
        {
            await admin.OpenAsync(ct);
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync(ct);
        }
        var connection = new NpgsqlConnectionStringBuilder(environment.MigratedConnectionString)
        {
            Database = database, Pooling = false,
        }.ConnectionString;
        await using var db = BandUpTestEnvironment.CreateContext(connection);
        await db.Database.MigrateAsync(ct);
        await ReadingDemoSeeder.RunAsync("Development", true, connection, manifest, false, ct);

        // Recreate the pinned publication state for this disposable fixture. Use the synthetic
        // seed actor for fixture verification. The archived human approval remains untouched.
        var actor = await db.Users.SingleAsync(user => user.Email == ReadingDemoSeeder.AuthorEmail, ct);
        var now = DateTimeOffset.UtcNow;
        foreach (var passage in await db.Passages.Include(item => item.Questions).ThenInclude(item => item.AnswerKey).ToListAsync(ct))
        {
            foreach (var question in passage.Questions)
            {
                question.VerifyAnswerKey(actor.Id, now);
            }
            passage.Publish(now);
        }
        foreach (var lesson in await db.Lessons.Include(item => item.Examples).ToListAsync(ct))
        {
            lesson.Publish();
        }
        await db.SaveChangesAsync(ct);
        return connection;
    }

    internal async Task<Snapshot[]> IndexAsync(IServiceProvider services, CancellationToken ct)
    {
        await using var scope = services.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<BandUpDbContext>();
        var passages = await db.Passages.ToDictionaryAsync(item => item.Title, item => item.Id, ct);
        var lessons = await db.Lessons.ToDictionaryAsync(item => item.Title, item => item.Id, ct);
        Assert.Equal(pack.Passages.Length, passages.Count);
        Assert.Equal(pack.Lessons.Length, lessons.Count);

        var snapshots = new List<Snapshot>();
        var active = Assert.IsType<ActiveSearchVersion>(
            await sp.GetRequiredService<ISearchProcessingAuthority>().TryActivateAsync(null, ct));
        Assert.Equal(catalog.Active.Version, active.Version);
        var reader = sp.GetRequiredService<ISearchSourceReader>();
        var chunker = sp.GetRequiredService<ISearchChunker>();
        var workflow = sp.GetRequiredService<SearchIndexingWorkflow>();
        foreach (var item in pack.Passages.Concat(pack.Lessons))
        {
            var key = item.Questions is not null
                ? new SearchSourceKey(SearchSourceKind.ReadingPassage, passages[item.Title])
                : new SearchSourceKey(SearchSourceKind.Lesson, lessons[item.Title]);
            var publication = Assert.IsType<SearchSourceSnapshot>(await reader.ReadAsync(key, ct));
            Assert.Equal(item.Title, publication.Sections.Single(field => field.Field == SearchCitationField.Title).Text);
            Assert.Equal(item.Body, publication.Sections.Single(field => field.Field == SearchCitationField.Body).Text);
            Assert.Equal((item.Examples ?? []).OrderBy(example => example.SortOrder)
                    .Select(example => (example.SortOrder, example.EvidenceSentence + "\n" + example.Paraphrase)),
                publication.Sections.Where(field => field.Field == SearchCitationField.Example)
                    .Select(field => (field.ExampleOrder!.Value, field.Text)));
            var actual = chunker.Chunk(publication, ct);
            var archived = catalog.Chunks.Where(chunk => chunk.Reference == item.Ref).OrderBy(chunk => chunk.Ordinal).ToArray();
            Assert.Equal(archived.Length, actual.Count);
            Assert.All(actual.Zip(archived), pair =>
            {
                var (chunk, expected) = pair;
                var field = publication.Sections.Single(section =>
                    section.Field == chunk.Citation.Field && section.ExampleId == chunk.Citation.ExampleId);
                Assert.Equal((expected.Revision, expected.Ordinal, expected.Text, expected.CitationField, expected.ExampleOrder,
                        expected.CitationStart, expected.CitationLength),
                    (publication.Revision, chunk.Ordinal, chunk.Text, chunk.Citation.Field, field.ExampleOrder,
                        chunk.Citation.Start, chunk.Citation.Length));
            });
            Assert.Equal(SearchIndexingOutcome.Indexed, await workflow.ReconcileAsync(key, 1, ct));
            snapshots.Add(new(item.Ref, publication));
        }
        return [.. snapshots];
    }

    internal static async Task SeedHistoryAsync(IServiceProvider services, Snapshot[] corpus, string profile,
        Guid learner, CancellationToken ct)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BandUpDbContext>();
        var passageId = corpus.Single(item => item.Reference == "P03").Source.Key.Id;
        var passage = await db.Passages.Include(item => item.Questions).ThenInclude(item => item.AnswerKey)
            .SingleAsync(item => item.Id == passageId, ct);
        ScoringKey[] keys = [.. passage.Questions.Select(question => new ScoringKey(question.Id,
            question.Type, question.AnswerKey!.CorrectAnswer, []))];
        var now = DateTimeOffset.UtcNow.AddMinutes(-1);
        if (profile == "completion-perfect")
        {
            AddAttempt(keys.First(item => item.Type == QuestionType.SentenceCompletion), "synthetic incorrect", now.AddMinutes(-30));
            AddAttempt(null, string.Empty, now);
        }
        else
        {
            (ScoringKey key, string answer) = profile switch
            {
                "tfng-contradiction" => (keys.First(item => item.Type == QuestionType.TrueFalseNotGiven &&
                    item.CorrectAnswer.Equals("False", StringComparison.OrdinalIgnoreCase)), "Not Given"),
                "tfng-missing" => (keys.First(item => item.Type == QuestionType.TrueFalseNotGiven &&
                    item.CorrectAnswer.Equals("Not Given", StringComparison.OrdinalIgnoreCase)), "False"),
                "completion-error" => (keys.First(item => item.Type == QuestionType.SentenceCompletion), "synthetic incorrect"),
                _ => throw new InvalidOperationException("Unknown synthetic learner profile."),
            };
            AddAttempt(key, answer, now);
        }
        await db.SaveChangesAsync(ct);

        void AddAttempt(ScoringKey? incorrect, string answer, DateTimeOffset submittedAt)
        {
            var attempt = Attempt.Start(learner, passageId, submittedAt.AddMinutes(-1), TimeSpan.FromMinutes(8));
            attempt.Submit([.. keys.Select(key => new SubmittedAnswer(key.QuestionId,
                key == incorrect ? answer : key.CorrectAnswer))], keys, Guid.NewGuid().ToString("N"), submittedAt);
            db.Add(attempt);
        }
    }

    private static byte[] ReadPinned(string path, string digest)
    {
        var bytes = File.ReadAllBytes(path);
        Assert.True(Digest(bytes) == digest, $"Pinned corpus input differs: {Path.GetFileName(path)}.");
        return bytes;
    }

    private static T Deserialize<T>(byte[] bytes) where T : class => JsonSerializer.Deserialize<T>(bytes, Json)!;

    private static string Digest(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}
