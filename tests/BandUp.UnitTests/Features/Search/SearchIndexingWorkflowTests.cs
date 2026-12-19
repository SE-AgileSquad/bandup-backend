using BandUp.Application.Features.Search;
using NSubstitute;

namespace BandUp.UnitTests.Features.Search;

public sealed class SearchIndexingWorkflowTests
{
    private readonly ISearchSourceReader sources = Substitute.For<ISearchSourceReader>();
    private readonly ISearchIndexStore store = Substitute.For<ISearchIndexStore>();
    private readonly ISearchProcessingAuthority authority = Substitute.For<ISearchProcessingAuthority>();
    private readonly ISearchChunker chunker = Substitute.For<ISearchChunker>();
    private readonly ISearchIndexEncoder encoder = Substitute.For<ISearchIndexEncoder>();
    private readonly SearchSourceKey key = new(SearchSourceKind.Lesson, Guid.NewGuid());
    private readonly ActiveSearchVersion active = new(Guid.NewGuid(), new("model", "revision", "encoder", "chunker"));

    [Fact]
    public async Task RespectsAggregateAndItemBudgetsAndAssociatesVectorsPositionally()
    {
        var workflow = SetUp();
        var calls = new List<string[]>();
        encoder.EmbedBatchAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            string[] texts = call.Arg<IReadOnlyList<string>>().ToArray();
            calls.Add(texts);
            return Task.FromResult(texts.Select(text => new[] { (float)text[0] }).ToArray());
        });

        Assert.Equal(SearchIndexingOutcome.Indexed, await workflow.ReconcileAsync(key, 2, default));
        Assert.Equal(new[] { "ab cd ef", "gh ij kl", "mn op qr", "st" }, calls.Select(batch => string.Join(' ', batch)));
        await store.Received(1).ReplaceAsync(Arg.Is<SearchSourceSnapshot>(source => source.Key == key), active,
            Arg.Is<IReadOnlyList<EmbeddedSearchChunk>>(items =>
                items.All(item => item.Vector.ToArray()[0] == item.Chunk.Text[0])), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task WholeSourceBudgetRejectsBeforeEmbeddingOrReplacing()
    {
        var workflow = SetUp();
        sources.ReadAsync(key, Arg.Any<CancellationToken>()).Returns(new SearchSourceSnapshot(key, null,
            [new(SearchCitationField.Body, new string('x', SearchIndexBudget.SourceCharacters + 1))]));
        var error = await Assert.ThrowsAsync<SearchIndexBudgetExceededException>(() => workflow.ReconcileAsync(key, 1, default));
        Assert.Equal(nameof(SearchIndexBudget.SourceCharacters), error.Limit);
        await encoder.DidNotReceiveWithAnyArgs().EmbedBatchAsync(default!, default);
        await store.DidNotReceiveWithAnyArgs().ReplaceAsync(default!, default!, default!, default);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WholeChunkBudgetRejectsBeforeTheFirstBatch(bool exceedCount)
    {
        var workflow = SetUp();
        string text = new('x', exceedCount ? 1 : 4096);
        int count = exceedCount ? SearchIndexBudget.Chunks + 1 : SearchIndexBudget.ChunkCharacters / text.Length + 1;
        chunker.Chunk(Arg.Any<SearchSourceSnapshot>(), Arg.Any<CancellationToken>()).Returns(
            Enumerable.Range(0, count).Select(i =>
                new SearchChunk(key, i, text, 3, new(SearchCitationField.Body, null, 0, text.Length))).ToArray());
        var error = await Assert.ThrowsAsync<SearchIndexBudgetExceededException>(() => workflow.ReconcileAsync(key, 1, default));
        Assert.Equal(exceedCount ? nameof(SearchIndexBudget.Chunks) : nameof(SearchIndexBudget.ChunkCharacters), error.Limit);
        await encoder.DidNotReceiveWithAnyArgs().EmbedBatchAsync(default!, default);
        await store.DidNotReceiveWithAnyArgs().ReplaceAsync(default!, default!, default!, default);
    }

    [Fact]
    public async Task WrongEncoderResultCountNeverReachesReplacement()
    {
        var workflow = SetUp();
        encoder.EmbedBatchAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Array.Empty<float[]>()));
        await Assert.ThrowsAsync<InvalidDataException>(() => workflow.ReconcileAsync(key, 2, default));
        await store.DidNotReceiveWithAnyArgs().ReplaceAsync(default!, default!, default!, default);
    }

    [Fact]
    public async Task ObsoleteAndCancelledWorkDoesNotInvokeTheEncoder()
    {
        var workflow = SetUp();
        encoder.Version.Returns(active.Version with { ChunkerVersion = "different" });
        Assert.Equal(SearchIndexingOutcome.Obsolete, await workflow.ReconcileAsync(key, 2, default));
        await encoder.DidNotReceiveWithAnyArgs().EmbedBatchAsync(default!, default);
        encoder.Version.Returns(active.Version);
        await Assert.ThrowsAsync<OperationCanceledException>(() => workflow.ReconcileAsync(key, 2, new CancellationToken(true)));
        await encoder.DidNotReceiveWithAnyArgs().EmbedBatchAsync(default!, default);
    }

    private SearchIndexingWorkflow SetUp()
    {
        var source = new SearchSourceSnapshot(key, null, [new(SearchCitationField.Body, "ab cd ef gh ij kl mn op qr st")]);
        var chunks = source.Sections[0].Text.Split(' ').Select((text, i) => new SearchChunk(key, i,
            text, 3, new(SearchCitationField.Body, null, i * 3, 2))).ToArray();
        sources.ReadAsync(key, Arg.Any<CancellationToken>()).Returns(source);
        authority.ReadAsync(Arg.Any<CancellationToken>()).Returns(active);
        chunker.Version.Returns(active.Version);
        encoder.Version.Returns(active.Version);
        chunker.Chunk(source, Arg.Any<CancellationToken>()).Returns(chunks);
        encoder.MaxTokens.Returns(4);
        encoder.MaxBatchItems.Returns(4);
        encoder.MaxTextCharacters.Returns(3);
        encoder.MaxBatchCharacters.Returns(7);
        encoder.Dimensions.Returns(1);
        store.GetStateAsync(key, Arg.Any<CancellationToken>()).Returns(SearchIndexState.Missing);
        store.ReplaceAsync(source, active, Arg.Any<IReadOnlyList<EmbeddedSearchChunk>>(), Arg.Any<CancellationToken>())
            .Returns(SearchReplacementResult.Replaced);
        return new(sources, store, authority, chunker, encoder);
    }
}
