namespace BandUp.Application.Features.Listening.Learner;

public sealed class ListeningAttemptTimingOptions
{
    public const string SectionName = "Listening:Attempts";
    public int FinalAnswerSeconds { get; set; } = 30;
}
