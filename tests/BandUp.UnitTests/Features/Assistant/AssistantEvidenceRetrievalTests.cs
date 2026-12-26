using BandUp.Application.Common;
using BandUp.Application.Features.Assistant;
using BandUp.Application.Features.Search;

namespace BandUp.UnitTests.Features.Assistant;

public sealed class AssistantEvidenceRetrievalTests
{
    [Theory]
    [InlineData("  Could you tell me why São Paulo is not named in TFNG question 3?  ",
        "why São Paulo is not named in True/False/Not Given question 3?")]
    [InlineData("Please explain T / F / NG without mentioning the final paragraph.",
        "True/False/Not Given without mentioning the final paragraph.")]
    [InlineData("Can you tell me whether \"TFNG\" is printed next to TFNG-3?",
        "whether \"TFNG\" is printed next to TFNG-3?")]
    [InlineData("Would skipping the first line change the answer?", "Would skipping the first line change the answer?")]
    [InlineData("Please explain why ‘TFNG’ differs from “T/F/NG”.",
        "why ‘TFNG’ differs from “T/F/NG”.")]
    [InlineData("Please explain how to read ‘not given’ in 北京.", "how to read ‘not given’ in 北京.")]
    public void RewritesOnlyNarrowFramingAndKnownUnquotedTerms(string question, string expected) =>
        Assert.Equal(expected, AssistantQuestion.Rewrite(question));

    [Theory]
    [InlineData("سؤال من درباره خواندن چیست؟", "UNSUPPORTED_LANGUAGE")]
    [InlineData("IELTS آزمون چیست؟", "UNSUPPORTED_LANGUAGE")]
    [InlineData("如何区分错误和未提及？", "UNSUPPORTED_LANGUAGE")]
    [InlineData("    ", Error.ValidationCode)]
    [InlineData("42?", Error.ValidationCode)]
    [InlineData("Which\0 word?", Error.ValidationCode)]
    public async Task InvalidOrClearlyUnsupportedQuestionsNeverInvokeSearch(string input, string code)
    {
        var search = new SearchProbe(_ => throw new InvalidOperationException("Unexpected retrieval."));
        var result = await new AssistantEvidenceRetrieval(search).PrepareAsync(input, TestContext.Current.CancellationToken);
        Assert.Equal(code, result.Error!.Code);
        Assert.Empty(search.Queries);
    }

    [Fact]
    public void ValidatesOriginalUtf16LimitAndMalformedUnicode()
    {
        Assert.NotNull(AssistantQuestion.Validate(new string('a', 1025)));
        Assert.Null(AssistantQuestion.Validate(new string('a', 1024)));
        Assert.Equal(Error.ValidationCode, AssistantQuestion.Validate("word\uD800")!.Code);
        Assert.Null(AssistantQuestion.Validate("What does 北京 mean in João's example?"));
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("unrelated")]
    [InlineData("unselectable")]
    [InlineData("limit")]
    [InlineData("invalid query")]
    public async Task RetriesExactlyOnceAndKeepsTheOriginalQuestion(string trigger)
    {
        const string Original = "  Could you tell me how TFNG handles negation? ";
        const string Rewritten = "how True/False/Not Given handles negation?";
        var fallback = Candidate("Negation can reverse the meaning of a statement.");
        var replacement = Completed(fallback);
        const string Exercise = "A. Negation reverses the statement. B. Negation preserves it.";
        var search = new SearchProbe(query => query == Original ? replacement : trigger switch
        {
            "empty" => Completed(),
            "unrelated" => Completed(Candidate("Some species migrate seasonally.")),
            "unselectable" => Completed(Candidate(Exercise)),
            "limit" => throw new InferenceInputLimitException(InferenceInputLimit.Tokens, 220, "synthetic limit"),
            _ => throw new ArgumentException("synthetic validation", "query"),
        });

        var result = await new AssistantEvidenceRetrieval(search).PrepareAsync(Original, TestContext.Current.CancellationToken);
        Assert.Equal(new[] { Rewritten, Original }, search.Queries);
        Assert.Equal(Original, result.Value.OriginalQuestion);
        Assert.Equal(fallback, result.Value.Candidates["e1"]);
        var selection = Assert.IsType<SearchEvidenceSelection>(result.Value.Selection);
        Assert.Same(replacement, selection.Retrieval);
        Assert.Equal(fallback, Assert.Single(selection.Candidates));
        var span = Assert.Single(result.Value.Spans);
        Assert.True(AssistantModelResponse.TryResolve("""{"status":"answered","segments":["s1"]}""",
            result.Value.Spans, out var answer, out _));
        Assert.Equal(span.Value.ToCitation(), Assert.Single(answer!.Citations));
        Assert.Equal(fallback.Chunk.Text, answer.Answer);
        Assert.True(result.Value.RewriteUsed);
        Assert.True(result.Value.OriginalFallbackUsed);
    }

    [Fact]
    public async Task NoEvidenceKeepsAnEmptySelectionWithoutRetryingTheSameQuery()
    {
        const string Question = "What does this example teach?";
        var search = new SearchProbe(_ => Completed());
        var result = await new AssistantEvidenceRetrieval(search).PrepareAsync(Question, TestContext.Current.CancellationToken);
        Assert.Equal([Question], search.Queries);
        Assert.Null(result.Value.Selection);
        Assert.Empty(result.Value.Candidates);
        Assert.False(result.Value.RewriteUsed);
        Assert.False(result.Value.OriginalFallbackUsed);
    }

