using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Dashboard.User;
using BandUp.Application.Features.Dashboard.User.GetDashboardSummary;
using BandUp.Application.Features.Exams;
using BandUp.Application.Features.Exams.Mistakes;
using BandUp.Application.Features.Identity;
using BandUp.Application.Features.Learning;
using BandUp.Application.Features.Reading;
using BandUp.Application.Features.Vocabulary;
using BandUp.Application.Features.Writing;
using BandUp.Domain.Content;
using NSubstitute;
using UserEntity = BandUp.Domain.Identity.User;

namespace BandUp.UnitTests.Features.Dashboard;

public sealed class GetDashboardSummaryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 22, 0, 0, TimeSpan.Zero);
    private readonly ICurrentUser _caller = Substitute.For<ICurrentUser>();
    private readonly IUserRepository _users = Substitute.For<IUserRepository>();
    private readonly ICreditService _credits = Substitute.For<ICreditService>();
    private readonly IAttemptQueries _attempts = Substitute.For<IAttemptQueries>();
    private readonly ILessonQueries _lessons = Substitute.For<ILessonQueries>();
    private readonly IReadingQueries _reading = Substitute.For<IReadingQueries>();
    private readonly IVocabularyStore _vocabulary = Substitute.For<IVocabularyStore>();
    private readonly IWritingSubmissionQueries _writing = Substitute.For<IWritingSubmissionQueries>();
    private readonly UserEntity _learner = UserEntity.Create("dashboard@example.test", "Learner", "hash", Now.AddDays(-1));

    public GetDashboardSummaryTests()
    {
        _caller.IsAuthenticated.Returns(true);
        _caller.UserId.Returns(_learner.Id);
        _users.GetByIdAsync(_learner.Id, Arg.Any<CancellationToken>()).Returns(_learner);
        _credits.GetBalanceAsync(_learner.Id, Arg.Any<CancellationToken>()).Returns(3);
        _attempts.GetDashboardSummaryAsync(_learner.Id, Now, Arg.Any<CancellationToken>())
            .Returns(new AttemptDashboardSummaryDto(0, false, null, null));
        _vocabulary.GetDashboardActivityAsync(_learner.Id, new DateOnly(2026, 12, 2), Now, Arg.Any<CancellationToken>())
            .Returns(new VocabularyDashboardActivityDto(false, false));
        SetLessonProgress(new(0, null, []));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task DASH_20_Anonymous_Missing_And_Inactive_Users_Are_Rejected_Before_Activity_Reads(
        bool authenticated, bool inactive)
    {
        _caller.IsAuthenticated.Returns(authenticated);
        if (inactive)
        {
            _learner.Deactivate();
        }
        else
        {
            _users.GetByIdAsync(_learner.Id, Arg.Any<CancellationToken>()).Returns((UserEntity?)null);
        }
        Result<DashboardSummaryDto> result = await HandleAsync();
        Assert.Equal(ErrorType.Unauthorized, result.Error!.Type);
        await _credits.DidNotReceiveWithAnyArgs().GetBalanceAsync(default, default);
        await _attempts.DidNotReceiveWithAnyArgs().GetDashboardSummaryAsync(default, default, default);
    }

    [Fact]
    public async Task DASH_21_Missing_Account_Is_An_Integrity_Error_And_Zero_Is_A_Real_Balance()
    {
        _credits.GetBalanceAsync(_learner.Id, Arg.Any<CancellationToken>()).Returns((int?)null);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await HandleAsync());
        _credits.GetBalanceAsync(_learner.Id, Arg.Any<CancellationToken>()).Returns(0);
        Assert.Equal(0, (await HandleAsync()).Value.WritingCredits.Balance);
    }

    [Theory]
    [InlineData("reading")]
    [InlineData("vocabulary")]
    [InlineData("writing")]
    [InlineData("lesson")]
    public async Task DASH_22_Each_Recorded_Learning_Source_Can_Make_A_Learner_Active(string source)
    {
        if (source == "reading")
        {
            _attempts.GetDashboardSummaryAsync(_learner.Id, Now, Arg.Any<CancellationToken>())
                .Returns(new AttemptDashboardSummaryDto(0, true, null, null));
        }
        if (source == "vocabulary")
        {
            _vocabulary.GetDashboardActivityAsync(_learner.Id, new DateOnly(2026, 12, 2), Now, Arg.Any<CancellationToken>())
                .Returns(new VocabularyDashboardActivityDto(true, false));
        }
        _writing.HasSubmissionsAsync(_learner.Id, Now, Arg.Any<CancellationToken>()).Returns(source == "writing");
        SetLessonProgress(new(source == "lesson" ? 1 : 0, null, []));
        Assert.Equal(DashboardExperienceState.Active, (await HandleAsync()).Value.ExperienceState);
    }

    [Fact]
    public async Task DASH_23_A_New_Learner_Receives_Only_Available_Content_And_The_Actual_Feature_Flag()
    {
        Guid lessonId = Guid.NewGuid();
        Guid passageId = Guid.NewGuid();
        SetLessonProgress(new(0, new(lessonId, "Lesson", QuestionType.TrueFalseNotGiven, 1), []));
        _reading.FindRecommendedPassageAsync(Now, Arg.Any<CancellationToken>())
            .Returns(new PassageSummaryDto(passageId, "Passage", 1, Now.AddDays(-1), 1));
        DashboardSummaryDto result = (await HandleAsync(true)).Value;
        Assert.Equal(DashboardExperienceState.NewLearner, result.ExperienceState);
        Assert.Equal(_learner.Id, result.Learner.Id);
        Assert.Equal(new DateOnly(2026, 12, 2), result.Context.Today);
        Assert.Equal(new DashboardCapabilitiesDto(true, false, false, false, true), result.Capabilities);
        Assert.Equal(0, result.CompletedLessons);
        var recommendation = new LessonRecommendationDto(lessonId, QuestionType.TrueFalseNotGiven, null,
            LessonRecommendationAction.Learn, LessonRecommendationReason.StarterFallback, false);
        Assert.Equal(new DashboardSuggestedLessonDto(lessonId, "Lesson", DashboardLessonReason.Starter)
            { Recommendation = recommendation }, result.SuggestedLesson);
        Assert.Collection(result.NextActions,
            action => Assert.Equal(new DashboardNextActionDto(DashboardActionKind.StartLesson, "Lesson", lessonId)
                { Recommendation = recommendation }, action),
            action => Assert.Equal(new(DashboardActionKind.StartReading, "Passage", passageId), action));
    }

    [Fact]
    public async Task DASH_24_Next_Actions_Preserve_Priority_And_Stop_At_Three()
    {
        Guid running = Guid.NewGuid();
        Guid finished = Guid.NewGuid();
        Guid lesson = Guid.NewGuid();
        _attempts.GetDashboardSummaryAsync(_learner.Id, Now, Arg.Any<CancellationToken>())
            .Returns(new AttemptDashboardSummaryDto(7, true, new(running, "Running"), new(finished, "Finished")));
        _vocabulary.GetDashboardActivityAsync(_learner.Id, new DateOnly(2026, 12, 2), Now, Arg.Any<CancellationToken>())
            .Returns(new VocabularyDashboardActivityDto(true, true));
        SetLessonProgress(new(1, new(lesson, "Lesson", QuestionType.TrueFalseNotGiven, 1), []));
        DashboardSummaryDto result = (await HandleAsync()).Value;
        Assert.Equal(7, result.CompletedReadingAttempts);
        Assert.Collection(result.NextActions,
            action => Assert.Equal(new(DashboardActionKind.ResumeReading, "Running", running), action),
            action => Assert.Equal(new(DashboardActionKind.ReviewVocabulary, "Review due vocabulary"), action),
            action => Assert.Equal(new(DashboardActionKind.ReviewReadingResult, "Finished", finished), action));
        Assert.Equal(lesson, result.SuggestedLesson!.LessonId);
        await _reading.DidNotReceiveWithAnyArgs().FindRecommendedPassageAsync(default, default);
    }

    [Fact]
    public async Task Review_Queues_And_Mistakes_Respect_The_Action_Limit()
    {
        var reviews = Substitute.For<IVocabularyDashboardQueries>();
        var mistakes = Substitute.For<IMistakeStore>();
        reviews.CountDueParaphrasesAsync(_learner.Id, Now, Arg.Any<CancellationToken>()).Returns(2);
        mistakes.CountNeedingPracticeAsync(_learner.Id, Arg.Any<CancellationToken>()).Returns(4);
        _vocabulary.GetDashboardActivityAsync(_learner.Id, new DateOnly(2026, 12, 2), Now, Arg.Any<CancellationToken>())
            .Returns(new VocabularyDashboardActivityDto(true, true));
        SetLessonProgress(new(0, new(Guid.NewGuid(), "Lesson", QuestionType.TrueFalseNotGiven, 1), []));

        var result = (await HandleAsync(reviews: reviews, mistakes: mistakes)).Value;
        Assert.True(result.Capabilities.ReviewSummary);
        Assert.False(result.Capabilities.ReviewHistory);
        Assert.Equal(4, result.MistakesNeedingPracticeCount);
        Assert.Equal(new[] { DashboardActionKind.ReviewParaphrases, DashboardActionKind.ReviewVocabulary,
            DashboardActionKind.PracticeMistakes }, result.NextActions.Select(action => action.Kind));
        Assert.NotNull(result.SuggestedLesson);
    }

    [Fact]
    public async Task DASH_25_Empty_Catalog_Produces_No_Fabricated_Actions()
    {
        DashboardSummaryDto result = (await HandleAsync()).Value;
        Assert.Empty(result.NextActions);
        Assert.Null(result.SuggestedLesson);
        Assert.Equal(DashboardExperienceState.NewLearner, result.ExperienceState);
        Assert.False(result.Capabilities.WritingSubmissionEnabled);
    }

    private void SetLessonProgress(LessonDashboardProgressDto progress) =>
        _lessons.GetDashboardProgressAsync(_learner.Id, Now, Arg.Any<IReadOnlyCollection<QuestionType>>(),
            Arg.Any<CancellationToken>()).Returns(progress);

    private Task<Result<DashboardSummaryDto>> HandleAsync(bool writingEnabled = false,
        IVocabularyDashboardQueries? reviews = null, IMistakeStore? mistakes = null) =>
        new GetDashboardSummaryHandler(_caller, _users, _credits, _attempts, _lessons,
            _reading, _vocabulary, _writing, new(writingEnabled), reviews, mistakes)
            .HandleAsync(new(DashboardCalendar.Create("Asia/Tehran", Now).Value), TestContext.Current.CancellationToken);
}
