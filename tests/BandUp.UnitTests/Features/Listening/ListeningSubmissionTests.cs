using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Listening;
using BandUp.Application.Features.Listening.Learner;
using BandUp.Domain.Common;
using BandUp.Domain.Listening;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using Shouldly;

namespace BandUp.UnitTests.Features.Listening;

public sealed class ListeningSubmissionTests
{
    private readonly Guid _ownerId = Guid.NewGuid();
    private readonly ICurrentUser _actor = Substitute.For<ICurrentUser>();
    private readonly IListeningAttemptStore _store = Substitute.For<IListeningAttemptStore>();
    private readonly IListeningContentReader _content = Substitute.For<IListeningContentReader>();
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly ListeningRecordingDefinition _recording = ListeningTestContent.Create();

    public ListeningSubmissionTests()
    {
        _actor.IsAuthenticated.Returns(true);
        _actor.UserId.Returns(_ownerId);
        SetContent(_recording);
    }

    [Fact]
    public async Task LST_05_Submission_Persists_All_Ten_Outcomes_And_Retries_Return_Unchanged_Score()
    {
        var attempt = Prepare(start: true);
        foreach (var question in _recording.Questions.Take(7))
        {
            attempt.SaveAnswer(question.AnswerSlotId, question.CorrectOptionId,
                question.Type == ListeningQuestionType.SentenceCompletion ? " 3 " : null, _clock.GetUtcNow());
        }
        var numberEight = _recording.Questions[7];
        var numberNine = _recording.Questions[8];
        attempt.SaveAnswer(numberEight.AnswerSlotId, null, "three pounds", _clock.GetUtcNow());
        attempt.SaveAnswer(numberNine.AnswerSlotId, numberNine.Options[0].Id, null, _clock.GetUtcNow());
        _clock.Advance(TimeSpan.FromSeconds(30));

        var result = (await Submit().HandleAsync(new(attempt.Id), CancellationToken.None)).Value;
        result.Status.ShouldBe(ListeningAttemptStatus.Submitted);
        result.RawScore.ShouldBe(7);
        result.TotalQuestions.ShouldBe(10);
        result.CorrectCount.ShouldBe(7);
        result.IncorrectCount.ShouldBe(2);
        result.UnansweredCount.ShouldBe(1);
        result.QuestionTypeBreakdown.ShouldBe(new ListeningQuestionTypeBreakdownDto(new(4, 5), new(3, 5)));
        result.SubmissionReason.ShouldBe(ListeningSubmissionReason.Manual);
        result.SubmittedAt.ShouldBe(_clock.GetUtcNow());
        attempt.Answers.Count.ShouldBe(10);
        attempt.Answers.Single(answer => answer.AnswerSlotId == _recording.Questions[9].AnswerSlotId)
            .Outcome.ShouldBe(ListeningAnswerOutcome.Unanswered);
        Should.Throw<DomainException>(() => attempt.SaveAnswer(numberEight.AnswerSlotId, null, "3", _clock.GetUtcNow()));

        // The stored result survives both a passed deadline and an unavailable content reader.
        _clock.Advance(TimeSpan.FromMinutes(10));
        _content.ClearReceivedCalls();
        var retry = (await new SubmitListeningAttemptHandler(_actor, _clock, _store)
            .HandleAsync(new(attempt.Id), CancellationToken.None)).Value;
        retry.ShouldBe(result);
        var read = await new ReadListeningSubmissionHandler(_actor, _store)
            .HandleAsync(new GetListeningResultQuery(attempt.Id), CancellationToken.None);
        read.Value.ShouldBe(result);
        _content.ReceivedCalls().ShouldBeEmpty();
    }

