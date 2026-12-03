using BandUp.Infrastructure.Logging;
using Sentry;
using Serilog.Context;

namespace BandUp.Worker.Writing;

internal static class WritingExecutionTelemetry
{
    public static async Task<T> RunAsync<T>(Func<Task<T>> action)
    {
        using var privacy = WritingTelemetryBoundary.Enter();
        using var logScope = LogContext.PushProperty(BandUpLogProperties.PrivateWritingEvaluation, true);
        using var telemetryScope = SentrySdk.PushScope();
        SentrySdk.ConfigureScope(scope =>
        {
            scope.SetTag(BandUpLogProperties.PrivateWritingEvaluation, "true");
            scope.Transaction?.SetTag(BandUpLogProperties.PrivateWritingEvaluation, "true");
        });
        return await action();
    }
}
