using System.Text.Json;
using System.Text.Json.Serialization;
using BandUp.Api.Endpoints.Assistant;
using BandUp.Application.Features.Assistant;
using BandUp.Application.Features.Search;

namespace BandUp.IntegrationTests;

public sealed class AssistantContractTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    [Fact]
    public void AnsweredResponseResolvesSingleIdsAcrossSources()
    {
        const string LessonQuote = "It grew.\r\nIt got bigger.";
        var lesson = Candidate(SearchSourceKind.Lesson, null, SearchCitationField.Example, Guid.NewGuid(), LessonQuote);
        var passage = Candidate(SearchSourceKind.ReadingPassage, 3, SearchCitationField.Body, null, "Growth slowed.");
        var evidence = new Dictionary<string, SearchCandidate>(StringComparer.Ordinal)
        {
            ["e1"] = lesson,
            ["e2"] = passage,
        };
        Assert.True(AssistantModelResponse.TryResolve(Draft("s1", "s2"), AssistantEvidenceSpans.Create(evidence, new Dictionary<Guid, string>()),
            out var answer, out _));
        using var wire = JsonDocument.Parse(JsonSerializer.Serialize(AssistantAskResponse.From(answer), Web));
        var response = wire.RootElement;
        Assert.Equal("answered", response.GetProperty("status").GetString());
        Assert.Equal(LessonQuote + "\n\nGrowth slowed.", response.GetProperty("answer").GetString());
        var citations = response.GetProperty("citations");
        Assert.Equal(2, citations.GetArrayLength());
        Assert.Equal("lesson", citations[0].GetProperty("sourceKind").GetString());
        Assert.Equal("example", citations[0].GetProperty("field").GetString());
        Assert.Equal(lesson.Chunk.Source.Id, citations[0].GetProperty("sourceId").GetGuid());
        Assert.Equal(JsonValueKind.Null, citations[0].GetProperty("sourceRevision").ValueKind);
        Assert.Equal(lesson.Chunk.Citation.ExampleId, citations[0].GetProperty("exampleId").GetGuid());
        Assert.Equal(lesson.Chunk.Citation.Start, citations[0].GetProperty("start").GetInt32());
        Assert.Equal(LessonQuote.Length, citations[0].GetProperty("length").GetInt32());
        Assert.Equal(LessonQuote, citations[0].GetProperty("excerpt").GetString());
        Assert.Equal("readingPassage", citations[1].GetProperty("sourceKind").GetString());
        Assert.Equal(3, citations[1].GetProperty("sourceRevision").GetInt32());
        Assert.Equal(JsonValueKind.Null, citations[1].GetProperty("exampleId").ValueKind);
    }

    [Fact]
    public void AbstentionUsesServerMessageAndEmptyCitations()
    {
        Assert.True(AssistantModelResponse.TryResolve("""{"status":"noAnswer","segments":[]}""",
            new Dictionary<string, AssistantEvidenceSpan>(), out var answer, out _));
        var result = AssistantAskResponse.From(answer);
        Assert.Equal("noAnswer", result.Status);
        Assert.Equal("I don't have an answer.", result.Answer);
        Assert.Empty(result.Citations);
    }

    [Theory]
    [InlineData("""{"status":"answered","segments":[]}""")]
    [InlineData("""{"status":"noAnswer"}""")]
    [InlineData("""{"status":"noAnswer","segments":["s1"]}""")]
    [InlineData("""{"status":"noAnswer","segments":[],"url":"https://example.test"}""")]
    [InlineData("""{"status":"answered","segments":["other"]}""")]
    [InlineData("""{"status":"answered","segments":["s1"],"text":"Unapproved teaching text."}""")]
    [InlineData("""{"status":"answered","segments":["s1"],"sourceId":"spoofed"}""")]
    [InlineData("""{"status":"answered","segments":[{"startId":"s1","endId":"s2"}]}""")]
    [InlineData("""{"status":"answered","segments":["   "]}""")]
    [InlineData("""{"status":"answered","segments":[null]}""")]
    [InlineData("""{"status":"answered","segments":null}""")]
    [InlineData("""{"status":"noAnswer","status":"answered","segments":[]}""")]
    [InlineData("""{"status":"NoAnswer","segments":[]}""")]
    [InlineData("{")]
    public void RejectsInvalidAndUnresolvableOutputs(string json)
    {
        Assert.False(AssistantModelResponse.TryResolve(json, Evidence(), out var answer, out _));
        Assert.Null(answer);
    }

    [Fact]
    public void EnforcesResponseBoundsOnTheServer()
    {
        var evidence = Evidence(new string('a', 401));
        Assert.True(AssistantModelResponse.TryResolve(Draft("s1"), evidence, out var answer, out _));
        Assert.Equal(400, answer.Answer.Length);
        Assert.Single(answer.Citations);
        AssertRejected(Draft("s1", "s2", "s3", "s4", "s5"), evidence, "SegmentCount");
        AssertRejected(new string(' ', 16 * 1024) + Draft("s1"), evidence, "DraftLength");
        var oversized = new Dictionary<string, AssistantEvidenceSpan> { ["s1"] = evidence["s1"] with { Length = 401 } };
        AssertRejected(Draft("s1"), oversized, "SegmentLength");
    }

    [Theory]
    [InlineData("""{"status":"noAnswer","segments":null}""", "Schema")]
    [InlineData("""{"status":"answered","segments":[null]}""", "InvalidSpanId")]
    [InlineData("""{"status":"answered","segments":[" S1 "]}""", "UnknownSpanId")]
    [InlineData("""{"status":"answered","segments":["s1-s2"]}""", "UnknownSpanId")]
    [InlineData("""{"status":"answered","segments":["s1","s1"]}""", "DuplicateSpanId")]
    public void SeparatesDraftRejectionReasons(string json, string expected) =>
        AssertRejected(json, Evidence("First.\nSecond."), expected);

    [Fact]
    public void SpanIdChoosesTheExactOccurrenceOfRepeatedText()
    {
        const string draft = """{"status":"answered","segments":["s2"]}""";
        Assert.True(AssistantModelResponse.TryResolve(draft, Evidence("First.\nFirst."), out var answer, out var rejection));
        Assert.Null(rejection);
        Assert.Equal("First.", answer.Answer);
        Assert.Equal(12, Assert.Single(answer.Citations).Location.Start);
    }

    [Fact]
    public void LongUnitsPreserveUnicodeScalarsAndLaterText()
    {
        string prefix = new('x', 399);
        var spans = Evidence(prefix + "😀 tail.");
        Assert.Equal(prefix, spans["s1"].Text);
        Assert.Equal("😀 tail.", spans["s2"].Text);
    }

    [Fact]
    public void WorkedSolutionAndLeadRenderOriginalLocatorsAndNeverExposeAnOptionId()
    {
        const string Body = """
            Self-check: The centre opened early. The report did not state the cost.
            A. The centre opened late. B. Costs fell.
            Answers: A False (it opened early); B Not Given (no cost was stated).
            """;
        var spans = LessonEvidence(Body, 0, Body.Length);
        var lead = Assert.Single(spans, span => span.Value.Text == "The report did not state the cost.");
        var solution = Assert.Single(spans, span => span.Value.Kind == AssistantEvidenceKind.WorkedSolution);
        Assert.DoesNotContain(spans, span => span.Value.Text == "B. Costs fell.");
        Assert.True(AssistantModelResponse.TryResolve(Draft(lead.Key), spans, out var answer, out _));
        Assert.Equal(lead.Value.Text + "\n\n" + Body, answer.Answer);
        Assert.Equal(Body.IndexOf(lead.Value.Text, StringComparison.Ordinal), answer.Citations[0].Location.Start);
        Assert.Equal(0, answer.Citations[1].Location.Start);
        Assert.Equal(Body.Length, answer.Citations[1].Location.Length);
        Assert.True(AssistantModelResponse.TryResolve(Draft(solution.Key), spans, out var solutionOnly, out _));
        Assert.Equal(Body, solutionOnly.Answer);
        Assert.Equal(answer.Citations[1], Assert.Single(solutionOnly.Citations));

        // Distinct selections can refer to an attached solution. It only renders once.
        Assert.True(AssistantModelResponse.TryResolve(Draft(lead.Key, solution.Key), spans, out var explicitSolution, out _));
        Assert.Equal(answer.Answer, explicitSolution.Answer);
        Assert.Equal(answer.Citations, explicitSolution.Citations);
    }

    [Theory]
    [InlineData("Costs fell.", "Costs fell.")]
    [InlineData("Answers:", "B Not Given (no cost was stated).")]
    public void PartialCanonicalExerciseCannotBecomeStandaloneEvidence(string startText, string endText)
    {
        const string Body = """
            Self-check: The centre opened early. The report did not state the cost.
            A. The centre opened late. B. Costs fell.
            Answers: A False (it opened early); B Not Given (no cost was stated).
            """;
        int start = Body.IndexOf(startText, StringComparison.Ordinal);
        int end = Body.IndexOf(endText, StringComparison.Ordinal) + endText.Length;
        Assert.Empty(LessonEvidence(Body, start, end));
    }

    [Theory]
    [InlineData("Self-check: The centre opened early.\nA. It opened late. B. Costs fell.\nAnswers: A False (it opened early).")]
    [InlineData("A. Costs fell. B. Costs rose.")]
    [InlineData("Answers: A False (it opened early).")]
    public void ExercisesWithMissingContextOrJudgmentAreUnselectable(string body) =>
        Assert.Empty(LessonEvidence(body, 0, body.Length));

    [Fact]
    public void TwoValidSelectionsDoNotBridgeAnUnselectableExercise()
    {
        const string Body = "Read the source first.\n\nA. Costs fell. B. Costs rose.\n\nCheck qualifications.";
        var spans = LessonEvidence(Body, 0, Body.Length);
        Assert.Equal(2, spans.Count);
        Assert.True(AssistantModelResponse.TryResolve(Draft(spans.Keys.ToArray()), spans, out var answer, out _));
        Assert.Equal("Read the source first.\n\nCheck qualifications.", answer.Answer);
    }

    private static string Draft(params string[] ids) =>
        JsonSerializer.Serialize(new { status = "answered", segments = ids });

    private static IReadOnlyDictionary<string, AssistantEvidenceSpan> LessonEvidence(string body, int start, int end)
    {
        var candidate = Candidate(SearchSourceKind.Lesson, null, SearchCitationField.Body, null, body[start..end]);
        var located = candidate with { Chunk = candidate.Chunk with { Citation = candidate.Chunk.Citation with { Start = start } } };
        return AssistantEvidenceSpans.Create(new Dictionary<string, SearchCandidate> { ["e1"] = located },
            new Dictionary<Guid, string> { [candidate.Chunk.Source.Id] = body });
    }

    private static void AssertRejected(string json, IReadOnlyDictionary<string, AssistantEvidenceSpan> evidence, string expected)
    {
        Assert.False(AssistantModelResponse.TryResolve(json, evidence, out var answer, out var rejection));
        Assert.Null(answer);
        Assert.Equal(expected, rejection?.ToString());
    }

    [Fact]
    public void RequestAcceptsOnlyAQuestion()
    {
        Assert.Equal("Which phrase is equivalent?",
            JsonSerializer.Deserialize<AssistantAskRequest>("""{"question":"Which phrase is equivalent?"}""", Web)!.Question);
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<AssistantAskRequest>(
            """{"question":"Who am I?","userId":"someone-else"}""", Web));
    }

    private static IReadOnlyDictionary<string, AssistantEvidenceSpan> Evidence(string text = "Approved teaching text.") =>
        AssistantEvidenceSpans.Create(new Dictionary<string, SearchCandidate>(StringComparer.Ordinal)
    {
        ["e1"] = Candidate(SearchSourceKind.ReadingPassage, 1, SearchCitationField.Body, null, text),
        ["e2"] = Candidate(SearchSourceKind.ReadingPassage, 1, SearchCitationField.Body, null, "Another chunk."),
    }, new Dictionary<Guid, string>());

    private static SearchCandidate Candidate(SearchSourceKind kind, int? revision, SearchCitationField field,
        Guid? exampleId, string excerpt) => new(Guid.NewGuid(), Guid.NewGuid(),
        new(new(kind, Guid.NewGuid()), 0, excerpt, 10, new(field, exampleId, 5, excerpt.Length)),
        revision, "synthetic-fingerprint", new("model", "revision", "encoder", "chunker"));
}
