using BandUp.Domain.Common;
using BandUp.Domain.Content;
using BandUp.Domain.Exams;

namespace BandUp.UnitTests.Features.Exams;

public sealed class ReadingExpansionTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);
    private const string Evidence = "The team used 2 sensors for cooling.";

    [Fact]
    public void Choice_keys_follow_stable_ids_and_revisions_reset_verification()
    {
        Guid author = Guid.NewGuid();
        Passage passage = Passage.CreateDraft("Cooling", Evidence, "Test source", "Original", author);
        Question question = passage.AddQuestion(QuestionType.SingleChoice, "What did the team use?", 1);
        QuestionOption[] options = new[] { "Sensors", "Fans", "Awnings", "Umbrellas" }
            .Select(text => new QuestionOption(Guid.NewGuid(), text)).ToArray();
        question.SetSettings(options, null);
        Assert.Throws<DomainException>(() => question.SetAnswerKey(Guid.NewGuid().ToString("D")));
        question.SetAnswerKey(options[0].Id.ToString("D"));
        question.SetExplanation("The passage names sensors.", Evidence);
        question.VerifyAnswerKey(author, Now, passage.Body);
        question.SetSettings(options.Reverse().ToArray(), null);
        Assert.False(question.AnswerKey!.IsVerified);
        Assert.Equal(options[0].Id.ToString("D"), question.AnswerKey.CorrectAnswer);
        question.VerifyAnswerKey(author, Now, passage.Body);
        passage.Publish(Now);

        Question copied = Assert.Single(passage.CreateRevision(author).Questions);
        Assert.NotEqual(question.Id, copied.Id);
        Assert.Equal(options.Reverse(), copied.Settings!.Options!);
        Assert.False(copied.AnswerKey!.IsVerified);
        Assert.Equal(question.AnswerKey.CorrectAnswer, copied.AnswerKey.CorrectAnswer);
        var key = new ScoringKey(question.Id, question.Type, question.AnswerKey.CorrectAnswer, [])
        {
            Settings = question.Settings,
        };
        Assert.True(AnswerMatcher.IsCorrect(options[0].Id.ToString("D").ToUpperInvariant(), key));
        Assert.False(AnswerMatcher.IsCorrect(options[0].Text, key));
    }

    [Theory]
    [InlineData("sensor", 2, 1, true, "answerKey.correctAnswer")]
    [InlineData("team used", 1, 0, true, "wordLimit")]
    [InlineData("SENSORS", 2, 1, true, "acceptedVariants")]
    [InlineData("fans", 2, 1, false, "evidenceSentence")]
    public void Short_answer_verification_requires_source_phrases_and_valid_keys(
        string variant, int words, int numbers, bool realEvidence, string issueField)
    {
        Guid author = Guid.NewGuid();
        Passage passage = Passage.CreateDraft("Cooling", Evidence, "Test source", "Original", author);
        Question question = passage.AddQuestion(QuestionType.ShortAnswer, "Which equipment was used?", 1);
        question.SetSettings(null, new(words, numbers));
        question.SetAnswerKey("sensors", [variant]);
        question.SetExplanation("The source identifies the equipment.", realEvidence ? Evidence : "The team used fans and sensors.");

        Assert.Contains(question.GetPublicationIssues(false, passage.Body), issue => issue.Field == issueField);
        Assert.Throws<DomainException>(() => question.VerifyAnswerKey(author, Now, passage.Body));
    }

    [Theory]
    [InlineData("The devices were sensors.", "The devices were sensor", "sensor", null, false)]
    [InlineData("Small sensors and more sensors.", "Small sensors and more sensor", "small sensors", "sensor", false)]
    [InlineData("The reading was 5.5.", "The reading was 5", "5", null, false)]
    [InlineData("The reading was 5.5.", "5.5.", "5.5", "5", false)]
    [InlineData("The reading was 5.5 units.", "5 units.", "5 units", null, false)]
    [InlineData("The shift began at 9:30.", "30.", "30", null, false)]
    [InlineData("Before 2025-12-27.", "12", "12", null, false)]
    [InlineData("The reading was 5.5. Later, 5 was confirmed.", "The reading was 5", "5", null, false)]
    [InlineData("The reading was 5.5. The reading was 5.", "The reading was 5", "5", null, true)]
    [InlineData("We used (small\t sensors), then left.", "small\t sensors", "Small sensors", "sensors", true)]
    [InlineData("The reading was (5), followed by 5.5.", "(5), followed by 5.5.", "5.5", "5", true)]
    [InlineData("The shift began at 9:30. We waited.", "9:30.", "9:30", null, true)]
    [InlineData("It was a long-term plan.", "a long-term plan", "long", null, false)]
    [InlineData("It was a long-term plan.", "a long-term plan", "term", null, false)]
    [InlineData("It was a long-term plan.", "a long", "long", null, false)]
    [InlineData("It was a long-term plan.", "term plan", "term", null, false)]
    [InlineData("It was a long-term plan.", "long-term", "long-term", "long", false)]
    [InlineData("It was a long-term plan.", "a long-term plan", "long-term", "term", false)]
    [InlineData("It was a plan for the long-term.", "plan for the long", "plan", "long", false)]
    [InlineData("It was long-term planning.", "term planning", "planning", "term", false)]
    [InlineData("It was a long-term plan or a defined term.", "long-term plan or a defined term", "term", "long-term", true)]
    [InlineData("The plan was (long-term), as agreed.", "long-term", "long-term", null, true)]
    [InlineData("The plan was long\u2010term.", "long", "long", null, false)]
    [InlineData("The plan was long\u2011term.", "term", "term", null, false)]
    [InlineData("The wait was long—too long.", "long—too", "long", null, true)]
    [InlineData("The label read long- then term.", "long- then term", "long", "term", true)]
    [InlineData("The report discussed COVID-19 cases.", "COVID-19 cases", "COVID", null, false)]
    [InlineData("The report discussed COVID-19 cases.", "COVID-19 cases", "19", null, false)]
    [InlineData("The report discussed COVID-19 cases.", "discussed COVID", "COVID", null, false)]
    [InlineData("The report discussed COVID-19 cases.", "19 cases", "19", null, false)]
    [InlineData("The report discussed COVID-19 cases.", "discussed COVID", "discussed", "COVID", false)]
    [InlineData("The report discussed COVID-19 cases.", "19 cases", "cases", "19", false)]
    [InlineData("The report discussed (COVID-19), a disease.", "(COVID-19), a disease", "COVID-19", null, true)]
    [InlineData("The report discussed (COVID-19), a disease.", "(COVID-19), a disease", "disease", "COVID-19", true)]
    [InlineData("The change was -5.", "-5.", "5", null, false)]
    [InlineData("The change was -5.", "5.", "5", null, false)]
    [InlineData("The reading was -5 units.", "5 units", "units", "5", false)]
    [InlineData("The change was (-5), then steady.", "(-5),", "-5", null, true)]
    [InlineData("The change was (-5), then steady.", "(-5), then steady", "steady", "-5", true)]
    [InlineData("The change was -5.5.", "-5", "-5", null, false)]
    [InlineData("The change was -5.5.", "-5.5.", "-5.5", null, true)]
    [InlineData("The change was +5.", "+5.", "5", null, false)]
    [InlineData("The change was +5.", "+5.", "+5", null, true)]
    [InlineData("The change was \u22125.", "5.", "5", null, false)]
    [InlineData("The change was \u22125.", "\u22125.", "\u22125", null, true)]
    [InlineData("The list ended with - 5, followed by 6.", "- 5,", "5", null, true)]
    [InlineData("The reading was 5—much higher.", "5—much", "5", null, true)]
    public void Short_answer_boundaries_use_the_original_passage(
        string body, string evidence, string answer, string? variant, bool isValid)
    {
        Guid author = Guid.NewGuid();
        Passage passage = Passage.CreateDraft("Source boundaries", body, "Test source", "Original", author);
        Question question = passage.AddQuestion(QuestionType.ShortAnswer, "Answer from the passage.", 1);
        question.SetSettings(null, new(3, 1));
        question.SetAnswerKey(answer, variant is null ? [] : [variant]);
        question.SetExplanation("The answer comes from the passage.", evidence);

        if (isValid)
        {
            question.VerifyAnswerKey(author, Now, passage.Body);
            Assert.True(question.AnswerKey!.IsVerified);
        }
        else
        {
            Assert.Contains(question.GetPublicationIssues(false, passage.Body), issue => issue.Field == "answerKey.correctAnswer");
            Assert.Throws<DomainException>(() => question.VerifyAnswerKey(author, Now, passage.Body));
        }
    }

    [Fact]
    public void Manual_deadline_and_retry_share_grading_and_legacy_completion_keeps_its_variants()
    {
        Guid owner = Guid.NewGuid();
        Guid passage = Guid.NewGuid();
        ScoringKey choice = new(Guid.NewGuid(), QuestionType.SingleChoice, owner.ToString("D"), [])
        {
            Settings = new([new(owner, "Sensors")], null),
        };
        ScoringKey shortAnswer = new(Guid.NewGuid(), QuestionType.ShortAnswer, "2 sensors", ["sensors"])
        {
            Settings = new(null, new(1, 1)),
        };
        ScoringKey legacy = new(Guid.NewGuid(), QuestionType.SentenceCompletion, "sensors", ["two small sensors"]);
        ScoringKey limited = new(Guid.NewGuid(), QuestionType.SentenceCompletion, "sensors", [])
        {
            Settings = new(null, new(1, 0)),
        };
        ScoringKey[] keys = [choice, shortAnswer, legacy, limited];
        SubmittedAnswer[] answers =
        [
            new(choice.QuestionId, owner.ToString("D")),
            new(shortAnswer.QuestionId, "  2   SENSORS  "),
            new(legacy.QuestionId, "two small sensors"),
            new(limited.QuestionId, "two small sensors"),
        ];
        Attempt manual = Attempt.Start(owner, passage, Now, TimeSpan.FromMinutes(20));
        manual.Submit(answers, keys, "manual", Now);
        Attempt deadline = Attempt.Start(owner, passage, Now, TimeSpan.FromMinutes(20));
        foreach (var answer in answers)
        {
            deadline.SaveAnswer(answer.QuestionId, answer.SelectedAnswer, Now);
        }

        deadline.SubmitAtDeadline(keys, Now.AddMinutes(21));
        Assert.Equal(3, manual.RawScore);
        Assert.Equal(manual.RawScore, deadline.RawScore);
        Assert.Equal(4, deadline.TotalQuestions);
        Assert.True(MistakeRetry.Grade(manual.Id, shortAnswer, "SENSORS", "correct", Now).IsCorrect);
        Assert.False(MistakeRetry.Grade(manual.Id, shortAnswer, "2 small sensors", "long", Now).IsCorrect);
        Assert.Equal(ReadingErrorPattern.WordLimitExceeded, ReadingErrorClassifier.Classify(
            shortAnswer.Type, shortAnswer.CorrectAnswer, "2 small sensors", false, shortAnswer.Settings!.WordLimit));
    }
}
