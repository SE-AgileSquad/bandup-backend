using BandUp.Domain.Common;
using BandUp.Domain.Vocabulary;

namespace BandUp.UnitTests.Features.Vocabulary;

public sealed class ParaphraseTrainerDomainTests
{
    [Fact]
    public void Session_Has_A_Bounded_Lifetime_And_Distinct_Stable_Instance_And_Option_Ids()
    {
        DateTimeOffset now = DateTimeOffset.UnixEpoch;
        var session = ParaphraseTrainerSession.Create(Guid.NewGuid(), null, ParaphraseTrainerMode.GeneralPractice, "UTC", now);
        Guid pair = Guid.NewGuid();
        session.AddExercise(pair, true, null);
        Assert.Throws<DomainException>(() => session.AddExercise(pair, true, null));
        for (int position = 2; position <= ParaphraseTrainerSession.MaxExercises; position++)
        {
            session.AddExercise(Guid.NewGuid(), false, null);
        }

        Assert.Throws<DomainException>(() => session.AddExercise(Guid.NewGuid(), false, null));
        Assert.Equal(TimeSpan.FromMinutes(15), session.ExpiresAt - session.CreatedAt);
        Assert.False(session.IsExpired(session.ExpiresAt.AddTicks(-1)));
        Assert.True(session.IsExpired(session.ExpiresAt));

        ParaphraseTrainerExercise exercise = session.Exercises[0];
        Guid[] ids = [exercise.CorrectOptionId, exercise.FirstDistractorId, exercise.SecondDistractorId];
        Assert.Equal(3, ids.Distinct().Count());
        Assert.All(ids, id => Assert.True(exercise.HasOption(id)));
        exercise.RecordAnswer(exercise.FirstDistractorId, "key", now, null);
        Assert.Equal(exercise.FirstDistractorId, exercise.SelectedOptionId);
        Assert.Null(exercise.NextDueDate);
        Assert.Throws<DomainException>(() => exercise.RecordAnswer(exercise.CorrectOptionId, "new-key", now, null));
    }

    [Fact]
    public void Scheduled_Opportunity_Matches_Only_The_Original_Due_Date()
    {
        var session = ParaphraseTrainerSession.Create(
            Guid.NewGuid(), null, ParaphraseTrainerMode.DueReviews, "UTC", DateTimeOffset.UnixEpoch);
        DateOnly due = new(2026, 12, 4);
        session.AddExercise(Guid.NewGuid(), false, due);
        ParaphraseTrainerExercise exercise = Assert.Single(session.Exercises);
        Assert.False(exercise.MatchesScheduledReview(due, due.AddDays(-1)));
        Assert.True(exercise.MatchesScheduledReview(due, due));
        Assert.False(exercise.MatchesScheduledReview(due.AddDays(1), due.AddDays(1)));
    }

    [Fact]
    public void Shared_Leitner_Policy_Uses_All_Intervals_And_Resets_At_The_Cap()
    {
        Guid user = Guid.NewGuid();
        var pair = ParaphrasePair.CreateDraft("The museum is free.", "Visitors pay nothing.", user);
        pair.Approve();
        DateOnly day = new(2026, 12, 4);
        ReviewItem review = ReviewItem.ScheduleParaphrase(user, pair, day);
        Assert.Equal(day.AddDays(1), review.DueDate);

        int[] intervals = [2, 4, 8, 16, 16];
        for (int index = 0; index < intervals.Length; index++)
        {
            day = review.DueDate;
            review.RecordReview(true, new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(3.5)));
            Assert.Equal(Math.Min(index + 2, 5), review.LeitnerBox);
            Assert.Equal(day.AddDays(intervals[index]), review.DueDate);
        }

        day = review.DueDate;
        review.RecordReview(false, new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(3.5)));
        Assert.Equal(1, review.LeitnerBox);
        Assert.Equal(0, review.StreakCorrect);
        Assert.Equal(day.AddDays(1), review.DueDate);
    }
}
