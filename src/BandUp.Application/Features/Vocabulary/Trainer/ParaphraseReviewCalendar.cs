namespace BandUp.Application.Features.Vocabulary.Trainer;

public static class ParaphraseReviewCalendar
{
    public static DateOnly DateAt(DateTimeOffset instant) => DateOnly.FromDateTime(instant.UtcDateTime);
}
