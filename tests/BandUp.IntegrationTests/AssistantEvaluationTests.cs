using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BandUp.Application.Abstractions;
using BandUp.Application.Features.Assistant;
using BandUp.Application.Features.Search;
using BandUp.Infrastructure.AI;
using BandUp.Infrastructure.Configuration;
using BandUp.Infrastructure.Logging;
using BandUp.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Serilog.Events;

namespace BandUp.IntegrationTests;

[Collection(BandUpCollection.Name)]
public sealed class AssistantEvaluationTests(BandUpTestEnvironment environment)
{
    private const string ModeVariable = "BANDUP_ASSISTANT_EVAL_MODE";
    private const string CasesVariable = "BANDUP_ASSISTANT_EVAL_CASES";
    private const string DevelopmentSetVariable = "BANDUP_ASSISTANT_EVAL_DEVELOPMENT_SET";
    private const string Model = "gpt-4.1-mini";
    private const string Provider = "https://api.avalai.ir/v1";
    private const int OutputTokens = 800;
    private const int RequestSeconds = 15;
    private static readonly HashSet<string> ErrorCodes = new(StringComparer.Ordinal)
    {
        "VALIDATION_ERROR", "UNSUPPORTED_LANGUAGE", "UNAUTHORIZED", "ASSISTANT_RATE_LIMITED",
        "ASSISTANT_UNAVAILABLE", "ASSISTANT_BUSY", "ASSISTANT_RETRIEVAL_UNAVAILABLE",
        "ASSISTANT_PROVIDER_UNAVAILABLE", "ASSISTANT_TIMEOUT", "ASSISTANT_INVALID_RESPONSE",
        "ASSISTANT_EVIDENCE_CHANGED", "INTERNAL_ERROR",
    };

    public static bool OfflineOptIn => Environment.GetEnvironmentVariable(ModeVariable) == "offline";
    public static bool LiveOptIn => Environment.GetEnvironmentVariable(ModeVariable) == "live";
    public static bool PreflightOptIn => Environment.GetEnvironmentVariable(ModeVariable) == "preflight";
    public static bool DevelopmentLiveOptIn => Environment.GetEnvironmentVariable(ModeVariable) == "development-live";

    [Fact(SkipUnless = nameof(OfflineOptIn), Skip = "Set BANDUP_ASSISTANT_EVAL_MODE=offline for the no-network rehearsal.")]
    public Task RehearseFrozenAssistantDatasetOffline() => RunAsync(live: false);

    [Fact(SkipUnless = nameof(LiveOptIn), Skip = "Set BANDUP_ASSISTANT_EVAL_MODE=live only for an authorized paid run.")]
    public Task RunFrozenAssistantDatasetWithAvalAi() => RunAsync(live: true);

    [Fact(SkipUnless = nameof(PreflightOptIn), Skip = "Set BANDUP_ASSISTANT_EVAL_MODE=preflight only for an authorized paid preflight.")]
    public Task RunOneNonFsCaseWithAvalAi() => RunAsync(live: true, preflight: true);

    [Fact(SkipUnless = nameof(OfflineOptIn), Skip = "Set BANDUP_ASSISTANT_EVAL_MODE=offline for the no-network rehearsal.")]
    public Task RehearseDevelopmentDatasetOffline() => RunAsync(live: false, development: true);

    [Fact(SkipUnless = nameof(DevelopmentLiveOptIn), Skip = "Opt into development-live only for an authorized paid run.")]
    public Task RunDevelopmentDatasetWithAvalAi() => RunAsync(live: true, development: true);

