using BandUp.Domain.Common;
using BandUp.Domain.Writing;

namespace BandUp.UnitTests.Features.Writing;

public sealed class WritingDomainTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;
    private static readonly DateTimeOffset Deadline = Now.AddMinutes(5);
    private static readonly string Essay = string.Join(" ", Enumerable.Repeat("cafe\u0301", 100));

    private static WritingPrompt Prompt()
    {
        var prompt = Draft();
        prompt.Publish(Now);
        return prompt;
    }

    private static WritingPrompt Draft() =>
        WritingPrompt.CreateDraft("Cities", "Discuss urban growth.", "Opinion", 100, 350, Guid.NewGuid(), Now);

    [Theory]
    [InlineData("MinWords", 99)]
    [InlineData("MaxWords", 351)]
    public void LegacyPublishedBoundsCannotAuthorizeAcceptance(string property, int value)
    {
        var prompt = Prompt();
        // Represent a row published under the previous catalog policy.
        typeof(WritingPrompt).GetProperty(property)!.SetValue(prompt, value);
        Assert.Throws<DomainException>(() => Accept(prompt, Essay));
    }

    private static WritingSubmission Accept(WritingPrompt prompt, string essay) =>
        new(Guid.NewGuid(), Guid.NewGuid(), prompt, essay, Now, Deadline);

    private static WritingFeedback Feedback(Guid id)
    {
        var criterion = new CriterionFeedback(6, "Explanation", [], [], ["Give examples"]);
        return new WritingFeedback(id, "Summary", criterion, criterion, criterion, criterion);
    }

    [Fact]
    public void FeedbackReplayComparesOrderedContentAndEvidenceAgainstTheOriginalEssay()
    {
        var id = Guid.NewGuid();
        WritingFeedback Make(string quote, string observation, params string[] tips)
        {
            var tr = new CriterionFeedback(6, "Explanation", [], [], tips, [new WritingEvidence(quote, observation)]);
            var other = Feedback(id).Cc;
            return new WritingFeedback(id, "Summary", tr, other, other, other);
        }
        var original = Make("cafe\u0301", "detail", "first", "second");
        Assert.True(original.HasEvidenceIn(Essay));
        Assert.False(original.HasEvidenceIn(Essay.Normalize()));
        Assert.True(original.MatchesFeedback(Make("cafe\u0301", "detail", "first", "second")));
        Assert.False(original.MatchesFeedback(Make("cafe\u0301", "changed", "first", "second")));
        Assert.False(original.MatchesFeedback(Make("cafe\u0301", "detail", "second", "first")));
        Assert.False(original.MatchesFeedback(null));
    }

    [Fact]
    public void PromptEligibilityAndSnapshotAreIndependentAfterAcceptance()
    {
        Assert.Throws<DomainException>(() => WritingPrompt.CreateDraft("Title", "Text", "Opinion", 100, 350, Guid.Empty, Now));
        Assert.Throws<DomainException>(() => WritingPrompt.CreateDraft(" ", "Text", "Opinion", 100, 350, Guid.NewGuid(), Now));
        Assert.Throws<DomainException>(() => WritingPrompt.CreateDraft("Title", "", "Opinion", 100, 350, Guid.NewGuid(), Now));
        var prompt = Draft();
        Assert.Throws<DomainException>(() => Accept(prompt, Essay));
        prompt.Publish(Now);
        var submission = Accept(prompt, Essay);
        prompt.Archive(Now.AddDays(1));
        Assert.Throws<DomainException>(() => Accept(prompt, Essay));
        Assert.Equal(new WritingPromptSnapshot(prompt.Id, prompt.Title, prompt.TaskText), submission.PromptSnapshot);
        Assert.Equal(Essay, submission.EssayText);
        Assert.True(submission.MatchesPayload(prompt.Id, Essay));
        Assert.False(submission.MatchesPayload(prompt.Id, Essay.Normalize()));
        Assert.False(submission.MatchesPayload(Guid.NewGuid(), Essay));
    }

    [Fact]
    public void SubmissionCannotBeAcceptedBeforePromptPublication()
    {
        var prompt = Draft();
        var publishedAt = Now.AddMinutes(1);
        prompt.Publish(publishedAt);

        Assert.Throws<DomainException>(() => new WritingSubmission(
            Guid.NewGuid(), Guid.NewGuid(), prompt, Essay, publishedAt.AddTicks(-1), Deadline));
    }

    [Fact]
    public void SubmissionCanBeAcceptedAtPromptPublication()
    {
        var prompt = Draft();
        var publishedAt = Now.AddMinutes(1);
        prompt.Publish(publishedAt);

        var submission = new WritingSubmission(Guid.NewGuid(), Guid.NewGuid(), prompt, Essay, publishedAt, Deadline);

        Assert.Equal(publishedAt, submission.SubmittedAt);
    }

    [Fact]
    public void ScalarLimitCountsSupplementaryCharactersAndRejectsMalformedText()
    {
        string maximum = Essay + string.Concat(Enumerable.Repeat("😊", EssayPolicy.MaxScalars - Essay.Length));
        Assert.Equal(maximum, Accept(Prompt(), maximum).EssayText);
        foreach (string invalid in new[] { maximum + "!", Essay + "\ud800", Essay + "\udfff", Essay + "\0" })
        {
            Assert.Throws<DomainException>(() => Accept(Prompt(), invalid));
        }
    }

    [Fact]
    public void QueueDeadlinePartitionsClaimAndExpiry()
    {
        var submission = Accept(Prompt(), Essay);
        Assert.Null(submission.CompletedAt);
        Assert.Equal(WritingEvaluationStatus.Queued, submission.Status);
        Assert.False(Claim(submission, Now.AddTicks(-1)));
        Assert.False(Claim(submission, Deadline));
        Assert.Throws<DomainException>(() => submission.Fail(Deadline.AddTicks(-1)));
        Assert.Throws<DomainException>(() => submission.Succeed(Feedback(submission.Id), Now));
        submission.Fail(Deadline);
        AssertTerminal(submission, WritingEvaluationStatus.Failed, Deadline);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ProcessingCompletesOnlyOnceAndInChronologicalOrder(bool succeeds)
    {
        var submission = Accept(Prompt(), Essay);
        var start = Deadline.AddTicks(-1);
        Assert.True(Claim(submission, start));
        Assert.Equal(WritingEvaluationStatus.Processing, submission.Status);
        Assert.Null(submission.CompletedAt);
        Assert.False(Claim(submission, start));
        Assert.Throws<DomainException>(() => submission.Fail(Now));
        Assert.Throws<DomainException>(() => submission.Succeed(Feedback(submission.Id), Now));
        Assert.Throws<DomainException>(() => submission.Succeed(Feedback(Guid.NewGuid()), start));
        if (succeeds)
        {
            submission.Succeed(Feedback(submission.Id), Deadline);
        }
        else
        {
            submission.Fail(Deadline);
        }
        AssertTerminal(submission, succeeds ? WritingEvaluationStatus.Succeeded : WritingEvaluationStatus.Failed, Deadline);
    }

    private static void AssertTerminal(WritingSubmission submission, WritingEvaluationStatus expected, DateTimeOffset now)
    {
        Assert.False(Claim(submission, now));
        Assert.Throws<DomainException>(() => submission.Fail(now));
        Assert.Throws<DomainException>(() => submission.Succeed(Feedback(submission.Id), now));
        Assert.Equal(expected, submission.Status);
        Assert.Equal(now, submission.CompletedAt);
        Assert.Null(submission.ProcessingLeaseId);
        Assert.Null(submission.ProcessingLeaseExpiresAt);
        Assert.Null(submission.NextProcessingAttemptAt);
    }

    [Fact]
    public void ReclaimCapsLeaseAtOriginalProcessingDeadline()
    {
        var submission = Accept(Prompt(), Essay);
        Assert.True(Claim(submission, Now));
        var firstLease = Assert.IsType<Guid>(submission.ProcessingLeaseId);
        var originalDeadline = Now.AddSeconds(120);
        var reclaimAt = Now.AddSeconds(70);
        Assert.False(submission.OwnsProcessingLease(firstLease, reclaimAt));
        Assert.True(Claim(submission, reclaimAt));
        var secondLease = Assert.IsType<Guid>(submission.ProcessingLeaseId);
        Assert.NotEqual(firstLease, secondLease);
        Assert.Equal(2, submission.ProcessingAttempts);
        Assert.Equal<DateTimeOffset?>(Now, submission.StartedAt);
        Assert.Equal<DateTimeOffset?>(originalDeadline, submission.ProcessingDeadline);
        Assert.Equal<DateTimeOffset?>(originalDeadline, submission.ProcessingLeaseExpiresAt);
        Assert.True(submission.OwnsProcessingLease(secondLease, originalDeadline.AddMicroseconds(-1)));
        Assert.False(submission.OwnsProcessingLease(secondLease, originalDeadline));
        Assert.False(Claim(submission, originalDeadline));
        Assert.True(submission.NeedsProcessingFailure(originalDeadline, TimeSpan.FromSeconds(45), 2));
    }

    [Fact]
    public void RetryRequiresRoomForTheDelayAndAnotherRequest()
    {
        var submission = Accept(Prompt(), Essay);
        var requestTimeout = TimeSpan.FromSeconds(45);
        Assert.True(submission.TryStartProcessing(Now, TimeSpan.FromSeconds(80), TimeSpan.FromSeconds(60),
            requestTimeout, 2));
        var lease = Assert.IsType<Guid>(submission.ProcessingLeaseId);
        var now = Now.AddSeconds(35);
        Assert.True(submission.OwnsProcessingLease(lease, now));
        Assert.False(submission.TryScheduleProcessingRetry(now.AddSeconds(2), requestTimeout, 2));
        Assert.True(submission.OwnsProcessingLease(lease, now));
        Assert.Null(submission.NextProcessingAttemptAt);
    }

    private static bool Claim(WritingSubmission submission, DateTimeOffset now) =>
        submission.TryStartProcessing(now, TimeSpan.FromSeconds(120), TimeSpan.FromSeconds(60),
            TimeSpan.FromSeconds(45), 2);

    [Fact]
    public void FeedbackOwnsItsRecommendationsAndDerivesOverall()
    {
        string[] advice = ["Revise the opening."];
        var lower = new CriterionFeedback(6, "Reason", [], [], advice);
        var higher = new CriterionFeedback(6.5m, "Reason", [], [], advice);
        var feedback = new WritingFeedback(Guid.NewGuid(), "Summary", lower, lower, higher, higher);
        advice[0] = "changed";
        Assert.Equal("Revise the opening.", Assert.Single(feedback.Tr.Recommendations));
        Assert.Equal(6.5m, feedback.EstimatedOverallBand);
        Assert.Throws<DomainException>(() => new CriterionFeedback(6.25m, "Reason", [], [], advice));
        Assert.Throws<DomainException>(() => new CriterionFeedback(6, "Reason", [], [], []));
    }
}
