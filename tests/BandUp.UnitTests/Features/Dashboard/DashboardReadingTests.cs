using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Dashboard.User;
using BandUp.Application.Features.Exams;
using BandUp.Application.Features.Exams.GetAttemptResult;
using BandUp.Application.Features.Identity;
using BandUp.Domain.Content;
using NSubstitute;

namespace BandUp.UnitTests.Features.Dashboard;

public sealed class DashboardReadingTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
    private readonly Guid _owner = Guid.NewGuid();
    private readonly ICurrentUser _caller = Substitute.For<ICurrentUser>();
    private readonly IUserRepository _users = Substitute.For<IUserRepository>();
    private readonly IExamDashboardQueries _exams = Substitute.For<IExamDashboardQueries>();
    private readonly IDispatcher _dispatcher = Substitute.For<IDispatcher>();
    private static DashboardCalendar Calendar => DashboardCalendar.Create("Asia/Tehran", Now).Value;

    public DashboardReadingTests()
    {
        _caller.IsAuthenticated.Returns(true);
        _caller.UserId.Returns(_owner);
        _users.IsActiveAsync(_owner, Arg.Any<CancellationToken>()).Returns(true);
        _exams.GetTrendAsync(_owner, Arg.Any<IReadOnlyList<ExamDashboardWeek>>(), Now, Arg.Any<CancellationToken>())
            .Returns(new ExamDashboardTrendDto(null, []));
        _exams.GetAccuracyAsync(_owner, Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), Now, Arg.Any<CancellationToken>())
            .Returns(new ExamDashboardAccuracyDto(0, 0, []));
    }

    [Theory]
    [InlineData("trend", false)]
    [InlineData("accuracy", false)]
    [InlineData("latest", false)]
    [InlineData("trend", true)]
    [InlineData("accuracy", true)]
    [InlineData("latest", true)]
    public async Task DASH_40_Anonymous_And_Inactive_Reads_Stop_Before_Exam_Queries(string widget, bool inactive)
    {
        _caller.IsAuthenticated.Returns(inactive);
        _users.IsActiveAsync(_owner, Arg.Any<CancellationToken>()).Returns(false);
        Result result = widget switch
        {
            "trend" => await Handler().HandleAsync(new GetDashboardReadingTrendQuery(Calendar), Ct),
            "accuracy" => await Handler().HandleAsync(new GetDashboardReadingAccuracyQuery(Calendar), Ct),
            _ => await Handler().HandleAsync(new GetDashboardLatestReadingQuery(Calendar), Ct),
        };
        Assert.Equal(ErrorType.Unauthorized, result.Error!.Type);
        Assert.Empty(_exams.ReceivedCalls());
        Assert.Empty(_dispatcher.ReceivedCalls());
    }

    [Fact]
    public async Task DASH_41_Empty_Results_Stay_Empty_Without_Manufactured_Statistics()
    {
        var trend = await Handler().HandleAsync(new GetDashboardReadingTrendQuery(Calendar), Ct);
        var accuracy = await Handler().HandleAsync(new GetDashboardReadingAccuracyQuery(Calendar), Ct);
        var latest = await Handler().HandleAsync(new GetDashboardLatestReadingQuery(Calendar), Ct);
        Assert.Equal(DashboardWidgetState.Empty, trend.Value.ReadingTrend.State);
        Assert.Equal(DashboardWidgetState.Empty, accuracy.Value.ReadingAccuracy.State);
        Assert.Equal(DashboardWidgetState.Empty, latest.Value.LatestReading.State);
        Assert.Null(trend.Value.ReadingTrend.Data);
        Assert.Null(accuracy.Value.ReadingAccuracy.Data);
        Assert.Null(latest.Value.LatestReading.Data);
    }

    [Fact]
    public async Task DASH_42_Accuracy_Uses_Stored_Weighted_Totals_And_Stable_Type_Order()
    {
        _exams.GetAccuracyAsync(_owner, Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), Now, Arg.Any<CancellationToken>())
            .Returns(new ExamDashboardAccuracyDto(9, 12,
                [new(QuestionType.SentenceCompletion, 4, 4), new(QuestionType.TrueFalseNotGiven, 5, 8)]));
        var result = await Handler().HandleAsync(new GetDashboardReadingAccuracyQuery(Calendar), Ct);
        DashboardReadingAccuracyDto data = result.Value.ReadingAccuracy.Data!;
        Assert.Equal(75m, data.AccuracyPercent);
        Assert.Collection(data.ByQuestionType,
            row => Assert.Equal(new(QuestionType.TrueFalseNotGiven, 5, 8, 62.5m), row),
            row => Assert.Equal(new(QuestionType.SentenceCompletion, 4, 4, 100m), row));
        var bounds = Calendar.UtcBounds(Calendar.AccuracyPeriod);
        await _exams.Received().GetAccuracyAsync(_owner, bounds.StartInclusive, bounds.EndExclusive, Now, Ct);
    }

    [Fact]
    public async Task DASH_43_Zero_Correct_Is_Ready_And_An_Unpractised_Type_Has_Null_Accuracy()
    {
        _exams.GetAccuracyAsync(_owner, Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), Now, Arg.Any<CancellationToken>())
            .Returns(new ExamDashboardAccuracyDto(0, 2, [new(QuestionType.SentenceCompletion, 0, 2)]));
        var result = await Handler().HandleAsync(new GetDashboardReadingAccuracyQuery(Calendar), Ct);
        Assert.Equal(DashboardWidgetState.Ready, result.Value.ReadingAccuracy.State);
        Assert.Equal(0m, result.Value.ReadingAccuracy.Data!.AccuracyPercent);
        Assert.Null(result.Value.ReadingAccuracy.Data.ByQuestionType[0].AccuracyPercent);
    }

    [Fact]
    public async Task DASH_44_Inconsistent_Type_Totals_Are_An_Error_Instead_Of_Misleading_Accuracy()
    {
        _exams.GetAccuracyAsync(_owner, Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), Now, Arg.Any<CancellationToken>())
            .Returns(new ExamDashboardAccuracyDto(1, 2, [new(QuestionType.SentenceCompletion, 1, 1)]));
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await Handler().HandleAsync(new GetDashboardReadingAccuracyQuery(Calendar), Ct));
    }

    [Fact]
    public async Task DASH_45_An_Old_Latest_Band_Does_Not_Fill_Empty_Weeks()
    {
        Guid id = Guid.NewGuid();
        ExamDashboardWeeklyBandDto[] weeks = [.. Enumerable.Range(0, DashboardMetricRules.TrendWeeks)
            .Select(index => new ExamDashboardWeeklyBandDto(Calendar.TrendPeriod.StartDate.AddDays(index * 7), null, null))];
        _exams.GetTrendAsync(_owner, Arg.Any<IReadOnlyList<ExamDashboardWeek>>(), Now, Ct)
            .Returns(new ExamDashboardTrendDto(new(id, Now.AddDays(-90), 6.5m), weeks));
        var result = await Handler().HandleAsync(new GetDashboardReadingTrendQuery(Calendar), Ct);
        DashboardReadingTrendDto data = result.Value.ReadingTrend.Data!;
        Assert.Equal(id, data.LatestAttemptId);
        Assert.Equal(6.5m, data.LatestEstimatedBand);
        Assert.Equal(8, data.Points.Count);
        Assert.All(data.Points, point => { Assert.Null(point.EstimatedBand); Assert.Null(point.AttemptId); });
    }

    [Fact]
    public async Task DASH_46_Latest_Reading_Reuses_Result_Guards_And_Selects_Three_Ordered_Mistakes()
    {
        Guid id = Guid.NewGuid();
        _exams.FindLatestSubmittedIdAsync(_owner, Now, Ct).Returns(id);
        QuestionResultDto[] questions = [.. new[] { 4, 2, 1, 3 }.Select(order =>
            new QuestionResultDto(Guid.NewGuid(), QuestionType.SentenceCompletion, "Prompt", order, null,
                false, "Answer", "Explanation", "Evidence", null, null, []))];
        _dispatcher.QueryAsync<GetAttemptResultQuery, AttemptResultDto>(new(id), Ct)
            .Returns(Result<AttemptResultDto>.Success(new(id, Guid.NewGuid(), "Passage", 7, 10, 6.5m,
                Now.AddDays(-50), 60, 1200, questions, "Original passage text.", 1)));
        var result = await Handler().HandleAsync(new GetDashboardLatestReadingQuery(Calendar), Ct);
        DashboardLatestReadingDto data = result.Value.LatestReading.Data!;
        Assert.Equal(7, data.RawScore);
        Assert.Equal(6.5m, data.EstimatedBand);
        Assert.Equal(new[] { 1, 2, 3 }, data.Mistakes.Select(question => question.SortOrder));
        await _dispatcher.Received().QueryAsync<GetAttemptResultQuery, AttemptResultDto>(new(id), Ct);
    }

    [Fact]
    public async Task DASH_47_A_Result_Ownership_Failure_Is_Propagated_Without_A_Preview()
    {
        Guid id = Guid.NewGuid();
        Error error = ExamErrors.AttemptNotFound();
        _exams.FindLatestSubmittedIdAsync(_owner, Now, Ct).Returns(id);
        _dispatcher.QueryAsync<GetAttemptResultQuery, AttemptResultDto>(new(id), Ct)
            .Returns(Result<AttemptResultDto>.Failure(error));
        var result = await Handler().HandleAsync(new GetDashboardLatestReadingQuery(Calendar), Ct);
        Assert.True(result.IsFailure);
        Assert.Same(error, result.Error);
    }

    private ReadDashboardReadingHandler Handler() => new(_caller, _users, _exams, _dispatcher);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
}