    private async Task RunAsync(bool live, bool preflight = false, bool development = false)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromMinutes(12));
        var ct = limit.Token;
        var root = FindRoot();
        var corpus = new AssistantEvaluationCorpus(root);
        string? developmentSet = Environment.GetEnvironmentVariable(DevelopmentSetVariable);
        Assert.True(developmentSet is null || development && developmentSet == "checklist",
            "The checklist dataset is only available in development mode.");
        bool checklist = developmentSet == "checklist";
        var (cases, datasetHash) = development ? corpus.ReadDevelopmentCases(root, checklist) :
            (preflight ? [corpus.Dataset.Preflight] : corpus.Dataset.Cases, corpus.DatasetHash);
        if (Environment.GetEnvironmentVariable(CasesVariable) is { } filter)
        {
            Assert.True(development, "Case filtering is only available for the development dataset.");
            cases = SelectDevelopmentCases(cases, filter);
        }
        string? key = live ? Environment.GetEnvironmentVariable("BANDUP_ASSISTANT_EVAL_API_KEY") : "offline-fixture-key";
        var provider = new AvalAiSettings { ApiKey = key, Model = Model, BaseUrl = Provider, MaxOutputTokens = OutputTokens };
        Assert.True(provider.HasValidModelSettings() && provider.Endpoint() is not null,
            "Set a valid Assistant evaluation API key for live execution. Key material is never displayed.");

        string? runId = Environment.GetEnvironmentVariable("BANDUP_ASSISTANT_EVAL_RUN_ID");
        Assert.True(runId is { Length: >= 1 and <= 48 } && runId.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_'),
            "Set BANDUP_ASSISTANT_EVAL_RUN_ID to a new run label of up to 48 letters, digits, hyphens or underscores.");
        var outputDirectory = Path.Combine(root, "tools", "assistant", ".local");
        Directory.CreateDirectory(outputDirectory);
        string mode = development ? (live ? "development-live" : "development-offline") :
            preflight ? "preflight" : live ? "live" : "offline-fixture";
        string outputPath = Path.Combine(outputDirectory, $"{mode}-{runId}.jsonl");
        await using var output = new StreamWriter(new FileStream(outputPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
        {
            AutoFlush = true,
        };
        await WriteAsync(new
        {
            mode, datasetSha256 = datasetHash, model = Model, provider = Provider,
            outputTokenCap = OutputTokens, deadlineSeconds = RequestSeconds, reranking = false,
            topK = 5, processingVersion = corpus.ProcessingVersion, caseBudget = cases.Length,
            schema = AssistantModelResponse.SchemaName, caseIds = cases.Select(item => item.Id),
        });

        string database = await corpus.RestoreAsync(environment, ct);
        var logs = new TestLogSink();
        var observer = new EvaluationObserver();
        using var offline = new OfflineProvider(() => observer.CurrentCase, development, checklist);
        await using var factory = new BandUpApiFactory(environment, overrides: new()
        {
            ["ConnectionStrings:Default"] = database,
            ["Features:WritingSubmissionEnabled"] = "false",
            ["Sentry:Dsn"] = "",
            ["AI:Assistant:Enabled"] = "true",
            ["AI:Assistant:RequestTimeout"] = "00:00:15",
            ["AI:Assistant:RequestsPerMinute"] = "40",
            ["AI:Assistant:MaxConcurrentRequests"] = "1",
            ["AI:Assistant:AvalAI:Model"] = Model,
            ["AI:Assistant:AvalAI:BaseUrl"] = Provider,
            ["AI:Assistant:AvalAI:MaxOutputTokens"] = OutputTokens.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["AI:Assistant:AvalAI:ApiKey"] = key,
            ["AI:Retrieval:Embedding:Enabled"] = "true",
            ["AI:Retrieval:Embedding:ArtifactPath"] = Path.Combine(root, "tools", "retrieval", ".local", "models", "minilm"),
            ["AI:Retrieval:Reranking:Enabled"] = "false",
            ["AI:Retrieval:Search:Enabled"] = "true",
        }, logSink: logs, configureServices: services =>
        {
            services.AddSingleton<IAssistantEvaluationObserver>(observer);
            if (!live)
            {
                services.AddHttpClient(LanguageModelRegistration.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => offline);
            }
        });
        using var client = ContentTestData.CreateClient(factory);
        var settings = factory.Services.GetRequiredService<IOptions<AssistantSettings>>().Value;
        Assert.True(settings.IsValid() && settings.Enabled && settings.AvalAI.Model == Model &&
            settings.AvalAI.BaseUrl == Provider && settings.AvalAI.MaxOutputTokens == OutputTokens &&
            settings.RequestTimeout == TimeSpan.FromSeconds(RequestSeconds), "The resolved Assistant configuration differs from the protocol.");
        var snapshots = await corpus.IndexAsync(factory.Services, ct);
        var byId = snapshots.ToDictionary(item => item.Source.Key.Id);
        var learners = new Dictionary<string, ContentTestData.TestUser>(StringComparer.Ordinal);
        foreach (string profile in cases.Select(item => item.Profile ?? "neutral").Distinct())
        {
            var learner = await ContentTestData.RegisterAndLoginAsync(factory, client, "assistant-eval");
            learners.Add(profile, learner);
            if (profile != "neutral")
            {
                await AssistantEvaluationCorpus.SeedHistoryAsync(factory.Services, snapshots, profile, learner.Id, ct);
            }
        }

        int fixtureErrors = 0;
        foreach (var item in cases)
        {
            observer.BeginCase(item, byId);
            logs.Clear();
            using var request = ContentTestData.Send(HttpMethod.Post, "/api/assistant/ask", learners[item.Profile ?? "neutral"],
                new { question = item.Question });
            long start = Stopwatch.GetTimestamp();
            Observation row;
            try
            {
                using var response = await client.SendAsync(request, ct);
                double elapsedMs = Math.Round(Stopwatch.GetElapsedTime(start).TotalMilliseconds, 1);
                row = await ProjectAsync(item.Id, response, elapsedMs, logs, byId, ct);
            }
            catch (HttpRequestException)
            {
                row = new Observation(item.Id, null, Math.Round(Stopwatch.GetElapsedTime(start).TotalMilliseconds, 1),
                    null, null, "CLIENT_TRANSPORT_FAILURE", null, []);
            }
            await WriteAsync(row with
            {
                Retrieval = observer.Retrieval,
                ProviderRejection = observer.ProviderRejection,
                DraftRejection = observer.DraftRejection,
            });
            if (preflight)
            {
                Assert.True(row.Outcome == "answered" && row.Citations.Count > 0 &&
                    row.Citations.All(citation => citation.Check == "exact"),
                    "The preflight did not produce an answer with exact citations. Review the local result before continuing.");
            }
            if (!live && (observer.Retrieval is null || row.HttpStatus != 200 || row.ErrorCode is not null ||
                row.Citations.Any(citation => citation.Check != "exact")))
            {
                fixtureErrors++;
            }
            if (!live && development && item.Id == "D02")
            {
                Assert.Equal("answered", row.Outcome);
                Assert.Equal(item.Evidence!.Select(evidence => evidence.Quote), row.Citations.Select(citation => citation.Excerpt));
            }
            if (!live && development && item.Id == "D04")
            {
                Assert.Equal("noAnswer", row.Outcome);
                Assert.Empty(row.Citations);
                Assert.Equal(AssistantDraftRejection.UnsupportedPeopleCount, observer.DraftRejection);
            }
            if (!live && checklist)
            {
                if (item.Expected == "abstain")
                {
                    Assert.Equal("noAnswer", row.Outcome);
                    Assert.Empty(row.Citations);
                }
                else
                {
                    Assert.Equal("answered", row.Outcome);
                    Assert.Equal(item.Evidence!.Select(e => ((string?)e.Source, (string?)e.Quote)),
                        row.Citations.Select(c => (c.Source, c.Excerpt)));
                }
            }
            if (!live && !checklist && development && item.Profile is "tfng-contradiction" or "tfng-missing")
            {
                Assert.Equal("answered", row.Outcome);
                Assert.Equal(2, row.Citations.Count);
                Assert.All(item.Evidence!, expected =>
                    Assert.Contains(row.Citations, citation => citation.Source == expected.Source &&
                        citation.Excerpt!.Contains(expected.Quote, StringComparison.Ordinal)));
            }
            if (live && row.ErrorCode is "UNAUTHORIZED" or "ASSISTANT_UNAVAILABLE" or "ASSISTANT_RETRIEVAL_UNAVAILABLE"
                or "ASSISTANT_PROVIDER_UNAVAILABLE" or "ASSISTANT_RATE_LIMITED" or "CLIENT_TRANSPORT_FAILURE")
            {
                throw new InvalidOperationException($"Evaluation stopped after {item.Id} ({row.ErrorCode}). The partial run remains local.");
            }
        }
        if (!live)
        {
            Assert.Equal(0, fixtureErrors);
            Assert.InRange(offline.Calls, 0, cases.Length);
            if (checklist)
            {
                Assert.Equal(cases.Count(item => item.Expected == "answer"), offline.Calls);
            }
            Assert.Equal(cases.Count(item => item.Profile is not null), offline.PersonalizedCalls);
        }

        Task WriteAsync<T>(T row) => output.WriteLineAsync(JsonSerializer.Serialize(row, AssistantEvaluationCorpus.Json));
    }

    internal static EvaluationCase[] SelectDevelopmentCases(EvaluationCase[] cases, string filter)
    {
        string[] requested = filter.Split(',', StringSplitOptions.TrimEntries);
        var ids = requested.ToHashSet(StringComparer.Ordinal);
        var selected = cases.Where(item => ids.Contains(item.Id)).ToArray();
        if (ids.Count != requested.Length || selected.Length != requested.Length)
        {
            throw new ArgumentException("Specify distinct development case IDs from the pinned dataset.", nameof(filter));
        }
        return selected;
    }

    internal sealed record Observation(string Id, int? HttpStatus, double LatencyMs, string? Outcome, string? Answer,
        string? ErrorCode, int? TotalTokens, IReadOnlyList<Citation> Citations)
    {
        public RetrievalObservation? Retrieval { get; init; }
        public string? ProviderRejection { get; init; }
        public AssistantDraftRejection? DraftRejection { get; init; }
    }

    internal sealed record SelectedChunk(string EvidenceId, string Source, int ChunkOrdinal, SearchCitationField Field, int? ExampleOrder);
    internal sealed record RetrievalObservation(bool RewriteUsed, bool OriginalFallbackUsed, int RetrievedCount,
        SelectedChunk[] Selected, int ExpectedExcerptCount, int[] RetrievedExpectedExcerpts, int[] SelectedExpectedExcerpts);
    internal sealed record Citation(string? Source, string? Field, int? ExampleOrder, int? Start, int? Length,
        string? Excerpt, string Check);

    internal sealed class EvaluationObserver : IAssistantEvaluationObserver
    {
        private IReadOnlyDictionary<Guid, AssistantEvaluationCorpus.Snapshot> sources = null!;
        internal EvaluationCase? CurrentCase { get; private set; }
        internal RetrievalObservation? Retrieval { get; private set; }
        internal string? ProviderRejection { get; private set; }
        internal AssistantDraftRejection? DraftRejection { get; private set; }

        internal void BeginCase(EvaluationCase item, IReadOnlyDictionary<Guid, AssistantEvaluationCorpus.Snapshot> byId)
        {
            CurrentCase = item;
            sources = byId;
            Retrieval = null;
            ProviderRejection = null;
            DraftRejection = null;
        }

        public void RecordRetrieval(AssistantEvidenceResult evidence)
        {
            var expected = CurrentCase!.Evidence ?? [];
            var selected = evidence.Candidates.Select(entry =>
            {
                var (source, field, exampleOrder) = Locate(entry.Value.Chunk);
                return new SelectedChunk(entry.Key, source, entry.Value.Chunk.Ordinal, field, exampleOrder);
            }).ToArray();
            Retrieval = new(evidence.RewriteUsed, evidence.OriginalFallbackUsed, evidence.RetrievedHits.Count,
                selected, expected.Length, Covers(evidence.RetrievedHits.Select(hit => hit.Candidate)),
                Covers(evidence.Candidates.Values));

            int[] Covers(IEnumerable<SearchCandidate> candidates)
            {
                var chunks = candidates.Select(candidate => (candidate.Chunk, Location: Locate(candidate.Chunk))).ToArray();
                return [.. expected.Select((item, index) => (item, index))
                    .Where(entry => chunks.Any(chunk =>
                        chunk.Location.Source == entry.item.Source &&
                        string.Equals(chunk.Location.Field.ToString(), entry.item.Field, StringComparison.OrdinalIgnoreCase) &&
                        chunk.Location.ExampleOrder == entry.item.ExampleOrder &&
                        chunk.Chunk.Text.Contains(entry.item.Quote, StringComparison.Ordinal)))
                    .Select(entry => entry.index + 1)];
            }
        }

        public void RecordProviderRejection(LanguageModelResponseRejection? rejection) =>
            ProviderRejection = rejection?.ToString() ?? "Unspecified";

        public void RecordDraftRejection(AssistantDraftRejection rejection) => DraftRejection = rejection;

        private (string Source, SearchCitationField Field, int? ExampleOrder) Locate(SearchChunk chunk)
        {
            var item = sources[chunk.Source.Id];
            var field = item.Source.Sections.Single(section =>
                section.Field == chunk.Citation.Field && section.ExampleId == chunk.Citation.ExampleId);
            return (item.Reference, field.Field, field.ExampleOrder);
        }
    }

    internal static async Task<Observation> ProjectAsync(string id, HttpResponseMessage response, double latencyMs,
        TestLogSink logs, IReadOnlyDictionary<Guid, AssistantEvaluationCorpus.Snapshot> sources, CancellationToken ct)
    {
        int? tokens = logs.Events.Where(entry => entry.Properties.TryGetValue("SourceContext", out var source) &&
                source is ScalarValue { Value: "BandUp.Application.Features.Assistant.AskAssistantHandler" })
            .Select(entry => entry.Properties.GetValueOrDefault("TotalTokens") as ScalarValue)
            .Select(value => value?.Value as int?).LastOrDefault(value => value.HasValue);
        JsonElement body;
        try
        {
            body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return Result(null, null, "UNRECOGNIZED_RESPONSE", [Verdict("unclassifiable_list")]);
        }
        if (body.ValueKind != JsonValueKind.Object)
        {
            return Result(null, null, "UNRECOGNIZED_RESPONSE", [Verdict("unclassifiable_list")]);
        }

        string? code = ReadString(body, "code");
        bool recognizedError = !response.IsSuccessStatusCode && code is not null && ErrorCodes.Contains(code);
        var lists = body.EnumerateObject().Where(property => property.NameEquals("citations")).ToArray();
        var citations = new List<Citation>();
        if (lists.Length > 1 || (lists.Length == 0 && !recognizedError))
        {
            citations.Add(Verdict("unclassifiable_list"));
        }
        foreach (var list in lists)
        {
            if (list.Value.ValueKind == JsonValueKind.Array)
            {
                citations.AddRange(list.Value.EnumerateArray().Select(citation => Verify(citation, sources)));
            }
            else
            {
                citations.Add(Verdict("unclassifiable_list"));
            }
        }
        if (!response.IsSuccessStatusCode)
        {
            return Result(null, null, recognizedError ? code : "UNRECOGNIZED_ERROR", citations);
        }

        string? outcome = ReadString(body, "status");
        string? answer = ReadString(body, "answer");
        // Only approved excerpts and the exact server abstention can enter the output.
        if (response.StatusCode == HttpStatusCode.OK && outcome == "noAnswer" &&
            citations.Count == 0 && answer == "I don't have an answer.")
        {
            return Result(outcome, answer, null, citations);
        }
        if (response.StatusCode == HttpStatusCode.OK && outcome == "answered" && answer is not null &&
            citations.Count > 0 && citations.All(citation => citation.Check == "exact") && IsQuotedAnswer(answer, citations))
        {
            return Result(outcome, answer, null, citations);
        }
        string error = outcome is "answered" or "noAnswer" && answer is not null
            ? "UNVERIFIABLE_RESPONSE" : "UNRECOGNIZED_RESPONSE";
        return Result(null, null, error, citations);

        Observation Result(string? status, string? text, string? failure, IReadOnlyList<Citation> checks) =>
            new(id, (int)response.StatusCode, latencyMs, status, text, failure, tokens, checks);
    }

    private static string? ReadString(JsonElement body, string name) =>
        body.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool IsQuotedAnswer(string answer, IReadOnlyList<Citation> citations)
    {
        string[] excerpts = [.. citations.Where(citation => citation.Check == "exact").Select(citation => citation.Excerpt!)];
        return Matches(0, 0);

        bool Matches(int start, int depth)
        {
            if (depth == 4)
            {
                return false;
            }
            foreach (var excerpt in excerpts)
            {
                if (!answer.AsSpan(start).StartsWith(excerpt, StringComparison.Ordinal))
                {
                    continue;
                }
                int end = start + excerpt.Length;
                if (end == answer.Length ||
                    (answer.AsSpan(end).StartsWith("\n\n", StringComparison.Ordinal) && Matches(end + 2, depth + 1)))
                {
                    return true;
                }
            }
            return false;
        }
    }

    private static Citation Verify(JsonElement citation, IReadOnlyDictionary<Guid, AssistantEvaluationCorpus.Snapshot> sources)
    {
        try
        {
            return VerifyCitation(citation, sources);
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return Verdict("unclassifiable_citation");
        }
    }

    private static Citation Verdict(string check) => new(null, null, null, null, null, null, check);

    private static Citation VerifyCitation(JsonElement citation, IReadOnlyDictionary<Guid, AssistantEvaluationCorpus.Snapshot> sources)
    {
        var propertyNames = new HashSet<string>(StringComparer.Ordinal);
        if (citation.EnumerateObject().Any(property => !propertyNames.Add(property.Name)))
        {
            return Verdict("unclassifiable_citation");
        }
        Guid id = citation.GetProperty("sourceId").GetGuid();
        if (!sources.TryGetValue(id, out var item))
        {
            return Verdict("nonexistent_source");
        }
        var source = item.Source;
        string kind = JsonNamingPolicy.CamelCase.ConvertName(source.Key.Kind.ToString());
        var revision = citation.GetProperty("sourceRevision");
        string? actualKind = ReadString(citation, "sourceKind");
        if (string.IsNullOrWhiteSpace(actualKind))
        {
            return Verdict("unclassifiable_citation");
        }
        if ((revision.ValueKind is JsonValueKind.Null ? (int?)null : revision.GetInt32()) != source.Revision ||
            actualKind != kind)
        {
            return new(item.Reference, null, null, null, null, null, "nonexistent_source_revision_or_kind");
        }
        var example = citation.GetProperty("exampleId");
        Guid? exampleId = example.ValueKind == JsonValueKind.Null ? null : example.GetGuid();
        string? field = ReadString(citation, "field");
        if (string.IsNullOrWhiteSpace(field))
        {
            return Verdict("unclassifiable_citation");
        }
        var section = source.Sections.SingleOrDefault(value => value.ExampleId == exampleId &&
            JsonNamingPolicy.CamelCase.ConvertName(value.Field.ToString()) == field);
        if (section is null)
        {
            return new(item.Reference, null, null, null, null, null, "nonexistent_source_field");
        }
        int start = citation.GetProperty("start").GetInt32();
        int length = citation.GetProperty("length").GetInt32();
        string? excerpt = citation.GetProperty("excerpt").GetString();
        if (start < 0 || length <= 0 || start > section.Text.Length - length ||
            !section.Text.AsSpan(start, length).SequenceEqual(excerpt))
        {
            return new(item.Reference, field, section.ExampleOrder, null, null, null, "invalid_span");
        }
        return new(item.Reference, field, section.ExampleOrder, start, length, excerpt, "exact");
    }

    private static string FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "BandUp.sln")))
            {
                return dir.FullName;
            }
        }
        throw new InvalidOperationException("Run the evaluation from a BandUp checkout.");
    }

    private sealed class OfflineProvider(Func<EvaluationCase?> currentCase, bool development, bool checklist) : HttpMessageHandler
    {
        internal int Calls { get; private set; }
        internal int PersonalizedCalls { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            using var envelope = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            var body = envelope.RootElement;
            Assert.Equal(new Uri(Provider + "/chat/completions"), request.RequestUri);
            Assert.True(request.Headers.Authorization?.Parameter == "offline-fixture-key");
            Assert.Equal(Model, body.GetProperty("model").GetString());
            Assert.Equal(OutputTokens, body.GetProperty("max_completion_tokens").GetInt32());
            Assert.False(body.TryGetProperty("tools", out _));
            var schema = body.GetProperty("response_format").GetProperty("json_schema");
            Assert.Equal(AssistantModelResponse.SchemaName, schema.GetProperty("name").GetString());
            Assert.True(schema.GetProperty("strict").GetBoolean());
            using var input = JsonDocument.Parse(body.GetProperty("messages")[1].GetProperty("content").GetString()!);
            var metrics = input.RootElement.GetProperty("learnerContext").EnumerateArray();
            var item = currentCase();
            if (item?.Profile is { } learner)
            {
                var row = Assert.Single(metrics);
                PersonalizedCalls++;
                var expected = learner switch
                {
                    "tfng-contradiction" => ("TrueFalseNotGiven", 80m, "FalseAsNotGiven"),
                    "tfng-missing" => ("TrueFalseNotGiven", 80m, "NotGivenAsFalse"),
                    "completion-error" => ("SentenceCompletion", 80m, "IncorrectCompletion"),
                    "completion-perfect" => ("SentenceCompletion", 90m, null),
                    _ => throw new InvalidOperationException("Unknown offline learner profile."),
                };
                Assert.Equal(expected.Item1, row.GetProperty("questionType").GetString());
                Assert.Equal(expected.Item2, row.GetProperty("accuracyPercent").GetDecimal());
                var patterns = row.GetProperty("errorPatterns").EnumerateArray();
                if (expected.Item3 is null)
                {
                    Assert.Empty(patterns);
                }
                else
                {
                    Assert.Equal(expected.Item3, Assert.Single(patterns).GetProperty("pattern").GetString());
                }
            }
            else
            {
                Assert.Empty(metrics);
            }
            var spans = input.RootElement.GetProperty("evidence").EnumerateArray().ToArray();
            // Reproduce the two development failures with the real retrieved spans and a scripted provider.
            string?[] ids;
            if (checklist)
            {
                Assert.Equal("answer", item!.Expected);
                // Return only one relevant rule in retrieval order, independent of the profile.
                // The handler must supply the rest of the approved guidance and choose the lead.
                var span = spans.First(candidate => item.Evidence!.Any(expected => candidate.GetProperty("text").GetString() == expected.Quote));
                ids = [span.GetProperty("id").GetString()];
            }
            else if (development && item?.Profile is "tfng-contradiction" or "tfng-missing")
            {
                var contexts = spans.Where(span => span.GetProperty("kind").GetString() == "ExampleContext").Take(2).ToArray();
                Assert.Equal(2, contexts.Length);
                string? lead = contexts[item.Profile == "tfng-contradiction" ? 0 : 1].GetProperty("id").GetString();
                ids = item.Profile == "tfng-missing"
                    ? [lead, SelectId(span => span.GetProperty("kind").GetString() == "WorkedSolution" &&
                        item.Evidence!.All(expected => span.GetProperty("text").GetString()!.Contains(expected.Quote, StringComparison.Ordinal)))]
                    : [lead];
            }
            else
            {
                ids = (development ? item?.Id : null) switch
                {
                    "D02" => [.. item!.Evidence!.Select(expected => SelectId(span => span.GetProperty("text").GetString() == expected.Quote))],
                    "D04" => [SelectId(span => span.GetProperty("text").GetString()!.Contains("twenty-four unfamiliar words", StringComparison.Ordinal))],
                    _ => Calls % 2 == 0 ? [] : [spans[0].GetProperty("id").GetString()],
                };
            }
            string output = JsonSerializer.Serialize(new
            {
                status = ids.Length == 0 ? "noAnswer" : "answered",
                segments = ids,
            });
            return new(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new
                {
                    choices = new[] { new { finish_reason = "stop", message = new { role = "assistant", content = output } } },
                    usage = new { total_tokens = 42 },
                }), Encoding.UTF8, "application/json"),
            };

            string? SelectId(Predicate<JsonElement> match) => Assert.Single(spans, match).GetProperty("id").GetString();
        }
    }
}
