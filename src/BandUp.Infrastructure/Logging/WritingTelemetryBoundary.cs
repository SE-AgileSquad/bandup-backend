namespace BandUp.Infrastructure.Logging;

/// <summary>Marks private work before SDK breadcrumbs, logs and metrics can enter shared buffers.</summary>
public static class WritingTelemetryBoundary
{
    private static readonly AsyncLocal<bool> PrivateWork = new();

    public static bool IsPrivate => PrivateWork.Value;

    public static IDisposable Enter()
    {
        var previous = PrivateWork.Value;
        PrivateWork.Value = true;
        return new Restore(previous);
    }

    public static bool HasPrivateTag(IReadOnlyDictionary<string, string> tags) =>
        tags.ContainsKey(BandUpLogProperties.PrivateWritingRequest) ||
        tags.ContainsKey(BandUpLogProperties.PrivateAssistantRequest) ||
        tags.ContainsKey(BandUpLogProperties.PrivateWritingPublication) ||
        tags.ContainsKey(BandUpLogProperties.PrivateWritingExpiration) ||
        tags.ContainsKey(BandUpLogProperties.PrivateWritingEvaluation);

    public static bool IsWritingUrl(string? url)
    {
        string? path = Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.AbsolutePath : url?.Split('?', '#')[0];
        return path is not null && (path.Equals("/api/writing", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("/api/writing/", StringComparison.OrdinalIgnoreCase) ||
            path.TrimEnd('/').Equals("/api/dashboard/latest-writing", StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsAssistantUrl(string? url)
    {
        string? path = Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
            ? uri.AbsolutePath : url?.Split('?', '#')[0];
        return path?.TrimEnd('/').Equals("/api/assistant/ask", StringComparison.OrdinalIgnoreCase) == true;
    }

    public static bool IsPrivateUrl(string? url) => IsWritingUrl(url) || IsAssistantUrl(url);

    private sealed class Restore(bool previous) : IDisposable
    {
        public void Dispose() => PrivateWork.Value = previous;
    }
}
