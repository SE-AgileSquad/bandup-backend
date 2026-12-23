using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Listening;
using BandUp.Application.Features.Listening.Learner;
using BandUp.Domain.Listening;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using Shouldly;

namespace BandUp.UnitTests.Features.Listening;

public sealed class ListeningAudioAndHistoryTests
{
    private readonly Guid _ownerId = Guid.NewGuid();
    private readonly ICurrentUser _actor = Substitute.For<ICurrentUser>();
    private readonly IListeningAttemptStore _store = Substitute.For<IListeningAttemptStore>();
    private readonly IListeningContentReader _content = Substitute.For<IListeningContentReader>();
    private readonly IListeningAudioReader _audio = Substitute.For<IListeningAudioReader>();
    private readonly ListeningRecordingDefinition _recording = ListeningTestContent.Create();
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));

    public ListeningAudioAndHistoryTests()
    {
        _actor.IsAuthenticated.Returns(true);
        _actor.UserId.Returns(_ownerId);
        _content.GetPublishedAsync(_recording.RecordingVersionId, CancellationToken.None).Returns(_recording);
        _audio.GetMetadataAsync(_recording.Audio.AudioAssetId, CancellationToken.None).Returns(_recording.Audio);
    }

    [Fact]
    public async Task LST_03_Prepared_Attempt_Provides_Metadata_Without_Access_To_The_Audio_Body()
    {
        var attempt = Prepare();
        var head = (await Handler().HandleAsync(new(attempt.Id, MetadataOnly: true), CancellationToken.None)).Value;
        head.SizeBytes.ShouldBe(_recording.Audio.SizeBytes);
        head.ContentType.ShouldBe("audio/mpeg");
        await Should.ThrowAsync<InvalidOperationException>(() => head.OpenReadAsync(0, 1, CancellationToken.None));

        var get = await Handler().HandleAsync(new(attempt.Id, MetadataOnly: false), CancellationToken.None);
        get.Error!.Code.ShouldBe("LISTENING_ATTEMPT_NOT_STARTED");
        await _audio.DidNotReceiveWithAnyArgs().OpenReadAsync(default, default, default, default);

        _content.GetPublishedAsync(_recording.RecordingVersionId, CancellationToken.None).Returns((ListeningRecordingDefinition?)null);
        (await Handler().HandleAsync(new(attempt.Id, MetadataOnly: true), CancellationToken.None))
            .Error!.Code.ShouldBe("LISTENING_RECORDING_UNAVAILABLE");
    }

    [Fact]
    public async Task LST_03_Active_And_Submitted_Attempts_Read_Only_Their_Pinned_Asset()
    {
        var attempt = Prepare();
        attempt.Start(_clock.GetUtcNow(), 30);
        _audio.OpenReadAsync(attempt.AudioAssetId, 100, 3, CancellationToken.None)
            .Returns(_ => Task.FromResult<Stream>(new MemoryStream([8, 9, 10])));

        var active = (await Handler().HandleAsync(new(attempt.Id, MetadataOnly: false), CancellationToken.None)).Value;
        await using (var stream = (await active.OpenReadAsync(100, 3, CancellationToken.None)).Value)
        {
            stream.ReadByte().ShouldBe(8);
        }
        await Should.ThrowAsync<InvalidOperationException>(() => active.OpenReadAsync(-1, 3, CancellationToken.None));
        await Should.ThrowAsync<InvalidOperationException>(() => active.OpenReadAsync(active.SizeBytes - 1, 2, CancellationToken.None));

        _clock.Advance(attempt.DeadlineAt!.Value - _clock.GetUtcNow());
        var expired = await Handler().HandleAsync(new(attempt.Id, MetadataOnly: false), CancellationToken.None);
        expired.Error!.Code.ShouldBe("LISTENING_ATTEMPT_EXPIRED");

        attempt.FinalizeSubmission(_recording.Questions.Select(question =>
            new ListeningAnswerGrade(question.AnswerSlotId, ListeningAnswerOutcome.Unanswered,
                question.Type == ListeningQuestionType.SingleChoice)).ToArray(), _clock.GetUtcNow());
        var review = (await Handler().HandleAsync(new(attempt.Id, MetadataOnly: false), CancellationToken.None)).Value;
        await using (var stream = (await review.OpenReadAsync(100, 3, CancellationToken.None)).Value)
        {
            stream.ReadByte().ShouldBe(8);
        }

        _content.ReceivedCalls().ShouldBeEmpty();
        await _audio.Received(2).OpenReadAsync(attempt.AudioAssetId, 100, 3, CancellationToken.None);
    }

    [Fact]
    public async Task LST_03_Ownership_Is_Checked_Before_Any_Audio_Or_Content_Lookup()
    {
        var attempt = Prepare();
        Guid foreignOwner = Guid.NewGuid();
        _actor.UserId.Returns(foreignOwner);
        _store.GetOwnedAsync(foreignOwner, attempt.Id, CancellationToken.None).Returns(attempt);
        (await Handler().HandleAsync(new(attempt.Id, MetadataOnly: true), CancellationToken.None)).Error!.Type.ShouldBe(ErrorType.NotFound);
        (await Handler().HandleAsync(new(attempt.Id, MetadataOnly: false), CancellationToken.None)).Error!.Type.ShouldBe(ErrorType.NotFound);
        _actor.IsAuthenticated.Returns(false);
        (await Handler().HandleAsync(new(attempt.Id, MetadataOnly: true), CancellationToken.None)).Error!.Type.ShouldBe(ErrorType.Unauthorized);
        _audio.ReceivedCalls().ShouldBeEmpty();
        _content.ReceivedCalls().ShouldBeEmpty();
    }

    [Fact]
    public async Task LST_03_Rejects_Inconsistent_Metadata_And_Reports_Storage_Failures()
    {
        var attempt = Prepare();
        attempt.Start(_clock.GetUtcNow(), 30);
        ListeningAudioMetadata[] malformed =
        [
            _recording.Audio with { AudioAssetId = Guid.NewGuid() },
            _recording.Audio with { DurationMs = attempt.DurationMs - 1 },
            _recording.Audio with { SizeBytes = 0 },
            _recording.Audio with { SizeBytes = ListeningAttempt.MaxAudioSizeBytes + 1 },
            _recording.Audio with { Status = ListeningAudioStatus.Failed },
            _recording.Audio with { ContentType = "text/html" },
        ];
        foreach (var metadata in malformed)
        {
            _audio.GetMetadataAsync(attempt.AudioAssetId, CancellationToken.None).Returns(metadata);
            (await Handler().HandleAsync(new(attempt.Id, false), CancellationToken.None))
                .Error!.Code.ShouldBe("LISTENING_AUDIO_UNAVAILABLE");
        }

        _audio.GetMetadataAsync(attempt.AudioAssetId, CancellationToken.None).Returns(_recording.Audio);
        _audio.OpenReadAsync(attempt.AudioAssetId, 0, 3, CancellationToken.None)
            .Returns(_ => Task.FromException<Stream>(new IOException("Private storage failure.")));
        var access = (await Handler().HandleAsync(new(attempt.Id, false), CancellationToken.None)).Value;
        (await access.OpenReadAsync(0, 3, CancellationToken.None)).Error!.Code.ShouldBe("LISTENING_AUDIO_UNAVAILABLE");
    }

    [Fact]
    public async Task LST_07_History_Uses_Only_The_Current_Owner_And_Version_And_Paginates()
    {
        var attempt = Prepare();
        var request = new PageRequest(2, PageRequest.MaxPageSize);
        DateTimeOffset now = _clock.GetUtcNow();
        var summary = new ListeningAttemptHistoryItemDto(attempt.Id, attempt.RecordingId,
            attempt.RecordingVersionId, attempt.Title, attempt.Part, attempt.DurationMs, attempt.Status,
            attempt.PreparedAt, null, null, null, false, null, 10, null, 0);
        var expected = PagedResult<ListeningAttemptHistoryItemDto>.Create([summary], request, 101);
        _store.ListOwnedAsync(_ownerId, request, attempt.RecordingVersionId, now, CancellationToken.None).Returns(expected);

        var result = await new ListListeningAttemptHistoryHandler(_actor, _clock, _store)
            .HandleAsync(new(2, 999, attempt.RecordingVersionId), CancellationToken.None);
        result.Value.ShouldBe(expected);
        await _store.Received(1).ListOwnedAsync(_ownerId, request, attempt.RecordingVersionId, now, CancellationToken.None);

        _store.ClearReceivedCalls();
        _actor.IsAuthenticated.Returns(false);
        (await new ListListeningAttemptHistoryHandler(_actor, _clock, _store).HandleAsync(new(), CancellationToken.None))
            .Error!.Type.ShouldBe(ErrorType.Unauthorized);
        _store.ReceivedCalls().ShouldBeEmpty();
    }

    private ListeningAttempt Prepare()
    {
        var attempt = ListeningAttempt.Prepare(_ownerId, _recording.RecordingId, _recording.RecordingVersionId,
            _recording.Title, _recording.Part, _recording.Audio.AudioAssetId, _recording.Audio.DurationMs, _clock.GetUtcNow());
        _store.GetOwnedAsync(_ownerId, attempt.Id, CancellationToken.None).Returns(attempt);
        return attempt;
    }

    private GetListeningAudioHandler Handler() => new(_actor, _clock, _store, _audio, _content);
}
