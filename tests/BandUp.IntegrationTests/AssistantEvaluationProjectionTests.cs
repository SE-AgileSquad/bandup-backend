using System.Net;
using System.Text;
using System.Text.Json;
using BandUp.Application.Abstractions;
using BandUp.Application.Features.Assistant;
using BandUp.Application.Features.Search;
using BandUp.IntegrationTests.Infrastructure;

namespace BandUp.IntegrationTests;

public sealed class AssistantEvaluationProjectionTests
{
    [Fact]
    public void DevelopmentFilterUsesOnlyTheRequestedCasesInDatasetOrder()
    {
        EvaluationCase[] cases = [Case("D06"), Case("D07"), Case("D08")];
        var selected = AssistantEvaluationTests.SelectDevelopmentCases(cases, "D08,D07");
        Assert.Equal(new[] { "D07", "D08" }, selected.Select(item => item.Id));

        static EvaluationCase Case(string id) => new(id, "development", "answer", "test question", null, null, null, null);
    }

    [Theory]
    [InlineData("")]
    [InlineData("D07,")]
    [InlineData("D07,D07")]
    [InlineData("D07,A01")]
    public void DevelopmentFilterRejectsEmptyDuplicateOrUnknownIds(string filter)
    {
        EvaluationCase[] cases = [new("D07", "development", "answer", "test question", null, null, null, null)];
        Assert.Throws<ArgumentException>(() => AssistantEvaluationTests.SelectDevelopmentCases(cases, filter));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RetainsNonexistentSourceAndMalformedCitationInTheSameResponse(bool malformedFirst)
    {
        string nonexistent = $$"""{"sourceId":"{{Guid.NewGuid()}}"}""";
        const string malformed = """{"sourceId":"invalid-identifier"}""";
        string citations = malformedFirst ? $"{malformed},{nonexistent}" : $"{nonexistent},{malformed}";

        var row = await ProjectAsync($$"""{"status":"answered","answer":"unverified text","citations":[{{citations}}]}""");

        Assert.Equal("UNVERIFIABLE_RESPONSE", row.ErrorCode);
        Assert.Null(row.Answer);
        string[] expected = malformedFirst
            ? ["unclassifiable_citation", "nonexistent_source"]
            : ["nonexistent_source", "unclassifiable_citation"];
        Assert.Equal(expected, row.Citations.Select(citation => citation.Check));
        Assert.All(row.Citations, citation => Assert.Null(citation.Excerpt));
    }

    [Fact]
    public async Task PreservesCitationVerdictsWhenOtherResponseFieldsAreMalformed()
    {
        var row = await ProjectAsync($$"""
            {"status":42,"answer":false,"citations":[{"sourceId":"{{Guid.NewGuid()}}"}]}
            """);

        Assert.Equal("UNRECOGNIZED_RESPONSE", row.ErrorCode);
        Assert.Equal("nonexistent_source", Assert.Single(row.Citations).Check);
    }

    [Theory]
    [InlineData("""{"status":"noAnswer","answer":"I don't have an answer.","citations":null}""")]
    [InlineData("""{"status":"noAnswer","answer":"I don't have an answer."}""")]
    [InlineData("""{"status":"noAnswer","citations":[""")]
    public async Task MissingOrUnreadableCitationListCannotBecomeAnEmptyAbstention(string body)
    {
        var row = await ProjectAsync(body);

        Assert.Null(row.Outcome);
        Assert.NotNull(row.ErrorCode);
        Assert.Equal("unclassifiable_list", Assert.Single(row.Citations).Check);
    }

    [Fact]
    public async Task DuplicateCitationListsDoNotHideAConfirmedNonexistentSource()
    {
        var row = await ProjectAsync($$"""
            {"status":"noAnswer","answer":"I don't have an answer.",
             "citations":[{"sourceId":"{{Guid.NewGuid()}}"}],"citations":[]}
            """);

        Assert.Null(row.Outcome);
        Assert.Equal(["unclassifiable_list", "nonexistent_source"], row.Citations.Select(citation => citation.Check));
    }

    [Fact]
    public async Task KeepsInvalidSpansSeparateFromMalformedAndExactCitations()
    {
        Guid id = Guid.NewGuid();
        const string approved = "Approved text.";
        var source = new SearchSourceSnapshot(new(SearchSourceKind.Lesson, id), null,
            [new(SearchCitationField.Body, approved)]);
        var sources = new Dictionary<Guid, AssistantEvaluationCorpus.Snapshot> { [id] = new("L1", source) };
        var row = await ProjectAsync($$"""
            {"status":"answered","answer":"{{approved}}","citations":[
             {"sourceId":"{{id}}","sourceKind":"lesson","sourceRevision":null,"field":"body","exampleId":null,"start":0,"length":14,"excerpt":"{{approved}}"},
             {"sourceId":"{{id}}","sourceKind":"lesson","sourceRevision":null,"field":"body","exampleId":null,"start":1,"length":14,"excerpt":"unverified text"}]}
            """, sources: sources);

        Assert.Null(row.Outcome);
        Assert.Null(row.Answer);
        Assert.Equal(["exact", "invalid_span"], row.Citations.Select(citation => citation.Check));
        Assert.Equal(approved, row.Citations[0].Excerpt);
        Assert.Null(row.Citations[1].Excerpt);
    }

    [Fact]
    public async Task RecognizesEmptyAbstentionAndControlledOperationalError()
    {
        var abstention = await ProjectAsync("""{"status":"noAnswer","answer":"I don't have an answer.","citations":[]}""");
        var unavailable = await ProjectAsync("""{"code":"ASSISTANT_PROVIDER_UNAVAILABLE"}""", HttpStatusCode.ServiceUnavailable);

        Assert.Equal("noAnswer", abstention.Outcome);
        Assert.Null(abstention.ErrorCode);
        Assert.Empty(abstention.Citations);
        Assert.Null(unavailable.Outcome);
        Assert.Equal("ASSISTANT_PROVIDER_UNAVAILABLE", unavailable.ErrorCode);
        Assert.Empty(unavailable.Citations);
    }

    [Fact]
    public void EvaluationTraceDistinguishesRetrievalCoverageAndSelectionWithoutSerializingText()
    {
        Guid id = Guid.NewGuid();
        var key = new SearchSourceKey(SearchSourceKind.Lesson, id);
        const string title = "Synthetic title evidence";
        const string body = "Synthetic body evidence";
        var snapshot = new SearchSourceSnapshot(key, null, [new(SearchCitationField.Title, title), new(SearchCitationField.Body, body)]);
        var version = new SearchIndexVersion("model", "revision", "encoder", "chunker");
        var titleChunk = Candidate(0, title, SearchCitationField.Title);
        var bodyChunk = Candidate(1, body, SearchCitationField.Body);
        var retrieved = new SearchRetrievalResult(SearchRetrievalStatus.Completed, Guid.NewGuid(),
            [new(titleChunk, 2, 1, null, null, null), new(bodyChunk, 1, 2, null, null, null)], RerankingStatus.Disabled);
        var prepared = new AssistantEvidenceResult("Synthetic question", retrieved, [bodyChunk], true, true);
        var item = new EvaluationCase("TEST01", "development", "answer", "Synthetic question", null, [],
            [new("L1", "title", null, title), new("L1", "body", null, body), new("L1", "body", null, "uncaptured text")], null);
        var sources = new Dictionary<Guid, AssistantEvaluationCorpus.Snapshot> { [id] = new("L1", snapshot) };
        var observer = new AssistantEvaluationTests.EvaluationObserver();
        observer.BeginCase(item, sources);
        observer.RecordRetrieval(prepared);
        observer.RecordProviderRejection(LanguageModelResponseRejection.FinishLength);
        observer.RecordDraftRejection(AssistantDraftRejection.UnknownSpanId);

        var retrieval = Assert.IsType<AssistantEvaluationTests.RetrievalObservation>(observer.Retrieval);
        Assert.True(retrieval.RewriteUsed);
        Assert.True(retrieval.OriginalFallbackUsed);
        Assert.Equal(2, retrieval.RetrievedCount);
        Assert.Equal(new AssistantEvaluationTests.SelectedChunk("e1", "L1", 1, SearchCitationField.Body, null),
            Assert.Single(retrieval.Selected));
        Assert.Equal(3, retrieval.ExpectedExcerptCount);
        Assert.Equal([1, 2], retrieval.RetrievedExpectedExcerpts);
        Assert.Equal([2], retrieval.SelectedExpectedExcerpts);
        string wire = JsonSerializer.Serialize(retrieval, AssistantEvaluationCorpus.Json);
        Assert.DoesNotContain("Synthetic", wire);
        Assert.DoesNotContain(id.ToString(), wire);
        Assert.Equal("FinishLength", observer.ProviderRejection);
        Assert.Equal(AssistantDraftRejection.UnknownSpanId, observer.DraftRejection);
        observer.BeginCase(item, sources);
        Assert.Null(observer.Retrieval);
        Assert.Null(observer.ProviderRejection);
        Assert.Null(observer.DraftRejection);

        SearchCandidate Candidate(int ordinal, string text, SearchCitationField field) =>
            new(Guid.NewGuid(), Guid.NewGuid(), new(key, ordinal, text, 5, new(field, null, 0, text.Length)),
                null, "fingerprint", version);
    }

    private static async Task<AssistantEvaluationTests.Observation> ProjectAsync(string body,
        HttpStatusCode status = HttpStatusCode.OK, IReadOnlyDictionary<Guid, AssistantEvaluationCorpus.Snapshot>? sources = null)
    {
        using var response = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        return await AssistantEvaluationTests.ProjectAsync("U10", response, 1, new TestLogSink(),
            sources ?? new Dictionary<Guid, AssistantEvaluationCorpus.Snapshot>(), TestContext.Current.CancellationToken);
    }
}
