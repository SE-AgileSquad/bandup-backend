using BandUp.Domain.Common;
using BandUp.Domain.Vocabulary;

namespace BandUp.UnitTests.Features.Vocabulary;

public sealed class ParaphraseExerciseTests
{
    private static readonly Guid Author = Guid.NewGuid();
    private static readonly Guid Reviewer = Guid.NewGuid();
    private static readonly DateTimeOffset ReviewedAt = new(2026, 12, 4, 10, 0, 0, TimeSpan.Zero);
    private const string Source = "The museum waived the admission fee.";
    private const string Equivalent = "Visitors could enter for free.";
    private const string First = "Visitors paid twice.";
    private const string Second = "The museum closed to visitors.";
    private const string Explanation = "Waived means the fee was removed, so visitors did not pay to enter.";

    [Fact]
    public void Approved_Legacy_Pair_Remains_A_Review_Example()
    {
        ParaphrasePair legacy = ParaphrasePair.CreateDraft(Source, Equivalent, Author, Guid.NewGuid());
        legacy.Approve();
        Assert.Equal(ParaphrasePairStatus.Approved, legacy.Status);
        Assert.False(legacy.HasExerciseContent);
        Assert.False(legacy.IsTrainerEligible);
        Assert.Throws<DomainException>(() => legacy.ApproveExercise(Reviewer, ReviewedAt));
    }

    [Fact]
    public void Approval_Freezes_Content_And_Withdrawal_Keeps_The_Approved_Pair()
    {
        ParaphrasePair pair = Draft();
        Guid initialId = pair.Id;
        Assert.True(pair.HasExerciseContent);
        Assert.False(pair.IsTrainerEligible);
        Assert.Throws<DomainException>(() => pair.Approve());

        pair.ApproveExercise(Reviewer, ReviewedAt);
        pair.ApproveExercise(Author, ReviewedAt.AddMinutes(1));
        Assert.Equal(ReviewedAt, pair.TrainerApprovedAt);
        Assert.Equal(Reviewer, pair.TrainerApprovedBy);
        Assert.True(pair.IsTrainerEligible);
        Assert.Throws<DomainException>(() => pair.Edit("Edited", Equivalent));
        Assert.Throws<DomainException>(() => pair.EditExercise(Source, Equivalent, "Edited", Second, Explanation, null, null));

        pair.WithdrawExercise(Reviewer, ReviewedAt.AddHours(1));
        pair.WithdrawExercise(Author, ReviewedAt.AddHours(2));
        Assert.Equal(Reviewer, pair.TrainerWithdrawnBy);
        Assert.Equal(ReviewedAt.AddHours(1), pair.TrainerWithdrawnAt);
        Assert.Equal(initialId, pair.Id);
        Assert.Equal(ParaphrasePairStatus.Approved, pair.Status);
        Assert.Equal(Equivalent, pair.EquivalentSentence);
        Assert.Equal(First, pair.DistractorOne);
        Assert.False(pair.IsTrainerEligible);
        Assert.Throws<DomainException>(() => pair.ApproveExercise(Reviewer, ReviewedAt.AddDays(1)));
        Assert.Throws<DomainException>(() => pair.EditExercise(Source, "Edited", First, Second, Explanation, null, null));
    }

    [Theory]
    [InlineData("  visitors COULD   enter for FREE. ", Second, Explanation)]
    [InlineData(First, " visitors PAID\t twice. ", Explanation)]
    [InlineData(First, Second, "  ")]
    [InlineData("", Second, Explanation)]
    public void Draft_Rejects_Missing_Text_And_Normalized_Duplicate_Options(string first, string second, string explanation)
    {
        Assert.Throws<DomainException>(() => Draft(first, second, explanation));
    }

    [Fact]
    public void Draft_Edit_Validates_Limits_Before_Changing_Content()
    {
        ParaphrasePair pair = Draft();
        string oversized = new('x', ParaphrasePair.MaxExerciseSentenceLength + 1);
        Assert.Throws<DomainException>(() =>
            pair.EditExercise(Source, Equivalent, oversized, Second, Explanation, null, null));
        Assert.Equal(First, pair.DistractorOne);
        Assert.Throws<DomainException>(() => pair.WithdrawExercise(Author, ReviewedAt));
    }

    private static ParaphrasePair Draft(string first = First, string second = Second, string explanation = Explanation) =>
        ParaphrasePair.CreateExerciseDraft(Author, Source, Equivalent, first, second, explanation, null, null);
}
