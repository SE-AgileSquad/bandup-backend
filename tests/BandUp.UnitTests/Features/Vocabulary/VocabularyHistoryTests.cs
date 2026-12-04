using BandUp.Application.Features.Vocabulary.RecordVocabularyReview;
using BandUp.Domain.Common;
using BandUp.Domain.Vocabulary;
using Shouldly;

namespace BandUp.UnitTests.Features.Vocabulary;

public sealed class VocabularyHistoryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Adding_An_Optional_Paraphrase_Only_Fills_A_Missing_Value()
    {
        VocabCard card = VocabCard.Create(Guid.NewGuid(), " Laid off ", "Some staff were laid off.", Now, paraphrase: "  ");
        card.Paraphrase.ShouldBeNull();
        card.EnrichParaphrase("  made redundant  ");
        card.Paraphrase.ShouldBe("made redundant");
        card.EnrichParaphrase("A conflicting later value");
        card.EnrichParaphrase(null);
        card.Paraphrase.ShouldBe("made redundant");
        card.Word.ShouldBe("Laid off");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Completion_Events_Keep_Their_Original_Result_After_A_Later_Review(bool isCorrect)
    {
        VocabCard card = VocabCard.Create(Guid.NewGuid(), "word", "A word.", Now);
        ReviewItem review = ReviewItem.ScheduleVocabulary(card, new DateOnly(2026, 11, 28));
        review.RecordReview(isCorrect, Now);
        ReviewEvent completion = ReviewEvent.Create(review, isCorrect, "UTC", "request-one");
        DateOnly originalDue = review.DueDate;
        int originalBox = review.LeitnerBox;
        review.RecordReview(!isCorrect, Now.AddDays(20));
        completion.UserId.ShouldBe(card.UserId);
        completion.ReviewItemId.ShouldBe(review.Id);
        completion.ReviewedAtUtc.ShouldBe(Now);
        completion.IsCorrect.ShouldBe(isCorrect);
        completion.DueDate.ShouldBe(originalDue);
        completion.LeitnerBox.ShouldBe(originalBox);
        completion.IdempotencyKey.ShouldBe("request-one");
    }

    [Fact]
    public void An_Uncompleted_Review_Cannot_Manufacture_A_History_Event()
    {
        VocabCard card = VocabCard.Create(Guid.NewGuid(), "word", "A word.", Now);
        ReviewItem review = ReviewItem.ScheduleVocabulary(card, new DateOnly(2026, 11, 28));
        Should.Throw<DomainException>(() => ReviewEvent.Create(review, true, "UTC", null));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("request-one", true)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    public void Review_Keys_Are_Optional_But_Not_Blank_When_Supplied(string? key, bool valid)
    {
        RecordVocabularyReviewValidator validator = new();
        validator.Validate(new RecordVocabularyReviewCommand(Guid.NewGuid(), true, "UTC", key)).IsValid.ShouldBe(valid);
        validator.Validate(new RecordVocabularyReviewCommand(Guid.NewGuid(), true, "UTC", new string('x', 101))).IsValid.ShouldBeFalse();
    }
}
