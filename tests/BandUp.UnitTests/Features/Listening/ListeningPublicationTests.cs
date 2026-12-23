using System.Text.Json;
using BandUp.Application.Features.Listening;
using BandUp.Application.Features.Listening.Admin;
using BandUp.Domain.Common;
using BandUp.Domain.Listening;
using Shouldly;
namespace BandUp.UnitTests.Features.Listening;

public sealed class ListeningPublicationTests
{
    [Fact]
    public void Publication_Requires_All_Confirmed_Content_And_A_Final_Review()
    {
        var (row, audio) = Content();
        var pending = ListeningPublication.Check(row, audio);
        pending.CanPublish.ShouldBeFalse(); pending.Issues.ShouldContain(i => i.Field == "finalReviewConfirmed");
        row.ConfirmReview(true); ListeningPublication.Check(row, audio).CanPublish.ShouldBeTrue();
        row.Publish(DateTimeOffset.UtcNow);
        Should.Throw<DomainException>(() => row.Edit("Changed", 1, null, "Team", "Original", null, DateTimeOffset.UtcNow));
        row.Archive(DateTimeOffset.UtcNow);
        Should.Throw<DomainException>(() => row.SetAudio(null, DateTimeOffset.UtcNow));
    }
    [Theory]
    [InlineData("3", 0, 1, true)]
    [InlineData("three", 0, 1, false)]
    [InlineData("£3", 0, 1, false)]
    [InlineData("  public   library ", 2, 0, true)]
    [InlineData("public library", 1, 0, false)]
    [InlineData("library", 0, 0, false)]
    public void Configured_Keys_Use_The_Same_Word_And_Number_Rules_As_Learner_Grading(string answer, int words, int numbers, bool valid)
    {
        var source = ListeningTestContent.Create();
        var q = source.Questions[1] with { WordLimit = new(words, numbers), AcceptedAnswers = [answer] };
        ListeningPublication.QuestionIssues(q, source.Transcript, source.Audio.DurationMs).Any(i => i.Field.EndsWith("acceptedAnswers", StringComparison.Ordinal) || i.Field.EndsWith("wordLimit", StringComparison.Ordinal)).ShouldBe(!valid);
    }
    [Fact]
    public void Question_Evidence_Must_Intersect_A_Transcript_Segment_Within_The_Actual_Audio()
    {
        var source = ListeningTestContent.Create();
        var q = source.Questions[0] with { Evidence = new(0, 500) };
        ListeningPublication.QuestionIssues(q, source.Transcript, source.Audio.DurationMs).ShouldContain(i => i.Field.EndsWith("evidence", StringComparison.Ordinal));
        q = q with { Evidence = new(1500, 3000) };
        ListeningPublication.QuestionIssues(q, source.Transcript, source.Audio.DurationMs).ShouldBeEmpty();
        q = q with { Evidence = new(1500, source.Audio.DurationMs + 1) };
        ListeningPublication.QuestionIssues(q, source.Transcript, source.Audio.DurationMs).ShouldContain(i => i.Field.EndsWith("evidence", StringComparison.Ordinal));
    }
    [Fact]
    public void Transcript_Or_Audio_Changes_Revoke_Question_And_Final_Confirmations()
    {
        var (row, audio) = Content(); row.ConfirmReview(true);
        row.SetAudio(audio.Id, DateTimeOffset.UtcNow);
        row.FinalReviewConfirmed.ShouldBeFalse(); row.Questions.ShouldAllBe(q => !q.IsVerified);
        ListeningPublication.Check(row, audio).CanPublish.ShouldBeFalse();
    }
    [Fact]
    public void Accepted_Answer_Duplicates_And_An_Option_From_Another_Question_Block_Verification()
    {
        var source = ListeningTestContent.Create();
        var completion = source.Questions[1] with { AcceptedAnswers = ["3", " 3 "] };
        ListeningPublication.QuestionIssues(completion, source.Transcript, source.Audio.DurationMs).ShouldContain(i => i.Field.EndsWith("acceptedAnswers", StringComparison.Ordinal));
        var choice = source.Questions[0] with { CorrectOptionId = source.Questions[2].Options[0].Id };
        ListeningPublication.QuestionIssues(choice, source.Transcript, source.Audio.DurationMs).ShouldContain(i => i.Field.EndsWith("correctOptionId", StringComparison.Ordinal));
    }
    [Fact]
    public void Audio_Validation_Rejects_Empty_Too_Long_And_Oversized_Assets()
    {
        var audio = ListeningAudioAsset.Reserve("mp3", Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow);
        Should.Throw<DomainException>(() => audio.Ready("mp3", 1, 900001, DateTimeOffset.UtcNow));
        Should.Throw<DomainException>(() => audio.Ready("mp3", 30000001, 1000, DateTimeOffset.UtcNow));
        Should.Throw<DomainException>(() => audio.Ready("mp3", 0, 1000, DateTimeOffset.UtcNow));
        audio.Ready("m4a", 30000000, 900000, DateTimeOffset.UtcNow); audio.Status.ShouldBe("Ready");
    }
    private static (ListeningRecording Row, ListeningAudioAsset Audio) Content()
    {
        var source = ListeningTestContent.Create(); var now = DateTimeOffset.UtcNow;
        var row = ListeningRecording.Create(Guid.NewGuid(), now); row.Edit("Title", 2, null, "Team", "Original", null, now);
        var audio = ListeningAudioAsset.Reserve("mp3", row.Id, row.CreatedBy, now); audio.Ready("mp3", 100, source.Audio.DurationMs, now); row.SetAudio(audio.Id, now);
        foreach (var segment in source.Transcript)
        {
            row.Transcript.Add(ListeningContentSegment.Create(row.Id, null, segment.Order, segment.Text, segment.StartMs, segment.EndMs));
        }

        foreach (var definition in source.Questions)
        {
            var question = ListeningContentQuestion.Create(row.Id); question.Edit(definition.Number, JsonSerializer.Serialize(definition)); question.Verify(true); row.Questions.Add(question);
        }
        return (row, audio);
    }
}
