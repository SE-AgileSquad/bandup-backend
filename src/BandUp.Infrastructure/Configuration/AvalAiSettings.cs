namespace BandUp.Infrastructure.Configuration;

internal sealed class AvalAiSettings
{
    public const string SectionName = "AI:AvalAI";

    public string BaseUrl { get; set; } = "https://api.avalai.ir/v1";
    public string Model { get; set; } = "gpt-4.1-mini";
    public string? ApiKey { get; set; }
    public int MaxOutputTokens { get; set; } = 2500;

    public Uri? Endpoint()
    {
        if (!Uri.TryCreate(BaseUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            !uri.AbsolutePath.TrimEnd('/').EndsWith("/v1", StringComparison.Ordinal))
        {
            return null;
        }
        return new Uri(uri.AbsoluteUri.TrimEnd('/') + "/chat/completions");
    }
}
