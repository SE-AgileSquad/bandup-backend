using BandUp.Application.Abstractions;
using BandUp.Application.Features.Search;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace BandUp.UnitTests.Features.Search;

public sealed class SearchRetrievalTests
{
    private static readonly SearchIndexVersion Version = new("model", "revision", "encoder", "chunker");

    [Fact]
    public void FusionUsesOneBasedRanksAndIgnoresDuplicatesAndScoreScales()
    {
        var a = Candidate(1);
        var b = Candidate(2);
        var c = Candidate(3);
        var fused = SearchRetrieval.Fuse([new(a, .01), new(a, .1), new(b, .99)], [new(c, 500), new(b, 5)], 60);

        Assert.Equal(new[] { b, a, c }, fused.Select(hit => hit.Candidate));
        Assert.Equal(1d / 62 + 1d / 62, fused[0].FusionScore, 12);
        Assert.Equal(2, fused[0].SemanticRank);
        Assert.Equal(2, fused[0].LexicalRank);
        Assert.Equal(.99, fused[0].CosineDistance);
        Assert.Equal(5d, fused[0].LexicalScore);
        Assert.Null(fused[1].LexicalRank);
        Assert.Null(fused[2].SemanticRank);
        Assert.Empty(SearchRetrieval.Fuse([], [], 60));
    }

    [Theory]
    [InlineData("", 5)]
    [InlineData("  ", 5)]
    [InlineData("zero\0byte", 5)]
    [InlineData("valid", 0)]
    [InlineData("valid", 11)]
    public async Task RejectsInvalidInputBeforeDatabaseOrInference(string query, int topK)
    {
        var setup = Create();
        await Assert.ThrowsAnyAsync<ArgumentException>(() => setup.Service.RetrieveAsync(query, topK));
        Assert.Equal(0, setup.Store.Reads);
        Assert.Equal(0, setup.Encoder.Calls);
    }

    [Fact]
    public async Task RejectsRawOverlengthEvenIfWhitespaceAndPreservesEmbeddingOverload()
    {
        var setup = Create();
        var error = await Assert.ThrowsAsync<InferenceInputLimitException>(() =>
            setup.Service.RetrieveAsync(new string(' ', 1025)));
        Assert.Equal(InferenceInputLimit.TextCharacters, error.Kind);

        setup.Encoder.Failure = new InferenceCapacityExceededException();
        await Assert.ThrowsAsync<InferenceCapacityExceededException>(() => setup.Service.RetrieveAsync("query"));
    }

    [Theory]
    [InlineData(RerankingStatus.Disabled)]
    [InlineData(RerankingStatus.Busy)]
    [InlineData(RerankingStatus.TimedOut)]
    [InlineData(RerankingStatus.InputTooLong)]
    public async Task RecoverableResultsKeepCompleteHybridOrder(RerankingStatus status)
    {
        var setup = Create();
        setup.Reranker.Score = () => new RerankingResult(status, [-99, 99]);
        var response = await setup.Service.RetrieveAsync("original query");

        Assert.Equal(status, response.Reranking);
        Assert.Equal(new[] { Candidate(1), Candidate(2) }, response.Hits.Select(hit => hit.Candidate));
        Assert.All(response.Hits, hit => Assert.Null(hit.RerankerLogit));
        Assert.All(setup.Reranker.Pairs, pair => Assert.Equal("original query", pair.Query));
    }

    [Fact]
    public async Task UnexpectedModelFailureAndCallerCancellationPropagate()
    {
        var setup = Create();
        setup.Reranker.Score = () => throw new InvalidDataException("Test failure.");
        await Assert.ThrowsAsync<InvalidDataException>(() => setup.Service.RetrieveAsync("query"));

        using var cancel = new CancellationTokenSource();
        setup.Reranker.Score = () =>
        {
            cancel.Cancel();
            return new(RerankingStatus.TimedOut, []);
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => setup.Service.RetrieveAsync("query", cancellationToken: cancel.Token));
    }

    private static SearchCandidate Candidate(int id) => new(new Guid(id, 0, 0, new byte[8]), Guid.Empty,
        new(new(SearchSourceKind.Lesson, Guid.Empty), 0, $"Text {id}", 3, new(SearchCitationField.Body, null, 0, 6)),
        null, "fingerprint", Version);

    private static (ISearchRetrieval Service, Store Store, Encoder Encoder, Reranker Reranker) Create()
    {
        var user = Substitute.For<ICurrentUser>();
        user.IsAuthenticated.Returns(true);
        user.UserId.Returns(Guid.NewGuid());
        var store = new Store();
        var encoder = new Encoder();
        var reranker = new Reranker();
        return (new SearchRetrieval(user, new() { Enabled = true }, store, encoder, reranker,
            TimeProvider.System, NullLogger<SearchRetrieval>.Instance), store, encoder, reranker);
    }

    private sealed class Store : ISearchCandidateStore
    {
        public int Reads { get; private set; }

        public Task<SearchReadState> ReadStateAsync(Guid caller, CancellationToken ct)
        {
            Reads++;
            return Task.FromResult(new SearchReadState(SearchRetrievalStatus.Completed, new(Guid.NewGuid(), Version)));
        }

        public Task<SearchCandidates> FindAsync(Guid caller, ActiveSearchVersion active, string query, float[] vector,
            SearchRetrievalOptions options, CancellationToken ct) =>
            Task.FromResult(new SearchCandidates(SearchRetrievalStatus.Completed,
                [new(Candidate(1), .1), new(Candidate(2), .2)], [], 2, 0, 0));

        public Task<SearchValidation> ValidateAsync(Guid caller, ActiveSearchVersion active,
            IReadOnlyList<SearchCandidate> candidates, CancellationToken ct, bool includeLessonBodies = false) =>
            Task.FromResult(new SearchValidation(SearchRetrievalStatus.Completed,
                candidates.Select(candidate => candidate.ChunkId).ToHashSet()));
    }

    private sealed class Encoder : ISearchQueryEncoder
    {
        public SearchIndexVersion Version => SearchRetrievalTests.Version;
        public Exception? Failure { get; set; }
        public int Calls { get; private set; }
        public void Validate(string query, int maxTokens, CancellationToken ct) { }

        public Task<float[]> EmbedAsync(string query, CancellationToken ct)
        {
            Calls++;
            if (Failure is { } failure)
            {
                return Task.FromException<float[]>(failure);
            }

            var vector = new float[384];
            vector[0] = 1;
            return Task.FromResult(vector);
        }
    }

    private sealed class Reranker : ISearchCandidateReranker
    {
        public int CandidateCount => 2;
        public IReadOnlyList<QueryDocumentPair> Pairs { get; private set; } = [];
        public Func<RerankingResult> Score { get; set; } = () => new(RerankingStatus.Disabled, []);

        public Task<RerankingResult> ScoreAsync(IReadOnlyList<QueryDocumentPair> pairs, CancellationToken ct)
        {
            Pairs = pairs;
            return Task.FromResult(Score());
        }
    }
}
