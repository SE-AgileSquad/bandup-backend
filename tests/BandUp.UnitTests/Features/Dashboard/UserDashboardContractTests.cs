using System.Text.Json;
using System.Text.Json.Serialization;
using BandUp.Application.Features.Dashboard.User;
using BandUp.Application.Features.Learning;
using BandUp.Application.Features.Learning.CompleteLesson;
using BandUp.Infrastructure;

namespace BandUp.UnitTests.Features.Dashboard;

public sealed class UserDashboardContractTests
{
    [Theory]
    [InlineData("summary-new", typeof(DashboardSummaryDto))]
    [InlineData("summary-active", typeof(DashboardSummaryDto))]
    [InlineData("lesson-incomplete", typeof(LessonDto))]
    [InlineData("lesson-completion", typeof(LessonCompletionDto))]
    [InlineData("reviews-ready", typeof(DashboardReviewsResponse))]
    [InlineData("reviews-ready-history-only", typeof(DashboardReviewsResponse))]
    [InlineData("reviews-empty", typeof(DashboardReviewsResponse))]
    [InlineData("reviews-unavailable", typeof(DashboardReviewsResponse))]
    [InlineData("study-time", typeof(DashboardStudyTimeResponse))]
    [InlineData("reading-trend", typeof(DashboardReadingTrendResponse))]
    [InlineData("reading-trend-empty", typeof(DashboardReadingTrendResponse))]
    [InlineData("reading-accuracy", typeof(DashboardReadingAccuracyResponse))]
    [InlineData("latest-reading", typeof(DashboardLatestReadingResponse))]
    [InlineData("latest-reading-perfect", typeof(DashboardLatestReadingResponse))]
    [InlineData("latest-writing", typeof(DashboardLatestWritingResponse))]
    [InlineData("latest-writing-pending", typeof(DashboardLatestWritingResponse))]
    [InlineData("latest-writing-empty", typeof(DashboardLatestWritingResponse))]
    public void DASH_01_Published_Examples_Match_Application_Wire_Contracts(string name, Type contract)
    {
        string content = Example(name);
        object? value = JsonSerializer.Deserialize(content, contract, JsonSerialization.Options);
        Assert.IsType(contract, value);
        using JsonDocument expected = JsonDocument.Parse(content);
        var wireOptions = new JsonSerializerOptions(JsonSerialization.Options)
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        };
        JsonElement actual = JsonSerializer.SerializeToElement(value, contract, wireOptions);
        Assert.True(JsonElement.DeepEquals(expected.RootElement, actual), name);
    }

    [Fact]
    public void DASH_02_Chart_Gaps_Are_Explicit_Nulls_And_Weeks_Are_Ordered()
    {
        var response = Read<DashboardReadingTrendResponse>("reading-trend");
        DashboardReadingTrendDto trend = response.ReadingTrend.Data!;
        Assert.Equal(DashboardMetricRules.TrendWeeks, trend.Points.Count);
        for (int index = 0; index < trend.Points.Count; index++)
        {
            Assert.Equal(response.Period.StartDate.AddDays(index * 7), trend.Points[index].WeekStart);
        }
        using JsonDocument json = JsonDocument.Parse(Example("reading-trend"));
        JsonElement gap = json.RootElement.GetProperty("readingTrend").GetProperty("data").GetProperty("points")[0];
        Assert.Equal(JsonValueKind.Null, gap.GetProperty("estimatedBand").ValueKind);
        Assert.Equal(JsonValueKind.Null, gap.GetProperty("attemptId").ValueKind);
    }

    [Fact]
    public void DASH_03_Writing_Preview_Preserves_Older_Success_Beside_A_Newer_Queued_Submission()
    {
        var response = Read<DashboardLatestWritingResponse>("latest-writing");
        DashboardLatestWritingDto writing = response.LatestWriting.Data!;
        Assert.NotEqual(writing.LatestSubmission.SubmissionId, writing.LatestSuccessfulFeedback!.SubmissionId);
        Assert.True(writing.LatestSubmission.SubmittedAt > writing.LatestSuccessfulFeedback.CompletedAt);
        Assert.Equal("estimated", writing.LatestSuccessfulFeedback.ScoreLabel);
        using JsonDocument json = JsonDocument.Parse(Example("latest-writing"));
        Assert.DoesNotContain("essayText", PropertyNames(json.RootElement));
        Assert.DoesNotContain("excerpt", PropertyNames(json.RootElement));
        Assert.DoesNotContain("explanation", PropertyNames(json.RootElement));
        Assert.DoesNotContain("summary", PropertyNames(json.RootElement));
    }

    [Fact]
    public void DASH_04_New_Learner_Has_Real_Zero_Counts_And_Unsupported_Tracking_Is_Explicit()
    {
        var response = Read<DashboardSummaryDto>("summary-new");
        Assert.Equal(0, response.CompletedReadingAttempts);
        Assert.Equal(0, response.CompletedLessons);
        Assert.Equal(3, response.WritingCredits.Balance);
        Assert.Equal(DashboardExperienceState.NewLearner, response.ExperienceState);
        Assert.True(response.Capabilities.LessonProgressTracking);
        Assert.True(response.Capabilities.ReviewHistory);
        Assert.False(response.Capabilities.StudyTimeTracking);
        Assert.True(response.Capabilities.ParaphraseReviews);
        Assert.True(response.Capabilities.ReviewSummary);
        Assert.Equal(0, response.MistakesNeedingPracticeCount);
    }

    [Fact]
    public void DASH_05_Empty_And_Unavailable_Are_Distinct_And_Retain_Explicit_Null_Data()
    {
        var empty = Read<DashboardReadingTrendResponse>("reading-trend-empty");
        Assert.Equal(DashboardWidgetState.Empty, empty.ReadingTrend.State);
        Assert.Null(empty.ReadingTrend.Data);
        Assert.Null(empty.ReadingTrend.ReasonCode);
        var unavailable = DashboardWidgetDto<DashboardReadingTrendDto>.Unavailable("TRACKING_NOT_IMPLEMENTED");
        JsonElement json = JsonSerializer.SerializeToElement(unavailable, JsonSerialization.Options);
        Assert.Equal("Unavailable", json.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, json.GetProperty("data").ValueKind);
        Assert.Equal("TRACKING_NOT_IMPLEMENTED", json.GetProperty("reasonCode").GetString());
        Assert.Throws<ArgumentException>(() => new DashboardWidgetDto<object>(DashboardWidgetState.Ready, null));
        Assert.Throws<ArgumentException>(() => new DashboardWidgetDto<object>(DashboardWidgetState.Empty, new()));
        Assert.Throws<ArgumentException>(() => DashboardWidgetDto<object>.Unavailable(" "));
    }

    [Fact]
    public void DASH_06_Reading_Preview_Reuses_Not_Given_Review_Without_Inventing_Evidence()
    {
        var response = Read<DashboardLatestReadingResponse>("latest-reading");
        var mistake = Assert.Single(response.LatestReading.Data!.Mistakes, item => item.CorrectAnswer == "Not Given");
        Assert.False(mistake.IsCorrect);
        Assert.Null(mistake.SelectedAnswer);
        Assert.Null(mistake.EvidenceSentence);
        Assert.NotNull(mistake.UnspecifiedPart);
        Assert.True(response.LatestReading.Data.Mistakes.Count <= DashboardMetricRules.MistakePreviewLimit);
    }

    [Fact]
    public void DASH_07_Widget_Request_Error_Is_Separate_From_Successful_Summary()
    {
        using JsonDocument error = JsonDocument.Parse(Example("reading-trend-error"));
        Assert.Equal(500, error.RootElement.GetProperty("status").GetInt32());
        Assert.Equal("INTERNAL_ERROR", error.RootElement.GetProperty("code").GetString());
        Assert.Equal("/api/dashboard/reading-trend", error.RootElement.GetProperty("instance").GetString());
        Assert.Equal(DashboardExperienceState.Active, Read<DashboardSummaryDto>("summary-active").ExperienceState);
    }

    [Fact]
    public void DASH_17_Accuracy_Example_Reconciles_Totals_And_Per_Type_Percentages()
    {
        var response = Read<DashboardReadingAccuracyResponse>("reading-accuracy");
        DashboardReadingAccuracyDto accuracy = response.ReadingAccuracy.Data!;
        Assert.Equal(accuracy.CorrectAnswers, accuracy.ByQuestionType.Sum(item => item.CorrectAnswers));
        Assert.Equal(accuracy.TotalQuestions, accuracy.ByQuestionType.Sum(item => item.TotalQuestions));
        Assert.Equal(DashboardMetricRules.AccuracyPercent(accuracy.CorrectAnswers, accuracy.TotalQuestions),
            accuracy.AccuracyPercent);
        Assert.All(accuracy.ByQuestionType, item => Assert.Equal(
            DashboardMetricRules.AccuracyPercent(item.CorrectAnswers, item.TotalQuestions), item.AccuracyPercent));
    }

    private static T Read<T>(string name) => JsonSerializer.Deserialize<T>(Example(name), JsonSerialization.Options)!;

    private static string Example(string name)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "BandUp.sln")))
        {
            root = root.Parent;
        }
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root.FullName, "docs", "dashboard", "examples", name + ".json"));
    }

    private static IEnumerable<string> PropertyNames(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty property in element.EnumerateObject())
            {
                yield return property.Name;
                foreach (string nested in PropertyNames(property.Value))
                {
                    yield return nested;
                }
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in element.EnumerateArray())
            {
                foreach (string nested in PropertyNames(item))
                {
                    yield return nested;
                }
            }
        }
    }
}