    [Fact]
    public async Task TopicOverlapKeepsCandidatesWithoutClaimingTheyAnswerTheQuestion()
    {
        var evidence = Candidate("Not Given is one possible answer.");
        var search = new SearchProbe(_ => Completed(evidence));
        var result = await new AssistantEvidenceRetrieval(search).PrepareAsync(
            "Can you tell me how TFNG handles Toronto in 2026?", TestContext.Current.CancellationToken);
        Assert.Single(search.Queries);
        Assert.Equal(evidence, result.Value.Candidates["e1"]);
        Assert.True(result.Value.RewriteUsed);
        Assert.False(result.Value.OriginalFallbackUsed);
    }

    [Fact]
    public async Task ReportsInvalidOriginalAfterTheOnlyFallback()
    {
        var search = new SearchProbe(_ => throw new InferenceInputLimitException(InferenceInputLimit.Tokens, 220, "synthetic limit"));
        var result = await new AssistantEvidenceRetrieval(search).PrepareAsync(
            "Can you tell me about TFNG?", TestContext.Current.CancellationToken);
        Assert.Equal(Error.ValidationCode, result.Error!.Code);
        Assert.Equal(2, search.Queries.Count);
    }

    [Theory]
    [InlineData(SearchRetrievalStatus.Disabled, "ASSISTANT_RETRIEVAL_UNAVAILABLE")]
    [InlineData(SearchRetrievalStatus.VersionUnavailable, "ASSISTANT_RETRIEVAL_UNAVAILABLE")]
    [InlineData(SearchRetrievalStatus.Unauthorized, Error.UnauthorizedCode)]
    public async Task OperationalStatusAndAuthorizationDoNotCauseFallback(SearchRetrievalStatus status, string code)
    {
        var search = new SearchProbe(_ => new(status, null, [], null));
        var result = await new AssistantEvidenceRetrieval(search).PrepareAsync(
            "Please explain TFNG.", TestContext.Current.CancellationToken);
        Assert.Equal(code, result.Error!.Code);
        Assert.Single(search.Queries);
    }

    [Fact]
    public async Task CapacityFailureDoesNotCauseFallback()
    {
        var search = new SearchProbe(_ => throw new InferenceCapacityExceededException());
        var result = await new AssistantEvidenceRetrieval(search).PrepareAsync(
            "Please explain TFNG.", TestContext.Current.CancellationToken);
        Assert.Equal("ASSISTANT_RETRIEVAL_UNAVAILABLE", result.Error!.Code);
        Assert.Single(search.Queries);
    }

    [Fact]
    public async Task CancellationPreventsFallbackEvenIfTheFirstRetrievalReturnsEmpty()
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var search = new SearchProbe(_ =>
        {
            cancel.Cancel();
            return Completed();
        });
        var service = new AssistantEvidenceRetrieval(search);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.PrepareAsync("Please explain TFNG.", cancel.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.PrepareAsync("Please explain TFNG.", cancel.Token));
        Assert.Single(search.Queries);
    }

    [Fact]
    public void DropsContainedSpansAndPreservesComplementaryAndDifferentFieldEvidence()
    {
        var segment = Candidate("cdef", start: 2);
        var longer = Candidate("abcdefg", segment.Chunk.Source, start: 0);
        var complement = Candidate("fghi", segment.Chunk.Source, start: 5);
        var example = Candidate("abc", segment.Chunk.Source, field: SearchCitationField.Example, example: Guid.NewGuid());
        var hits = Completed(segment, longer, complement, example, longer).Hits;
        var selected = AssistantEvidenceRetrieval.Select(hits);
        Assert.Equal(new[] { longer, complement, example }, selected);
    }

    [Fact]
    public void CapsEvidenceByFiveInputHitsAndTotalUtf16LengthWithoutTruncating()
    {
        var first = Candidate(new string('x', 4096));
        var second = Candidate(new string('y', 4095));
        var overBudget = Candidate("yz");
        var title = Candidate("title", field: SearchCitationField.Title);
        var last = Candidate("z");
        var hits = Completed(first, second, overBudget, title, last, Candidate("a")).Hits;
        var selected = AssistantEvidenceRetrieval.Select(hits);
        Assert.Equal(new[] { first, second, last }, selected);
        Assert.Equal(AssistantEvidenceRetrieval.MaxEvidenceCharacters, selected.Sum(candidate => candidate.Chunk.Text.Length));
    }

    private static SearchRetrievalResult Completed(params SearchCandidate[] candidates) => new SearchRetrievalResult(
        SearchRetrievalStatus.Completed, Guid.NewGuid(), candidates.Select(candidate =>
            new SearchHit(candidate, 1, 1, 0, null, null)).ToArray(), RerankingStatus.Disabled)
        {
            LessonBodies = candidates.Where(candidate => candidate.Chunk.Citation.Field == SearchCitationField.Body)
                .DistinctBy(candidate => candidate.Chunk.Source.Id)
                .ToDictionary(candidate => candidate.Chunk.Source.Id, candidate => candidate.Chunk.Text),
        };

    private static SearchCandidate Candidate(string text, SearchSourceKey? source = null, int start = 0,
        SearchCitationField field = SearchCitationField.Body, Guid? example = null) =>
        new(Guid.NewGuid(), Guid.NewGuid(), new(source ?? new(SearchSourceKind.Lesson, Guid.NewGuid()), 0,
            text, 20, new(field, example, start, text.Length)), null, "fingerprint", new("model", "revision", "encoder", "chunker"));

    private sealed class SearchProbe(Func<string, SearchRetrievalResult> respond) : ISearchRetrieval
    {
        public List<string> Queries { get; } = [];

        public Task<SearchRetrievalResult> RetrieveAsync(string query, int topK = 5, CancellationToken cancellationToken = default)
        {
            Assert.Equal(5, topK);
            Assert.True(cancellationToken.CanBeCanceled);
            Queries.Add(query);
            return Task.FromResult(respond(query));
        }
    }
}
