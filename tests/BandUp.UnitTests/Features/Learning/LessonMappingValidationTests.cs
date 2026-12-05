using BandUp.Application.Common;
using BandUp.Application.Features.Learning.Admin;
using BandUp.Domain.Common;
using BandUp.Domain.Content;
using BandUp.Domain.Learning;
using Shouldly;
namespace BandUp.UnitTests.Features.Learning;
public sealed class LessonMappingValidationTests
{
    [Fact]
    public void Suggestions_Require_A_Supported_Question_Type()
    {
        var validator = new LessonSuggestionsValidator();
        validator.Validate(new LessonSuggestionsQuery(new PageRequest(), null)).IsValid.ShouldBeFalse();
        validator.Validate(new LessonSuggestionsQuery(new PageRequest(), (QuestionType)999)).IsValid.ShouldBeFalse();
        validator.Validate(new LessonSuggestionsQuery(new PageRequest(), QuestionType.TrueFalseNotGiven, "lesson")).IsValid.ShouldBeTrue();
        validator.Validate(new LessonSuggestionsQuery(new PageRequest(), QuestionType.SentenceCompletion, new string('x', 321))).IsValid.ShouldBeFalse();
    }
    [Fact]
    public void Question_Lesson_Is_Optional_And_Changing_It_Invalidates_Verification()
    {
        Guid author = Guid.NewGuid();
        var passage = Passage.CreateDraft("Title", "A sentence.", "Source", "Original", author);
        var question = passage.AddQuestion(QuestionType.TrueFalseNotGiven, "Claim", 1);
        question.LessonId.ShouldBeNull();
        question.SetAnswerKey("True");
        question.SetExplanation("Confirmed", "A sentence.");
        question.VerifyAnswerKey(author, DateTimeOffset.UtcNow);
        question.SetLesson(Guid.NewGuid());
        question.AnswerKey!.IsVerified.ShouldBeFalse();
        question.SetLesson(null);
        question.LessonId.ShouldBeNull();
        Should.Throw<DomainException>(() => question.SetLesson(Guid.Empty));
    }
}
