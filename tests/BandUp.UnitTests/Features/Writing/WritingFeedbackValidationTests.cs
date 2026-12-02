using BandUp.Application.Features.Writing.Evaluation;
using BandUp.Domain.Writing;

namespace BandUp.UnitTests.Features.Writing;

public sealed class WritingFeedbackValidationTests
{
    private const string Essay = "The cafe\u0301 serves tea.";

    [Fact]
    public void ValidFeedbackUsesBackendBandAndAcceptsExactUnicodeEvidence()
    {
        var id = Guid.NewGuid();
        Assert.True(WritingFeedbackValidator.TryValidate(id, Essay,
            Feedback(Criterion("6.50e0", """ ,"evidence":[{"excerpt":"cafe\u0301","observation":"Specific detail"}] """)),
            out var feedback));
        Assert.NotNull(feedback);
        Assert.Equal(id, feedback.Id);
        Assert.Equal(6.5m, feedback.Tr.Score);
        Assert.Equal(6m, feedback.EstimatedOverallBand);
        Assert.Equal(WritingFeedback.Version, feedback.SchemaVersion);
        Assert.Equal("cafe\u0301", Assert.Single(feedback.Tr.Evidence!).Excerpt);
    }

    [Theory]
    [InlineData("-0.5")]
    [InlineData("9.5")]
    [InlineData("6.25")]
    [InlineData("6.500000000000000000000000000000000001")]
    [InlineData("\"6.5\"")]
    [InlineData("null")]
    public void RejectsInvalidScores(string score) =>
        Assert.False(WritingFeedbackValidator.TryValidate(Guid.NewGuid(), Essay, Feedback(Criterion(score)), out _));

    [Theory]
    [InlineData(",\"evidence\":null")]
    [InlineData(",\"evidence\":[]")]
    [InlineData(",\"evidence\":[{\"excerpt\":\"caf\\u00e9\",\"observation\":\"Not ordinally identical\"}]")]
    [InlineData(",\"evidence\":[{\"excerpt\":\"fabricated\",\"observation\":\"Missing quote\"}]")]
    [InlineData(",\"score\":6")]
    [InlineData(",\"overallBand\":9")]
    public void RejectsInvalidEvidenceDuplicateAndUnknownFields(string extra) =>
        Assert.False(WritingFeedbackValidator.TryValidate(Guid.NewGuid(), Essay, Feedback(Criterion("6", extra)), out _));

    [Fact]
    public void RejectsMissingFieldsMalformedJsonAndInvalidTextOrListLengths()
    {
        var json = Feedback(Criterion());
        string[] invalid =
        [
            json[..^1], json + " {}", "```json\n" + json + "\n```",
            json.Replace("\"summary\":\"Summary\",", "", StringComparison.Ordinal),
            json.Replace("\"Summary\"", "null", StringComparison.Ordinal),
            json.Replace("\"Summary\"", "\" \"", StringComparison.Ordinal),
            json.Replace("Summary", new string('x', 1001), StringComparison.Ordinal),
            json.Replace("[\"Add an example.\"]", "[]", StringComparison.Ordinal),
            json.Replace("[]", """ ["1","2","3","4","5","6"] """, StringComparison.Ordinal),
            json.Replace("[]", "[null]", StringComparison.Ordinal)
        ];
        foreach (var value in invalid)
        {
            Assert.False(WritingFeedbackValidator.TryValidate(Guid.NewGuid(), Essay, value, out _));
        }
    }

    private static string Criterion(string score = "6", string extra = "") => $$"""
        {"score":{{score}},"explanation":"Specific explanation","strengths":[],"areasForImprovement":[],
        "recommendations":["Add an example."]{{extra}} }
        """;

    private static string Feedback(string tr) => $$$"""
        {"summary":"Summary","criteria":{"tr":{{{tr}}},"cc":{{{Criterion()}}},"lr":{{{Criterion()}}},"gra":{{{Criterion()}}}}}
        """;
}
