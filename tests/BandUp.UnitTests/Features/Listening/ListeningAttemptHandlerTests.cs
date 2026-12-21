using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Listening;
using BandUp.Application.Features.Listening.Learner;
using BandUp.Domain.Listening;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using Shouldly;

namespace BandUp.UnitTests.Features.Listening;

public sealed class ListeningAttemptHandlerTests
{
    private readonly Guid _ownerId = Guid.NewGuid();
    private readonly ICurrentUser _actor = Substitute.For<ICurrentUser>();
    private readonly IListeningAttemptStore _store = Substitute.For<IListeningAttemptStore>();
    private readonly IListeningContentReader _content = Substitute.For<IListeningContentReader>();
    private readonly ListeningRecordingDefinition _recording = ListeningTestContent.Create();
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));

    public ListeningAttemptHandlerTests()
    {
        _actor.IsAuthenticated.Returns(true);
        _actor.UserId.Returns(_ownerId);
        _content.GetPublishedForStartAsync(_recording.RecordingVersionId, Arg.Any<CancellationToken>()).Returns(_recording);
        _content.GetVersionAsync(_recording.RecordingVersionId, Arg.Any<CancellationToken>()).Returns(_recording);
    }

    [Fact]
    public async Task LST_02_Prepare_Creates_One_Ready_Attempt_And_Returns_It_On_Retry()
    {
        ListeningAttempt? stored = null;
        _store.AddAsync(Arg.Do<ListeningAttempt>(attempt => stored = attempt), CancellationToken.None).Returns(Task.CompletedTask);

        var first = (await Prepare().HandleAsync(new(_recording.RecordingVersionId), CancellationToken.None)).Value;
        first.Created.ShouldBeTrue();
        first.Attempt.Status.ShouldBe(ListeningAttemptStatus.Ready);
        first.Attempt.DeadlineAt.ShouldBeNull();
        stored.ShouldNotBeNull();
        stored.RecordingVersionId.ShouldBe(_recording.RecordingVersionId);
        Attach(stored);

        _clock.Advance(TimeSpan.FromMinutes(1));
        var retry = (await Prepare().HandleAsync(new(_recording.RecordingVersionId), CancellationToken.None)).Value;
        retry.Created.ShouldBeFalse();
        retry.Attempt.AttemptId.ShouldBe(first.Attempt.AttemptId);
        retry.Attempt.DeadlineAt.ShouldBeNull();

        await _store.Received(2).AcquirePreparationLockAsync(_ownerId, _recording.RecordingVersionId, CancellationToken.None);
        await _store.Received(1).AddAsync(Arg.Any<ListeningAttempt>(), CancellationToken.None);
        await _store.Received(1).GetOwnedForUpdateAsync(_ownerId, stored.Id, CancellationToken.None);
    }

    [Fact]
    public async Task LST_02_Starting_Uses_Server_Time_And_Retry_Resumes_The_Archived_Version()
    {
        var attempt = CreateAttempt();
        Attach(attempt);
        var now = _clock.GetUtcNow();
        var first = (await Start().HandleAsync(new(attempt.Id), CancellationToken.None)).Value;
        first.StartedAt.ShouldBe(now);
        first.DeadlineAt.ShouldBe(now.AddMilliseconds(_recording.Audio.DurationMs).AddSeconds(30));

        _clock.Advance(TimeSpan.FromSeconds(17));
        _content.GetPublishedForStartAsync(_recording.RecordingVersionId, CancellationToken.None).Returns((ListeningRecordingDefinition?)null);
        _content.GetVersionAsync(_recording.RecordingVersionId, CancellationToken.None).Returns(_recording with { Status = ListeningRecordingStatus.Archived });

        var resumed = (await Start().HandleAsync(new(attempt.Id), CancellationToken.None)).Value;
        resumed.StartedAt.ShouldBe(first.StartedAt);
        resumed.DeadlineAt.ShouldBe(first.DeadlineAt);
        resumed.PlaybackPositionMs.ShouldBe(17_000);
        resumed.Recording.RecordingVersionId.ShouldBe(_recording.RecordingVersionId);

        var preparedAgain = (await Prepare().HandleAsync(new(_recording.RecordingVersionId), CancellationToken.None)).Value;
        preparedAgain.Created.ShouldBeFalse();
        preparedAgain.Attempt.AttemptId.ShouldBe(attempt.Id);
    }

    [Fact]
    public async Task LST_02_Prepared_Attempt_Cannot_Start_After_Archival()
    {
        var attempt = CreateAttempt();
        Attach(attempt);
        _content.GetPublishedForStartAsync(_recording.RecordingVersionId, CancellationToken.None).Returns((ListeningRecordingDefinition?)null);

        var result = await Start().HandleAsync(new(attempt.Id), CancellationToken.None);
        result.Error!.Code.ShouldBe("LISTENING_RECORDING_UNAVAILABLE");
        attempt.Status.ShouldBe(ListeningAttemptStatus.Ready);
        attempt.StartedAt.ShouldBeNull();
    }

    [Fact]
    public async Task LST_04_Answers_Are_Saved_And_Recovered_From_The_Same_Version()
    {
        var attempt = StartAttempt();
        var choice = _recording.Questions[0];
        var completion = _recording.Questions[1];

        var chosen = choice.Options[1].Id;
        (await Save().HandleAsync(new(attempt.Id, choice.AnswerSlotId, chosen, null), CancellationToken.None))
            .Value.Answers.Single().SelectedOptionId.ShouldBe(chosen);

        // Over-limit text is saved for grading, so the learner can correct it before submission.
        (await Save().HandleAsync(new(attempt.Id, completion.AnswerSlotId, null, "three pounds"), CancellationToken.None))
            .Value.Answers.Count.ShouldBe(2);

        _clock.Advance(TimeSpan.FromSeconds(3));
        var recovered = (await Get().HandleAsync(new(attempt.Id), CancellationToken.None)).Value;
        recovered.Answers[1].Text.ShouldBe("three pounds");
        recovered.PlaybackPositionMs.ShouldBe(3_000);
        recovered.Recording.Questions.Count.ShouldBe(10);

        (await Save().HandleAsync(new(attempt.Id, completion.AnswerSlotId, null, null), CancellationToken.None))
            .Value.Answers.Single().SelectedOptionId.ShouldBe(chosen);
    }

    [Fact]
    public async Task LST_04_Rejects_Foreign_Slots_Options_And_Mismatched_Answer_Types()
    {
        var attempt = StartAttempt();
        var choice = _recording.Questions[0];
        var otherChoice = _recording.Questions[2];
        var completion = _recording.Questions[1];
        SaveListeningAnswerCommand[] invalid =
        [
            new(attempt.Id, Guid.NewGuid(), null, "3"),
            new(attempt.Id, choice.AnswerSlotId, otherChoice.Options[0].Id, null),
            new(attempt.Id, choice.AnswerSlotId, null, "3"),
            new(attempt.Id, completion.AnswerSlotId, choice.Options[0].Id, null),
            new(attempt.Id, choice.AnswerSlotId, choice.Options[0].Id, "3"),
        ];
        foreach (var command in invalid)
        {
            (await Save().HandleAsync(command, CancellationToken.None)).Error!.Type.ShouldBe(ErrorType.Validation);
        }
        attempt.Answers.ShouldBeEmpty();
    }

    [Fact]
    public async Task LST_04_Clock_Is_Rechecked_After_Content_Read_And_At_The_Deadline()
    {
        var attempt = StartAttempt();
        var question = _recording.Questions[0];
        var command = new SaveListeningAnswerCommand(attempt.Id, question.AnswerSlotId, question.Options[0].Id, null);

        _clock.Advance(attempt.DeadlineAt!.Value - _clock.GetUtcNow() - TimeSpan.FromMilliseconds(1));
        _content.GetVersionAsync(_recording.RecordingVersionId, CancellationToken.None).Returns(_ =>
        {
            _clock.Advance(TimeSpan.FromMilliseconds(1));
            return Task.FromResult<ListeningRecordingDefinition?>(_recording);
        });

        (await Save().HandleAsync(command, CancellationToken.None)).Error!.Code.ShouldBe("LISTENING_ATTEMPT_EXPIRED");
        attempt.Answers.ShouldBeEmpty();
        (await Get().HandleAsync(new(attempt.Id), CancellationToken.None)).Value.IsExpired.ShouldBeTrue();
    }

    [Fact]
    public async Task LST_02_Foreign_Attempts_Are_Not_Read_And_Anonymous_Calls_Are_Rejected()
    {
        Guid id = Guid.NewGuid();
        (await Get().HandleAsync(new(id), CancellationToken.None)).Error!.Type.ShouldBe(ErrorType.NotFound);
        (await Start().HandleAsync(new(id), CancellationToken.None)).Error!.Type.ShouldBe(ErrorType.NotFound);
        (await Save().HandleAsync(new(id, Guid.NewGuid(), null, "3"), CancellationToken.None)).Error!.Type.ShouldBe(ErrorType.NotFound);
        _content.ReceivedCalls().ShouldBeEmpty();

        _store.ClearReceivedCalls();
        _actor.IsAuthenticated.Returns(false);
        (await Get().HandleAsync(new(id), CancellationToken.None)).Error!.Type.ShouldBe(ErrorType.Unauthorized);
        (await Prepare().HandleAsync(new(_recording.RecordingVersionId), CancellationToken.None)).Error!.Type.ShouldBe(ErrorType.Unauthorized);
        _store.ReceivedCalls().ShouldBeEmpty();
    }

    private ListeningAttempt CreateAttempt() => ListeningAttempt.Prepare(_ownerId, _recording.RecordingId,
        _recording.RecordingVersionId, _recording.Title, _recording.Part, _recording.Audio.AudioAssetId,
        _recording.Audio.DurationMs, _clock.GetUtcNow());

    private ListeningAttempt StartAttempt()
    {
        var attempt = CreateAttempt();
        attempt.Start(_clock.GetUtcNow(), 30);
        Attach(attempt);
        return attempt;
    }

    private void Attach(ListeningAttempt attempt)
    {
        _store.FindOpenIdAsync(_ownerId, _recording.RecordingVersionId, CancellationToken.None).Returns(attempt.Id);
        _store.GetOwnedForUpdateAsync(_ownerId, attempt.Id, CancellationToken.None).Returns(attempt);
        _store.GetOwnedAsync(_ownerId, attempt.Id, CancellationToken.None).Returns(attempt);
    }

    private PrepareListeningAttemptHandler Prepare() => new(_actor, _clock, _store, _content);
    private StartListeningAttemptHandler Start() => new(_actor, _clock, new(), _store, _content);
    private GetListeningAttemptHandler Get() => new(_actor, _clock, _store, _content);
    private SaveListeningAnswerHandler Save() => new(_actor, _clock, _store, _content);
}
