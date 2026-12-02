namespace BandUp.Application.Features.Writing.Finalization;

public sealed class WritingProcessingOptions
{
    public const string SectionName = "Writing:Processing";
    internal static readonly TimeSpan SettlementMargin = TimeSpan.FromSeconds(5);

    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(45);
    public TimeSpan LeaseDuration { get; set; } = TimeSpan.FromSeconds(60);
    public int MaxAttempts { get; set; } = 2;
    public TimeSpan TotalDeadline { get; set; } = TimeSpan.FromSeconds(120);
    public TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(2);
    public TimeSpan RecoveryPollInterval { get; set; } = TimeSpan.FromSeconds(1);
    public int Concurrency { get; set; } = 1;

    internal TimeSpan RequiredAttemptBudget => RequestTimeout + SettlementMargin;

    internal bool IsValid() =>
        IsValidDuration(RequestTimeout) && IsValidDuration(LeaseDuration) &&
        IsValidDuration(TotalDeadline) && IsValidDuration(RetryDelay) && IsValidDuration(RecoveryPollInterval) &&
        RequiredAttemptBudget <= LeaseDuration && LeaseDuration <= TotalDeadline &&
        (MaxAttempts == 1 || RetryDelay <= TotalDeadline - RequiredAttemptBudget) &&
        MaxAttempts > 0 && Concurrency > 0;

    private static bool IsValidDuration(TimeSpan value) =>
        value >= TimeSpan.FromMilliseconds(1) && value <= TimeSpan.FromMilliseconds(int.MaxValue) &&
        value.Ticks % TimeSpan.TicksPerMicrosecond == 0;
}
