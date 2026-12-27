namespace BandUp.Infrastructure.Configuration;

internal sealed class AssistantSettings
{
    public const string SectionName = "AI:Assistant";

    public bool Enabled { get; set; }
    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(15);
    public AvalAiSettings AvalAI { get; set; } = new() { Model = "gpt-4.1-mini", MaxOutputTokens = 800 };

    public bool IsValid() => !Enabled || (RequestTimeout > TimeSpan.Zero && RequestTimeout <= TimeSpan.FromMinutes(1)
        && AvalAI.Endpoint() is not null && AvalAI.HasValidModelSettings() && AvalAI.MaxOutputTokens <= 4096);
}
