using BandUp.Domain.Listening;
using Shouldly;

namespace BandUp.UnitTests.Features.Listening;

public sealed class ListeningAnswerTextTests
{
    [Theory]
    [InlineData("3", 0, 1, true)]
    [InlineData("three", 0, 1, false)]
    [InlineData("£3", 0, 1, false)]
    [InlineData("9:30", 0, 1, true)]
    [InlineData("well-being", 1, 0, true)]
    [InlineData("30 minutes", 1, 1, true)]
    [InlineData("30 minutes", 1, 0, false)]
    [InlineData("1 2", 0, 1, false)]
    [InlineData("   ", 1, 1, false)]
    [InlineData("library", 0, 0, false)]
    [InlineData("library", 4, 0, false)]
    public void LST_00_SentenceCompletion_Enforces_Independent_Word_And_Number_Limits(
        string answer, int words, int numbers, bool expected) =>
        ListeningAnswerText.IsWithinLimit(answer, words, numbers).ShouldBe(expected);

    [Theory]
    [InlineData(" The   LIBRARY ", true)]
    [InlineData("library", true)]
    [InlineData("libary", false)]
    [InlineData("library.", false)]
    [InlineData("public library", false)]
    [InlineData("", false)]
    public void LST_00_Text_Answers_Match_Only_Configured_Keys_After_Normalization(string answer, bool expected) =>
        ListeningAnswerText.MatchesAcceptedAnswer(answer, ["the library", "library"], 2, 0).ShouldBe(expected);

    [Fact]
    public void LST_00_A_Configured_Key_Cannot_Bypass_The_Word_Or_Number_Limit() =>
        ListeningAnswerText.MatchesAcceptedAnswer("three", ["3", "three"], 0, 1).ShouldBeFalse();
}
