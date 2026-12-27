using System.Text.Json;
using System.Text.Json.Nodes;
using BandUp.Application.Abstractions;
using BandUp.Infrastructure.Logging;
using Serilog.Context;

namespace BandUp.Infrastructure.AI;

internal sealed class WritingLanguageModelClient(AvalAiLanguageModelClient client) : ILanguageModelClient
{
    public async Task<LanguageModelResult> GenerateAsync(LanguageModelRequest request, TimeSpan budget, CancellationToken ct)
    {
        using var privacy = WritingTelemetryBoundary.Enter();
        using var logScope = LogContext.PushProperty(BandUpLogProperties.PrivateWritingEvaluation, true);
        return await client.GenerateAsync(request, budget, ct, NormalizeEvidence);
    }

    private static string NormalizeEvidence(JsonElement json)
    {
        var root = JsonNode.Parse(json.GetRawText())!.AsObject();
        if (root["criteria"] is JsonObject criteria)
        {
            foreach (var name in new[] { "tr", "cc", "lr", "gra" })
            {
                if (criteria[name] is JsonObject criterion && criterion["evidence"] is null)
                {
                    criterion.Remove("evidence");
                }
            }
        }
        return root.ToJsonString();
    }
}
