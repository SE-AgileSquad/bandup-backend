using BandUp.Application.Features.Search;
using BandUp.Infrastructure.AI.Retrieval;
using Microsoft.Extensions.Options;

namespace BandUp.UnitTests.Features.Search;

public sealed class SearchChunkerTests
{
    [Fact]
    public void StopsAtTheSourceChunkLimitBeforeTokenizingAnotherParagraph()
    {
        string body = string.Join("\n\n", Enumerable.Repeat("read.", SearchIndexBudget.Chunks));
        var chunker = new SearchChunker(4096, (text, limit, ct) =>
        {
            Assert.DoesNotContain("overflow", text);
            return Count(text, limit, ct);
        });
        Assert.Equal(SearchIndexBudget.Chunks, chunker.Chunk(Lesson(new SearchSourceSection(SearchCitationField.Body, body))).Count);
        var oversized = Lesson(new SearchSourceSection(SearchCitationField.Body, body + "\n\noverflow"));
        var error = Assert.Throws<SearchIndexBudgetExceededException>(() => chunker.Chunk(oversized));
        Assert.Equal(nameof(SearchIndexBudget.Chunks), error.Limit);
    }

    [Fact]
    public void PrefersSentenceBoundariesAndOverlapsLongParagraphsWithinTheSameField()
    {
        string sentence = string.Concat(Enumerable.Repeat("read ", 23)) + "end.";
        string paragraph = string.Join(' ', Enumerable.Repeat(sentence, 30));
        var source = Lesson(new SearchSourceSection(SearchCitationField.Body, paragraph + "\r\n\r\n# Second section\nread."));
        var chunker = CreateChunker();
        var chunks = chunker.Chunk(source);

        Assert.Equal(chunks.ToArray(), chunker.Chunk(source).ToArray());
        Assert.True(chunks.Count > 3);
        Assert.All(chunks.Take(chunks.Count - 1), chunk => Assert.EndsWith(".", chunk.Text));
        Assert.Equal("# Second section\nread.", chunks[^1].Text);
        int firstEnd = chunks[0].Citation.Start + chunks[0].Citation.Length;
        int overlapStart = chunks[1].Citation.Start;
        Assert.InRange(overlapStart, 1, firstEnd - 1);
        Assert.NotNull(Count(paragraph[overlapStart..firstEnd], 22, default));
        AssertCoverage(source, chunks, 4096);
    }

    [Fact]
    public void SplitsOversizedUnicodeWithoutLosingTextOrCrossingExampleBoundaries()
    {
        var example = Guid.CreateVersion7();
        var next = Guid.CreateVersion7();
        var source = Lesson(new(SearchCitationField.Title, "\t\u00a0"),
            new(SearchCitationField.Body, string.Concat(Enumerable.Repeat("🧪é", 850))),
            new(SearchCitationField.Example, "cat\u0378dog\u2028read", example, 1, 7),
            new(SearchCitationField.Example, "read\r\nend", next, 2, 4));
        var chunks = CreateChunker(127).Chunk(source);

        AssertCoverage(source, chunks, 127);
        Assert.DoesNotContain(chunks, chunk => chunk.Citation.Field == SearchCitationField.Title);
        Assert.Equal(example, chunks[^2].Citation.ExampleId);
        Assert.Equal(next, chunks[^1].Citation.ExampleId);
        Assert.All(chunks, chunk =>
        {
            Assert.False(char.IsLowSurrogate(chunk.Text[0]));
            Assert.False(char.IsHighSurrogate(chunk.Text[^1]));
        });
        Assert.Empty(CreateChunker().Chunk(Lesson(new SearchSourceSection(SearchCitationField.Body, " \t\r\n\u2007"))));
        Assert.Throws<OperationCanceledException>(() => CreateChunker().Chunk(source, new CancellationToken(true)));
    }