    [Fact]
    public async Task LST_05_Expired_Recovery_Finalizes_The_Archived_Version_With_Last_Saved_Answers()
    {
        var attempt = Prepare(start: true);
        var question = _recording.Questions[0];
        attempt.SaveAnswer(question.AnswerSlotId, question.CorrectOptionId, null, _clock.GetUtcNow());
        _clock.Advance(attempt.DeadlineAt!.Value - _clock.GetUtcNow());
        SetContent(_recording with { Status = ListeningRecordingStatus.Archived });

        var state = (await new GetListeningAttemptHandler(_actor, _clock, _store, _content)
            .HandleAsync(new(attempt.Id), CancellationToken.None)).Value;
        state.IsExpired.ShouldBeTrue();
        state.Status.ShouldBe(ListeningAttemptStatus.InProgress);

        var recovery = (await new PrepareListeningAttemptHandler(_actor, _clock, _store, _content)
            .HandleAsync(new(_recording.RecordingVersionId), CancellationToken.None)).Value;
        recovery.Created.ShouldBeFalse();
        recovery.Attempt.AttemptId.ShouldBe(attempt.Id);
        recovery.Attempt.Status.ShouldBe(ListeningAttemptStatus.Submitted);
        recovery.Attempt.Answers.Count.ShouldBe(1);
        var result = (await Submit().HandleAsync(new(attempt.Id), CancellationToken.None)).Value;
        result.RawScore.ShouldBe(1);
        result.UnansweredCount.ShouldBe(9);
        result.SubmissionReason.ShouldBe(ListeningSubmissionReason.Deadline);
        await _store.DidNotReceive().AddAsync(Arg.Any<ListeningAttempt>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task LST_05_Submission_At_The_Deadline_Grades_Blanks_And_Records_Deadline_Reason()
    {
        var attempt = Prepare(start: true);
        _clock.Advance(attempt.DeadlineAt!.Value - _clock.GetUtcNow());
        var result = (await Submit().HandleAsync(new(attempt.Id), CancellationToken.None)).Value;
        result.RawScore.ShouldBe(0);
        result.UnansweredCount.ShouldBe(10);
        result.QuestionTypeBreakdown.ShouldBe(new ListeningQuestionTypeBreakdownDto(new(0, 5), new(0, 5)));
        result.SubmissionReason.ShouldBe(ListeningSubmissionReason.Deadline);
        attempt.Answers.ShouldAllBe(answer => answer.Outcome == ListeningAnswerOutcome.Unanswered);
    }

    [Fact]
    public async Task LST_05_Review_Contains_Original_Keys_And_Only_Intersecting_Transcript_Segments()
    {
        // The first interval extends into the second segment, while the third merely touches its end.
        var questions = _recording.Questions.ToArray();
        questions[0] = questions[0] with { Evidence = new(1500, 3000) };
        questions[1] = questions[1] with { WordLimit = new(1, 1), AcceptedAnswers = ["3", "three"] };
        var version = _recording with { Questions = questions };
        SetContent(version);
        var attempt = Prepare(start: true);
        attempt.SaveAnswer(questions[0].AnswerSlotId, questions[0].Options[0].Id, null, _clock.GetUtcNow());
        attempt.SaveAnswer(questions[1].AnswerSlotId, null, "  THREE  ", _clock.GetUtcNow());
        (await Submit().HandleAsync(new(attempt.Id), CancellationToken.None)).IsSuccess.ShouldBeTrue();

        SetContent(version with { Status = ListeningRecordingStatus.Archived });
        var review = (await Read().HandleAsync(new GetListeningReviewQuery(attempt.Id), CancellationToken.None)).Value;
        review.Result.RecordingVersionId.ShouldBe(version.RecordingVersionId);
        review.Result.CorrectCount.ShouldBe(1);
        review.Questions.Select(item => item.Question.Number).ShouldBe(Enumerable.Range(1, 10));
        var choice = review.Questions[0];
        choice.Outcome.ShouldBe(ListeningAnswerOutcome.Incorrect);
        choice.SelectedOptionId.ShouldBe(questions[0].Options[0].Id);
        choice.CorrectOptionId.ShouldBe(questions[0].CorrectOptionId);
        choice.CanonicalAnswer.ShouldBe("10 AM");
        choice.Evidence.ShouldBe(new ListeningEvidenceRange(1500, 3000));
        choice.Explanation.ShouldBe(questions[0].Explanation);
        choice.TranscriptSegmentIds.ShouldBe(version.Transcript.Take(2).Select(segment => segment.Id));
        var completion = review.Questions[1];
        completion.Outcome.ShouldBe(ListeningAnswerOutcome.Correct);
        completion.Text.ShouldBe("  THREE  ");
        completion.AcceptedAnswers.ShouldBe(new[] { "3", "three" });
        completion.CanonicalAnswer.ShouldBe("3");
        review.Transcript.ShouldBe(version.Transcript);
        review.Questions[2].Outcome.ShouldBe(ListeningAnswerOutcome.Unanswered);
    }

    [Fact]
    public async Task LST_05_Result_And_Review_Are_Private_And_Unavailable_Until_Submitted()
    {
        var attempt = Prepare(start: false);
        (await Submit().HandleAsync(new(attempt.Id), CancellationToken.None)).Error!.Code.ShouldBe("LISTENING_ATTEMPT_NOT_STARTED");
        (await Read().HandleAsync(new GetListeningResultQuery(attempt.Id), CancellationToken.None)).Error!.Code.ShouldBe("LISTENING_ATTEMPT_NOT_SUBMITTED");
        (await Read().HandleAsync(new GetListeningReviewQuery(attempt.Id), CancellationToken.None)).Error!.Code.ShouldBe("LISTENING_ATTEMPT_NOT_SUBMITTED");
        attempt.Start(_clock.GetUtcNow(), 30);
        (await Read().HandleAsync(new GetListeningReviewQuery(attempt.Id), CancellationToken.None)).Error!.Type.ShouldBe(ErrorType.Conflict);
        _content.ReceivedCalls().ShouldBeEmpty();

        (await Submit().HandleAsync(new(attempt.Id), CancellationToken.None)).IsSuccess.ShouldBeTrue();
        _content.ClearReceivedCalls();
        Guid foreignOwner = Guid.NewGuid();
        _actor.UserId.Returns(foreignOwner);
        (await Read().HandleAsync(new GetListeningReviewQuery(attempt.Id), CancellationToken.None)).Error!.Type.ShouldBe(ErrorType.NotFound);
        (await Read().HandleAsync(new GetListeningResultQuery(attempt.Id), CancellationToken.None)).Error!.Type.ShouldBe(ErrorType.NotFound);
        (await Submit().HandleAsync(new(attempt.Id), CancellationToken.None)).Error!.Type.ShouldBe(ErrorType.NotFound);
        _content.ReceivedCalls().ShouldBeEmpty();

        _actor.IsAuthenticated.Returns(false);
        (await Read().HandleAsync(new GetListeningReviewQuery(attempt.Id), CancellationToken.None)).Error!.Type.ShouldBe(ErrorType.Unauthorized);
    }

    [Fact]
    public async Task LST_05_Invalid_Retained_Content_Cannot_Finalize_An_Attempt()
    {
        var attempt = Prepare(start: true);
        var questions = _recording.Questions.ToArray();
        questions[0] = questions[0] with { Evidence = new(300_000, 310_000) };
        SetContent(_recording with { Questions = questions });
        var result = await Submit().HandleAsync(new(attempt.Id), CancellationToken.None);
        result.Error!.Code.ShouldBe("LISTENING_CONTENT_UNAVAILABLE");
        attempt.Status.ShouldBe(ListeningAttemptStatus.InProgress);
        attempt.Answers.ShouldBeEmpty();
    }

    [Fact]
    public void LST_05_Domain_Rejects_Incomplete_Or_Contradictory_Grades_Without_Changing_State()
    {
        var attempt = Prepare(start: true);
        var question = _recording.Questions[0];
        attempt.SaveAnswer(question.AnswerSlotId, question.CorrectOptionId, null, _clock.GetUtcNow());
        var blankGrades = _recording.Questions.Select(item => new ListeningAnswerGrade(item.AnswerSlotId,
            ListeningAnswerOutcome.Unanswered, item.Type == ListeningQuestionType.SingleChoice)).ToArray();
        Should.Throw<DomainException>(() => attempt.FinalizeSubmission(blankGrades[..9], _clock.GetUtcNow()));
        Should.Throw<DomainException>(() => attempt.FinalizeSubmission(blankGrades, _clock.GetUtcNow()));
        attempt.Status.ShouldBe(ListeningAttemptStatus.InProgress);
        attempt.Answers.Count.ShouldBe(1);
        attempt.Answers[0].Outcome.ShouldBeNull();
    }

    private ListeningAttempt Prepare(bool start)
    {
        var attempt = ListeningAttempt.Prepare(_ownerId, _recording.RecordingId, _recording.RecordingVersionId,
            _recording.Title, _recording.Part, _recording.Audio.AudioAssetId, _recording.Audio.DurationMs, _clock.GetUtcNow());
        if (start)
        {
            attempt.Start(_clock.GetUtcNow(), 30);
        }
        _store.GetOwnedForUpdateAsync(_ownerId, attempt.Id, CancellationToken.None).Returns(attempt);
        _store.GetOwnedAsync(_ownerId, attempt.Id, CancellationToken.None).Returns(attempt);
        _store.FindOpenIdAsync(_ownerId, _recording.RecordingVersionId, CancellationToken.None).Returns(attempt.Id);
        return attempt;
    }

    private void SetContent(ListeningRecordingDefinition recording) =>
        _content.GetVersionAsync(_recording.RecordingVersionId, CancellationToken.None).Returns(recording);

    private SubmitListeningAttemptHandler Submit() => new(_actor, _clock, _store, _content);
    private ReadListeningSubmissionHandler Read() => new(_actor, _store, _content);
}
