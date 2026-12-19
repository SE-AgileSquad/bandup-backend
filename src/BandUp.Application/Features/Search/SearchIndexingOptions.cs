namespace BandUp.Application.Features.Search;

public sealed class SearchIndexingOptions
{
    public const string Section = "AI:Retrieval:Indexing";

    public bool Enabled { get; set; }
    public bool PublishNotifications { get; set; }
    public TimeSpan PublishTimeout { get; set; } = TimeSpan.FromSeconds(2);
    public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(60);
    public TimeSpan AttemptTimeout { get; set; } = TimeSpan.FromSeconds(60);
    public int PageSize { get; set; } = 16;
    public int SourcesPerCycle { get; set; } = 16;
    public int SourceAttempts { get; set; } = 2;
    public int DeliveryAttempts { get; set; } = 3;

    public bool IsValid() =>
        PublishTimeout >= TimeSpan.FromMilliseconds(100) && PublishTimeout <= TimeSpan.FromSeconds(15) &&
        Interval >= TimeSpan.FromSeconds(1) && Interval <= TimeSpan.FromHours(1) &&
        AttemptTimeout >= TimeSpan.FromSeconds(1) && AttemptTimeout <= TimeSpan.FromMinutes(10) &&
        PageSize is >= 1 and <= 128 && SourcesPerCycle is >= 1 and <= 1024 &&
        SourceAttempts is >= 1 and <= 5 && DeliveryAttempts is >= 1 and <= 5;
}
