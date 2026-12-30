using BandUp.Domain.Common;
using BandUp.Domain.Content;
using BandUp.Domain.Exams;

namespace BandUp.UnitTests.Features.Content;

public sealed class MatchingHeadingsTests
{
    private const string Body = "🌲 Trees shaded the street.\n\nStaff checked the sensors.";
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(-1, 2)]
    [InlineData(0, 0)]
    [InlineData(0, 1)]
    [InlineData(1, 4)]
    [InlineData(10, int.MaxValue)]
    public void Rejects_bad_utf16_ranges(int start, int length)
    {
        var layout = new HeadingLayout([new(Guid.NewGuid(), start, length)], [Group()]);
        Assert.Throws<DomainException>(() =>
            Passage.CreateDraft("Trees", Body, "BandUp", "Original", Guid.NewGuid(), headingLayout: layout));
    }

    [Fact]
    public void Layout_requires_ordered_ranges_and_unique_ids()
    {
        var first = new HeadingParagraph(Guid.NewGuid(), 0, 8);
        var overlapping = new HeadingParagraph(Guid.NewGuid(), 5, 6);
        var duplicate = new HeadingParagraph(first.Id, 10, 4);
        var group = Group();

        Assert.Throws<DomainException>(() => Draft(new([first, overlapping], [group])));
        Assert.Throws<DomainException>(() => Draft(new([first, duplicate], [group])));
        Assert.Throws<DomainException>(() => Draft(new([first], [group, group])));
        Assert.Throws<DomainException>(() => Draft(new([first],
            [new(group.Id, group.Instructions, [group.Headings[0], group.Headings[0] with { Text = "Other" }])])));
    }

    [Fact]
    public void Publication_reports_duplicate_targets_and_keys_and_checks_bank_size()
    {
        int separator = Body.IndexOf("\n\n", StringComparison.Ordinal);
        var first = new HeadingParagraph(Guid.NewGuid(), 0, separator);
        var second = new HeadingParagraph(Guid.NewGuid(), separator + 2, Body.Length - separator - 2);
        var group = Group();
        Passage passage = Draft(new([first, second], [new(group.Id, group.Instructions, group.Headings.Take(2).ToArray())]));
        var one = Add(first.Id, group.Headings[0].Id);
        var two = Add(first.Id, group.Headings[0].Id);
        two.SetExplanation("Find the main idea.", "Staff checked the sensors.");
        var issues = passage.GetPublicationIssues();
        Assert.Contains(issues, issue => issue.QuestionId == two.Id && issue.Field == "paragraphId");
        Assert.Contains(issues, issue => issue.QuestionId == two.Id && issue.Field == "correctOptionId");
        Assert.Contains(issues, issue => issue.QuestionId == two.Id && issue.Field == "evidenceSentence");
        Assert.Contains(issues, issue => issue.Field == $"headingLayout.headingGroups.{group.Id}.headings");

        Assert.Throws<DomainException>(() => passage.EditDraft(passage.Title, "Rewritten " + Body, "BandUp", "Original"));
        passage.EditDraft(passage.Title, Body, "BandUp", "Original", headingLayout: new([first, second], [group]));
        two.SetSettings(null, null, group.Id, second.Id);
        two.SetAnswerKey(group.Headings[1].Id.ToString("D"), headingLayout: passage.HeadingLayout);
        one.VerifyAnswerKey(passage.CreatedBy, Now, Body, passage.HeadingLayout);
        two.VerifyAnswerKey(passage.CreatedBy, Now, Body, passage.HeadingLayout);
        passage.Publish(Now);

        Passage revision = passage.CreateRevision(passage.CreatedBy);
        Assert.Equal(first, revision.HeadingLayout!.FindParagraph(first.Id));
        Assert.Equal(group.Headings, revision.HeadingLayout.FindGroup(group.Id)!.Headings);
        Assert.NotEqual(one.Id, revision.Questions[0].Id);
        Assert.False(revision.Questions[0].AnswerKey!.IsVerified);

        Question Add(Guid paragraphId, Guid headingId)
        {
            Question question = passage.AddQuestion(QuestionType.MatchingHeadings, "Choose a heading.", passage.Questions.Count + 1);
            question.SetSettings(null, null, group.Id, paragraphId);
            question.SetAnswerKey(headingId.ToString("D"), headingLayout: passage.HeadingLayout);
            question.SetExplanation("Find the main idea.");
            return question;
        }
    }

    [Fact]
    public void Merging_respects_clears_and_swaps_and_scopes_reuse_to_the_group()
    {
        Guid one = Guid.NewGuid(), two = Guid.NewGuid(), three = Guid.NewGuid();
        Guid group = Guid.NewGuid();
        string first = Guid.NewGuid().ToString("D"), second = Guid.NewGuid().ToString("D");
        var groups = new Dictionary<Guid, Guid> { [one] = group, [two] = group, [three] = Guid.NewGuid() };
        var attempt = Attempt.Start(Guid.NewGuid(), Guid.NewGuid(), Now, TimeSpan.FromMinutes(20));
        attempt.SaveAnswer(one, first, Now);
        attempt.SaveAnswer(two, second, Now);

        Assert.True(attempt.ReusesHeading(groups, [new(one, second)]));
        Assert.False(attempt.ReusesHeading(groups, [new(one, second), new(two, first)]));
        Assert.False(attempt.ReusesHeading(groups, [new(one, second), new(two, ""), new(three, second)]));
        Assert.Equal(first, attempt.Answers.Single(answer => answer.QuestionId == one).SelectedAnswer);
        Assert.Equal(second, attempt.Answers.Single(answer => answer.QuestionId == two).SelectedAnswer);
    }

    private static Passage Draft(HeadingLayout layout) =>
        Passage.CreateDraft("Trees", Body, "BandUp", "Original", Guid.NewGuid(), headingLayout: layout);

    private static HeadingGroup Group() => new(Guid.NewGuid(), "Choose one heading.",
        [new(Guid.NewGuid(), "Street cooling"), new(Guid.NewGuid(), "Monitoring"), new(Guid.NewGuid(), "Road works")]);
}