    [Fact]
    public void FingerprintsIncludeFieldsRevisionAndExampleCitationMetadata()
    {
        var section = new SearchSourceSection(SearchCitationField.Example, "aa\nbb\ncc", Guid.CreateVersion7(), 1, 2);
        var key = new SearchSourceKey(SearchSourceKind.Lesson, Guid.CreateVersion7());
        SearchSourceSection[] sections = [new(SearchCitationField.Title, "Title"), section];
        var source = new SearchSourceSnapshot(key, null, sections);
        Assert.Equal(64, source.ContentFingerprint.Length);
        Assert.Equal(source.ContentFingerprint, new SearchSourceSnapshot(key, null, sections).ContentFingerprint);
        Assert.NotEqual(source.ContentFingerprint, new SearchSourceSnapshot(key, 1, sections).ContentFingerprint);
        foreach (var changed in new[]
        {
            section with { Text = "changed" },
            section with { ExampleOrder = 2 },
            section with { ExampleId = Guid.CreateVersion7() },
            section with { ExampleEvidenceLength = 5 }
        })
        {
            Assert.NotEqual(source.ContentFingerprint, new SearchSourceSnapshot(key, null, [sections[0], changed]).ContentFingerprint);
        }
    }

    [Fact(SkipUnless = nameof(LocalOnnxParityTests.ModelDirectoryConfigured), SkipType = typeof(LocalOnnxParityTests),
        Skip = "Set BANDUP_ONNX_TEST_MODELS to opt in.")]
    public void PinnedTokenizersFitTheDocumentAndRerankerPairBudgets()
    {
        string root = Environment.GetEnvironmentVariable("BANDUP_ONNX_TEST_MODELS")!;
        var chunker = new SearchChunker(Options.Create(new EmbeddingOptions
        {
            Enabled = true,
            ArtifactPath = Path.Combine(root, "minilm")
        }), Options.Create(new RerankingOptions()));
        var reranker = MiniLmTokenizer.FromVerifiedJson(
            ModelBundle.LoadPinnedTokenizer(Path.Combine(root, "reranker"), ModelSpec.MiniLmReranker));
        string query = string.Concat(Enumerable.Repeat("reading ", 218)).TrimEnd();
        var chunks = chunker.Chunk(Lesson(new SearchSourceSection(SearchCitationField.Body,
            string.Concat(Enumerable.Repeat("Zoë reads quietly. cat\u0378dog sees a 🧪! ", 250)))));

        Assert.True(chunks.Count > 2);
        Assert.All(chunks, chunk =>
        {
            int paired = reranker.Encode([new(query, chunk.Text)], 0, 1, 512).Columns;
            Assert.Equal(219 + chunk.TokenCount, paired);
            Assert.InRange(paired, 1, 439);
        });
    }

    private static SearchSourceSnapshot Lesson(params SearchSourceSection[] sections) =>
        new(new(SearchSourceKind.Lesson, Guid.CreateVersion7()), null, sections);

    private static SearchChunker CreateChunker(int maxCharacters = 4096) => new(maxCharacters, Count);

    private static readonly MiniLmTokenizer Tokenizer = new(new Dictionary<string, int>
    {
        ["read"] = 110, ["end"] = 111, ["."] = 112, ["#"] = 113
    });

    private static int? Count(string text, int limit, CancellationToken token)
    {
        try
        {
            return Tokenizer.Encode([new(text)], 0, 1, limit, token).Columns;
        }
        catch (InferenceInputLimitException exception) when (exception.Kind == InferenceInputLimit.Tokens)
        {
            return null;
        }
    }

    private static void AssertCoverage(SearchSourceSnapshot source, IReadOnlyList<SearchChunk> chunks, int maxCharacters)
    {
        Assert.Equal(Enumerable.Range(0, chunks.Count), chunks.Select(chunk => chunk.Ordinal));
        foreach (var section in source.Sections)
        {
            var covered = new bool[section.Text.Length];
            foreach (var chunk in chunks.Where(chunk =>
                         chunk.Citation.Field == section.Field && chunk.Citation.ExampleId == section.ExampleId))
            {
                Assert.Equal(source.Key, chunk.Source);
                Assert.Equal(chunk.Text, section.Text.Substring(chunk.Citation.Start, chunk.Citation.Length));
                Assert.InRange(chunk.Text.Length, 1, maxCharacters);
                Assert.Equal(chunk.TokenCount, Count(chunk.Text, 220, default));
                Array.Fill(covered, true, chunk.Citation.Start, chunk.Citation.Length);
            }
            Assert.All(Enumerable.Range(0, covered.Length), i => Assert.True(covered[i] || char.IsWhiteSpace(section.Text[i])));
        }
    }
}
