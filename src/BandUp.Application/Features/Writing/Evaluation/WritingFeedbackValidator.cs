using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using BandUp.Domain.Common;
using BandUp.Domain.Writing;

namespace BandUp.Application.Features.Writing.Evaluation;

public static class WritingFeedbackValidator
{
    private static readonly JsonElement Schema = WritingModelFeedbackSchema.Canonical;
    private static readonly JsonElement Definitions = Schema.GetProperty("$defs");

    public static bool TryValidate(Guid submissionId, string originalEssay, string json,
        [NotNullWhen(true)] out WritingFeedback? feedback)
    {
        feedback = null;
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowDuplicateProperties = false });
            var root = document.RootElement;
            RequireObject(root, Schema);
            var criteria = root.GetProperty("criteria");
            RequireObject(criteria, Definitions.GetProperty("criteria"));
            var summary = CriterionFeedback.RequireText(ReadText(root, "summary"));
            var tr = ReadCriterion(criteria.GetProperty("tr"));
            var cc = ReadCriterion(criteria.GetProperty("cc"));
            var lr = ReadCriterion(criteria.GetProperty("lr"));
            var gra = ReadCriterion(criteria.GetProperty("gra"));
            if (!WritingFeedback.HasEvidenceIn(originalEssay, tr, cc, lr, gra))
            {
                return false;
            }
            feedback = new WritingFeedback(submissionId, summary, tr, cc, lr, gra);
            return true;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or ArgumentException or DomainException)
        {
            return false;
        }
    }

    private static CriterionFeedback ReadCriterion(JsonElement value)
    {
        var schema = Definitions.GetProperty("criterion");
        RequireObject(value, schema);
        var score = value.GetProperty("score");
        // Compare JSON numbers exactly so a near-half-band cannot round into a valid decimal.
        var allowed = Definitions.GetProperty("score").GetProperty("enum").EnumerateArray();
        decimal band = 0;
        bool matched = false;
        foreach (var option in allowed)
        {
            if (JsonElement.DeepEquals(score, option))
            {
                band = option.GetDecimal();
                matched = true;
                break;
            }
        }
        if (!matched)
        {
            throw new JsonException();
        }

        WritingEvidence[]? evidence = null;
        if (value.TryGetProperty("evidence", out var items))
        {
            var itemSchema = schema.GetProperty("properties").GetProperty("evidence").GetProperty("items");
            evidence = items.EnumerateArray().Select(item =>
            {
                RequireObject(item, itemSchema);
                return new WritingEvidence(ReadText(item, "excerpt"), ReadText(item, "observation"));
            }).ToArray();
        }
        return new CriterionFeedback(band, ReadText(value, "explanation"), ReadList(value, "strengths"),
            ReadList(value, "areasForImprovement"), ReadList(value, "recommendations"), evidence);
    }

    private static void RequireObject(JsonElement value, JsonElement schema)
    {
        var properties = schema.GetProperty("properties");
        foreach (var property in value.EnumerateObject())
        {
            if (!properties.TryGetProperty(property.Name, out _))
            {
                throw new JsonException();
            }
        }
        foreach (var required in schema.GetProperty("required").EnumerateArray())
        {
            if (!value.TryGetProperty(required.GetString()!, out _))
            {
                throw new JsonException();
            }
        }
    }

    private static string ReadText(JsonElement value, string name) =>
        value.GetProperty(name).GetString() ?? throw new JsonException();

    private static string[] ReadList(JsonElement value, string name) =>
        value.GetProperty(name).EnumerateArray().Select(item => item.GetString() ?? throw new JsonException()).ToArray();
}
