using BandUp.Domain.Common;
using BandUp.Domain.Listening;
using Shouldly;

namespace BandUp.UnitTests.Features.Listening;

public sealed class ListeningAttemptDomainTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void LST_02_Preparation_Is_Untimed_And_Start_Sets_A_Deadline_Once()
    {
        var attempt = Prepare();
        attempt.Status.ShouldBe(ListeningAttemptStatus.Ready);
        attempt.StartedAt.ShouldBeNull();
        attempt.DeadlineAt.ShouldBeNull();
        attempt.RemainingMs(Now).ShouldBeNull();
        attempt.PlaybackPositionMs(Now).ShouldBe(0);

        var started = Now.AddMinutes(2);
        attempt.Start(started, 30);
        attempt.Status.ShouldBe(ListeningAttemptStatus.InProgress);
        attempt.StartedAt.ShouldBe(started);
        attempt.DeadlineAt.ShouldBe(started.AddSeconds(340));
        attempt.RemainingMs(started.AddSeconds(5)).ShouldBe(335_000L);
        attempt.PlaybackPositionMs(started.AddSeconds(5)).ShouldBe(5_000);

        attempt.Start(started.AddMinutes(1), 90);
        attempt.StartedAt.ShouldBe(started);
        attempt.DeadlineAt.ShouldBe(started.AddSeconds(340));
        attempt.PlaybackPositionMs(started.AddSeconds(320)).ShouldBe(310_000);
        attempt.RemainingMs(started.AddSeconds(345)).ShouldBe(0L);
    }

    [Fact]
    public void LST_04_Saves_Updates_And_Clears_One_Answer_Per_Slot()
    {
        var attempt = Prepare();
        attempt.Start(Now, 30);
        Guid choiceSlot = Guid.NewGuid(), textSlot = Guid.NewGuid(), selected = Guid.NewGuid();

        attempt.SaveAnswer(choiceSlot, selected, null, Now);
        attempt.SaveAnswer(textSlot, null, "  three ", Now);
        attempt.Answers.Count.ShouldBe(2);
        attempt.Answers.Single(answer => answer.AnswerSlotId == textSlot).Text.ShouldBe("  three ");

        Guid replacement = Guid.NewGuid();
        attempt.SaveAnswer(choiceSlot, replacement, null, Now.AddSeconds(1));
        attempt.Answers.Count.ShouldBe(2);
        attempt.Answers.Single(answer => answer.AnswerSlotId == choiceSlot).SelectedOptionId.ShouldBe(replacement);

        attempt.SaveAnswer(textSlot, null, "  ", Now.AddSeconds(2));
        attempt.Answers.Count.ShouldBe(1);
        attempt.SaveAnswer(choiceSlot, null, null, Now.AddSeconds(3));
        attempt.Answers.ShouldBeEmpty();
    }

    [Fact]
    public void LST_04_Ready_And_Expired_Attempts_Reject_Mutations_Including_At_The_Exact_Deadline()
    {
        var attempt = Prepare();
        Guid slot = Guid.NewGuid();
        Should.Throw<DomainException>(() => attempt.SaveAnswer(slot, null, "3", Now));
        attempt.Start(Now, 30);
        DateTimeOffset deadline = attempt.DeadlineAt!.Value;
        attempt.SaveAnswer(slot, null, "3", deadline.AddMilliseconds(-1));
        attempt.IsExpired(deadline).ShouldBeTrue();
        attempt.CanAcceptAnswers(deadline).ShouldBeFalse();
        Should.Throw<DomainException>(() => attempt.SaveAnswer(slot, null, "4", deadline));
        attempt.Answers.Single().Text.ShouldBe("3");
    }

    [Fact]
    public void LST_04_Invalid_Answer_Shapes_Cannot_Be_Persisted()
    {
        var attempt = Prepare();
        attempt.Start(Now, 30);
        Should.Throw<DomainException>(() => attempt.SaveAnswer(Guid.Empty, null, "3", Now));
        Should.Throw<DomainException>(() => attempt.SaveAnswer(Guid.NewGuid(), Guid.Empty, null, Now));
        Should.Throw<DomainException>(() => attempt.SaveAnswer(Guid.NewGuid(), Guid.NewGuid(), "3", Now));
        Should.Throw<DomainException>(() => attempt.SaveAnswer(Guid.NewGuid(), null, new string('a', ListeningAttempt.MaxAnswerLength + 1), Now));
        attempt.Answers.ShouldBeEmpty();
    }

    private static ListeningAttempt Prepare() => ListeningAttempt.Prepare(
        Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Community radio announcement", 2, Guid.NewGuid(), 310_000, Now);
}
