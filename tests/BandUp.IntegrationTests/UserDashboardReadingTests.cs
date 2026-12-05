using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BandUp.Application.Features.Dashboard.User;
using BandUp.Application.Features.Exams;
using BandUp.Domain.Content;
using BandUp.Domain.Exams;
using BandUp.Domain.Learning;
using BandUp.Domain.Vocabulary;
using BandUp.Infrastructure;
using BandUp.Infrastructure.Persistence;
using BandUp.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace BandUp.IntegrationTests;

public sealed partial class UserDashboardTests
{
    private static readonly string[] ReadingWidgets = ["reading-trend", "reading-accuracy", "latest-reading"];

    [Fact]
    public async Task DASH_50_Empty_Widgets_Are_Explicit()
    {
        var user = await SeedUserAsync();
        await using BandUpApiFactory factory = Factory();
        using HttpClient client = Client(factory, user);
        foreach (string widget in ReadingWidgets)
        {
            using HttpResponseMessage response = await client.GetAsync("/api/dashboard/" + widget, Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(response.Headers.CacheControl!.NoStore);
            using JsonDocument json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
            string key = widget switch { "reading-trend" => "readingTrend", "reading-accuracy" => "readingAccuracy", _ => "latestReading" };
            Assert.Equal("Empty", json.RootElement.GetProperty(key).GetProperty("state").GetString());
            Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty(key).GetProperty("data").ValueKind);
            if (widget == "reading-trend")
            {
                AssertExampleShape("reading-trend-empty", json.RootElement);
            }
        }
    }

    [Fact]
    public async Task DASH_51_Accuracy_Is_Weighted_Includes_Unanswered_And_Respects_Owner_And_Local_Cutoff()
    {
        var owner = await SeedUserAsync(createdAt: _now.AddYears(-1));
        var other = await SeedUserAsync(createdAt: _now.AddYears(-1));
        DashboardCalendar calendar = DashboardCalendar.Create("Asia/Tehran", _now).Value;
        var bounds = calendar.UtcBounds(calendar.AccuracyPeriod);
        await using BandUpDbContext db = Db();
        Passage large = ReadingPassage(owner.Id, 10, 4);
        Passage small = ReadingPassage(owner.Id, 2, 1);
        Passage ignored = ReadingPassage(owner.Id, 1);
        db.AddRange(large, small, ignored);
        // The large test includes one explicit wrong answer and one absent answer; the small test has one absent answer.
        db.AddRange(Scored(owner.Id, large, bounds.StartInclusive, 8, explicitWrong: true),
            Scored(owner.Id, small, _now.AddMinutes(-1), 1),
            Scored(owner.Id, ignored, bounds.StartInclusive.AddTicks(-10), 1),
            Scored(owner.Id, ignored, _now.AddDays(1), 1),
            Scored(other.Id, large, _now.AddMinutes(-1), 10));
        large.Archive();
        await db.SaveChangesAsync(Ct);
        await using BandUpApiFactory factory = Factory();
        using HttpClient client = Client(factory, owner);
        var response = await ReadingAsync<DashboardReadingAccuracyResponse>(
            client, "reading-accuracy", "Asia/Tehran", "reading-accuracy");
        DashboardReadingAccuracyDto accuracy = response.ReadingAccuracy.Data!;
        Assert.Equal(9, accuracy.CorrectAnswers);
        Assert.Equal(12, accuracy.TotalQuestions);
        Assert.Equal(75m, accuracy.AccuracyPercent);
        Assert.Equal(calendar.AccuracyPeriod, response.Period);
        Assert.Collection(accuracy.ByQuestionType,
            row => Assert.Equal(new(QuestionType.TrueFalseNotGiven, 5, 5, 100m), row),
            row => Assert.Equal(new(QuestionType.SentenceCompletion, 4, 7, 57.1m), row));
    }

    [Fact]
    public async Task DASH_52_Trend_Returns_Eight_Gaps_Then_Local_Weeks_And_Stable_Latest_Tie_Breaks()
    {
        var owner = await SeedUserAsync(createdAt: _now.AddYears(-1));
        var other = await SeedUserAsync(createdAt: _now.AddYears(-1));
        DashboardCalendar calendar = DashboardCalendar.Create("Asia/Tehran", _now).Value;
        await using BandUpDbContext db = Db();
        Passage passage = ReadingPassage(owner.Id, 2);
        Attempt old = Scored(owner.Id, passage, _now.AddDays(-100), 1);
        db.AddRange(passage, old);
        await db.SaveChangesAsync(Ct);
        await using BandUpApiFactory factory = Factory();
        using HttpClient client = Client(factory, owner);
        var initial = await ReadingAsync<DashboardReadingTrendResponse>(client, "reading-trend", "Asia/Tehran");
        Assert.Equal(old.Id, initial.ReadingTrend.Data!.LatestAttemptId);
        Assert.Equal(8, initial.ReadingTrend.Data.Points.Count);
        Assert.All(initial.ReadingTrend.Data.Points, point => Assert.Null(point.EstimatedBand));

        DateOnly lastMonday = calendar.TrendPeriod.EndDateExclusive.AddDays(-14);
        DateTimeOffset boundary = calendar.UtcBounds(new(lastMonday, lastMonday.AddDays(7))).StartInclusive.AddMinutes(30);
        Attempt first = Attempt.Start(owner.Id, passage.Id, boundary.AddMinutes(-1), TimeSpan.FromMinutes(20));
        Attempt second = Attempt.Start(owner.Id, passage.Id, boundary.AddMinutes(-1), TimeSpan.FromMinutes(20));
        Attempt newest = first.Id.CompareTo(second.Id) > 0 ? first : second;
        Grade(first, passage, boundary, first == newest ? 0 : 2);
        Grade(second, passage, boundary, second == newest ? 0 : 2);
        db.AddRange(first, second, Scored(other.Id, passage, _now.AddMinutes(-1), 2),
            Scored(owner.Id, passage, _now.AddDays(1), 2));
        await db.SaveChangesAsync(Ct);
        var local = await ReadingAsync<DashboardReadingTrendResponse>(client, "reading-trend", "Asia/Tehran");
        Assert.Equal(newest.Id, local.ReadingTrend.Data!.LatestAttemptId);
        Assert.Equal(newest.ApproxBand, local.ReadingTrend.Data.LatestEstimatedBand);
        Assert.Equal(newest.Id, local.ReadingTrend.Data.Points[^2].AttemptId);
        Assert.Equal(8, local.ReadingTrend.Data.Points.Count);
        Assert.All(local.ReadingTrend.Data.Points.Where(point => point.WeekStart != lastMonday), point => Assert.Null(point.AttemptId));
        var utc = await ReadingAsync<DashboardReadingTrendResponse>(client, "reading-trend");
        Assert.Equal(newest.Id, utc.ReadingTrend.Data!.Points[^3].AttemptId);
        Assert.Null(utc.ReadingTrend.Data.Points[^1].AttemptId);
    }

    [Fact]
    public async Task DASH_53_Latest_Preview_Matches_Full_Result_Evidence_Lessons_And_Approved_Paraphrases()
    {
        var owner = await SeedUserAsync(createdAt: _now.AddYears(-1));
        var other = await SeedUserAsync();
        await using BandUpDbContext db = Db();
        Passage passage = ReadingPassage(owner.Id, 5, 1, notGiven: true);
        DateTimeOffset submittedAt = _now.AddDays(-50);
        Attempt submitted = Attempt.Start(owner.Id, passage.Id, submittedAt.AddMinutes(-1), TimeSpan.FromMinutes(20));
        submitted.SaveAnswer(passage.Questions[1].Id, "wrong", submitted.StartedAt);
        submitted.SaveAnswer(passage.Questions[2].Id, "also wrong", submitted.StartedAt);
        Grade(submitted, passage, submittedAt, 0);
        Attempt running = Attempt.Start(owner.Id, passage.Id, _now.AddMinutes(-1), TimeSpan.FromMinutes(20));
        Lesson lesson = Lesson.CreateDraft("Not Given", "Body", QuestionType.TrueFalseNotGiven, 1);
        lesson.AddExample("Evidence", "Equivalent", 1);
        lesson.Publish();
        ParaphrasePair approved = ParaphrasePair.CreateDraft("A word appears here.", "A word is present.", owner.Id,
            passage.Questions[1].Id);
        approved.Approve();
        ParaphrasePair draft = ParaphrasePair.CreateDraft("Draft", "Draft equivalent", owner.Id, passage.Questions[1].Id);
        db.AddRange(passage, submitted, running, lesson, LessonMap.Create(lesson), approved, draft);
        await db.SaveChangesAsync(Ct);
        await db.Questions.Where(question => question.PassageId == passage.Id && question.Type == lesson.QuestionType)
            .ExecuteUpdateAsync(setters => setters.SetProperty(question => question.LessonId, lesson.Id), Ct);
        await db.SaveChangesAsync(Ct);
        passage.Archive();
        await db.SaveChangesAsync(Ct);
        await using BandUpApiFactory factory = Factory();
        using HttpClient client = Client(factory, owner);
        var latest = await ReadingAsync<DashboardLatestReadingResponse>(client, "latest-reading", example: "latest-reading");
        DashboardLatestReadingDto preview = latest.LatestReading.Data!;
        Assert.Equal(submitted.Id, preview.AttemptId);
        Assert.Equal(submitted.RawScore, preview.RawScore);
        Assert.Equal(3, preview.Mistakes.Count);
        Assert.Null(preview.Mistakes[0].SelectedAnswer);
        Assert.Null(preview.Mistakes[0].EvidenceSentence);
        Assert.Equal("during winter", preview.Mistakes[0].UnspecifiedPart);
        Assert.Equal(lesson.Id, preview.Mistakes[0].RelatedLessonId);
        Assert.Equal("A word appears here.", preview.Mistakes[1].EvidenceSentence);
        Assert.Equal(approved.EquivalentSentence, Assert.Single(preview.Mistakes[1].ParaphrasePairs).EquivalentSentence);
        using HttpResponseMessage fullResponse = await client.GetAsync($"/api/attempts/{submitted.Id}/result", Ct);
        fullResponse.EnsureSuccessStatusCode();
        var full = (await fullResponse.Content.ReadFromJsonAsync<AttemptResultDto>(JsonSerialization.Options, Ct))!;
        Assert.Equal(passage.Body, full.PassageBody);
        Assert.Equal(passage.Version, full.PassageVersion);
        JsonElement expected = JsonSerializer.SerializeToElement(full.Questions.Where(question => !question.IsCorrect)
            .OrderBy(question => question.SortOrder).ThenBy(question => question.QuestionId).Take(3), JsonSerialization.Options);
        Assert.True(JsonElement.DeepEquals(expected, JsonSerializer.SerializeToElement(preview.Mistakes, JsonSerialization.Options)));
        using HttpClient foreignClient = Client(factory, other);
        Assert.Equal(DashboardWidgetState.Empty,
            (await ReadingAsync<DashboardLatestReadingResponse>(foreignClient, "latest-reading")).LatestReading.State);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DASH_54_Perfect_And_Zero_Scores_Are_Ready_With_An_Unpractised_Type_Null(bool correct)
    {
        var user = await SeedUserAsync();
        await using BandUpDbContext db = Db();
        Passage passage = ReadingPassage(user.Id, 2);
        db.AddRange(passage, Scored(user.Id, passage, _now.AddMinutes(-1), correct ? 2 : 0));
        await db.SaveChangesAsync(Ct);
        await using BandUpApiFactory factory = Factory();
        using HttpClient client = Client(factory, user);
        var accuracy = await ReadingAsync<DashboardReadingAccuracyResponse>(client, "reading-accuracy");
        Assert.Equal(DashboardWidgetState.Ready, accuracy.ReadingAccuracy.State);
        Assert.Equal(correct ? 100m : 0m, accuracy.ReadingAccuracy.Data!.AccuracyPercent);
        Assert.Null(accuracy.ReadingAccuracy.Data.ByQuestionType[0].AccuracyPercent);
        var latest = await ReadingAsync<DashboardLatestReadingResponse>(client, "latest-reading");
        Assert.Equal(correct ? 0 : 2, latest.LatestReading.Data!.Mistakes.Count);
    }

    [Theory]
    [InlineData("reading-trend")]
    [InlineData("reading-accuracy")]
    [InlineData("latest-reading")]
    public async Task DASH_55_Each_Widget_Finalizes_Only_The_Owners_Overdue_Saved_Answers_Once(string widget)
    {
        var owner = await SeedUserAsync();
        var other = await SeedUserAsync();
        await using BandUpDbContext db = Db();
        Passage passage = ReadingPassage(owner.Id, 2);
        Attempt due = Attempt.Start(owner.Id, passage.Id, _now.AddHours(-1), TimeSpan.FromMinutes(20));
        due.SaveAnswer(passage.Questions[0].Id, "word", due.StartedAt.AddMinutes(1));
        Attempt foreign = Attempt.Start(other.Id, passage.Id, _now.AddHours(-1), TimeSpan.FromMinutes(20));
        foreign.SaveAnswer(passage.Questions[0].Id, "word", foreign.StartedAt.AddMinutes(1));
        db.AddRange(passage, due, foreign);
        await db.SaveChangesAsync(Ct);
        await using BandUpApiFactory factory = Factory();
        using HttpClient client = Client(factory, owner);
        for (int repeat = 0; repeat < 2; repeat++)
        {
            using HttpResponseMessage response = await client.GetAsync("/api/dashboard/" + widget, Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        await db.Entry(due).ReloadAsync(Ct);
        await db.Entry(foreign).ReloadAsync(Ct);
        Assert.Equal(AttemptStatus.Submitted, due.Status);
        Assert.Equal(1, due.RawScore);
        Assert.Equal(2, due.TotalQuestions);
        Assert.Equal(due.ExpiresAt, due.SubmittedAt);
        Assert.Equal(AttemptStatus.InProgress, foreign.Status);
        Assert.Equal(1, (await SummaryAsync(client)).CompletedReadingAttempts);
    }

    [Fact]
    public async Task DASH_56_Invalid_And_Anonymous_Widget_Requests_Never_Close_An_Attempt()
    {
        var owner = await SeedUserAsync();
        await using BandUpDbContext db = Db();
        Passage passage = ReadingPassage(owner.Id, 1);
        Attempt due = Attempt.Start(owner.Id, passage.Id, _now.AddHours(-1), TimeSpan.FromMinutes(20));
        db.AddRange(passage, due);
        await db.SaveChangesAsync(Ct);
        await using BandUpApiFactory factory = Factory();
        using HttpClient client = Client(factory, owner);
        using HttpClient anonymous = factory.CreateClient();
        foreach (string widget in ReadingWidgets)
        {
            using HttpResponseMessage noSession = await anonymous.GetAsync("/api/dashboard/" + widget, Ct);
            Assert.Equal(HttpStatusCode.Unauthorized, noSession.StatusCode);
            Assert.True(noSession.Headers.CacheControl!.NoStore);
            foreach (string query in new[] { "?timeZone=", "?timeZone=Unknown%2FZone", "?timeZone=UTC&timeZone=UTC", "?userId=bad" })
            {
                using HttpResponseMessage invalid = await client.GetAsync("/api/dashboard/" + widget + query, Ct);
                Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
                Assert.True(invalid.Headers.CacheControl!.NoStore);
            }
        }
        await db.Entry(due).ReloadAsync(Ct);
        Assert.Equal(AttemptStatus.InProgress, due.Status);
    }

    [Fact]
    public async Task DASH_57_Active_Widgets_Stay_Available_And_A_Failed_Trend_Recovers_On_Retry()
    {
        var user = await SeedUserAsync();
        await using BandUpDbContext db = Db();
        Passage passage = ReadingPassage(user.Id, 2);
        DashboardCalendar calendar = DashboardCalendar.Create("Asia/Tehran", _now).Value;
        DateOnly currentWeek = calendar.TrendPeriod.EndDateExclusive.AddDays(-7);
        DateTimeOffset PreviousWeek(int weeksAgo)
        {
            DateOnly start = currentWeek.AddDays(-7 * weeksAgo);
            return calendar.UtcBounds(new(start, start.AddDays(7))).StartInclusive.AddHours(12);
        }
        Attempt latest = Scored(user.Id, passage, _now, 1);
        VocabCard card = VocabCard.Create(user.Id, "word", "A word.", _now.AddDays(-3));
        db.AddRange(passage, latest, Scored(user.Id, passage, PreviousWeek(1), 1),
            Scored(user.Id, passage, PreviousWeek(2), 1), card,
            ReviewItem.ScheduleVocabulary(card, calendar.Context.Today.AddDays(-2)));
        passage.Archive();
        await db.SaveChangesAsync(Ct);
        var failOnce = new FailingWeeklyBandsInterceptor();
        await using BandUpApiFactory factory = Factory(configure: services =>
            services.AddDbContext<BandUpDbContext>(options => options.AddInterceptors(failOnce)));
        using HttpClient client = Client(factory, user);
        using HttpResponseMessage failed = await client.GetAsync("/api/dashboard/reading-trend" + TehranQuery, Ct);
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        Assert.True(failed.Headers.CacheControl!.NoStore);
        string body = await failed.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain("private-query-details", body);
        using JsonDocument json = JsonDocument.Parse(body);
        AssertExampleShape("reading-trend-error", json.RootElement);
        Assert.Equal("INTERNAL_ERROR", json.RootElement.GetProperty("code").GetString());
        Assert.Equal(failed.Headers.GetValues("X-Request-Id").Single(), json.RootElement.GetProperty("traceId").GetString());
        DashboardSummaryDto summary = await SummaryAsync(client, Url + TehranQuery, "summary-active");
        Assert.Equal(3, summary.CompletedReadingAttempts);
        Assert.Equal(50m, (await ReadingAsync<DashboardReadingAccuracyResponse>(client, "reading-accuracy", "Asia/Tehran"))
            .ReadingAccuracy.Data!.AccuracyPercent);
        var recovered = await ReadingAsync<DashboardReadingTrendResponse>(client, "reading-trend", "Asia/Tehran", "reading-trend");
        Assert.Equal(DashboardWidgetState.Ready, recovered.ReadingTrend.State);
        Assert.Equal(latest.Id, recovered.ReadingTrend.Data!.LatestAttemptId);
        Assert.Equal(latest.Id, recovered.ReadingTrend.Data.Points[^1].AttemptId);
    }

    private Passage ReadingPassage(Guid author, int count, int tfng = 0, bool notGiven = false)
    {
        Passage passage = Passage.CreateDraft("Reading dashboard passage", "A word appears here. Birds build nests.",
            "Original", "Original", author);
        for (int index = 0; index < count; index++)
        {
            QuestionType type = index < tfng ? QuestionType.TrueFalseNotGiven : QuestionType.SentenceCompletion;
            Question question = passage.AddQuestion(type, $"Question {index + 1}", index + 1);
            bool missingInformation = notGiven && type == QuestionType.TrueFalseNotGiven;
            question.SetAnswerKey(type == QuestionType.SentenceCompletion ? "word" : missingInformation ? "Not Given" : "True");
            question.SetExplanation("Explanation", missingInformation ? null : "A word appears here.",
                unspecifiedPart: missingInformation ? "during winter" : null);
            question.VerifyAnswerKey(author, _now.AddYears(-1));
        }
        passage.Publish(_now.AddYears(-1));
        return passage;
    }

    private static Attempt Scored(Guid owner, Passage passage, DateTimeOffset at, int correct, bool explicitWrong = false)
    {
        Attempt attempt = Attempt.Start(owner, passage.Id, at.AddMinutes(-1), TimeSpan.FromMinutes(20));
        Grade(attempt, passage, at, correct, explicitWrong);
        return attempt;
    }

    private static void Grade(Attempt attempt, Passage passage, DateTimeOffset at, int correct, bool explicitWrong = false)
    {
        ScoringKey[] keys = [.. passage.Questions.Select(question => new ScoringKey(question.Id, question.Type,
            question.AnswerKey!.CorrectAnswer, []))];
        SubmittedAnswer[] answers = [.. keys.Take(correct).Select(key => new SubmittedAnswer(key.QuestionId, key.CorrectAnswer))];
        if (explicitWrong)
        {
            answers = [.. answers, new(keys[correct].QuestionId, "wrong")];
        }
        attempt.Submit(answers, keys, Guid.NewGuid().ToString(), at);
    }

    private static async Task<T> ReadingAsync<T>(
        HttpClient client, string widget, string? timeZone = null, string? example = null)
    {
        using HttpResponseMessage response = await client.GetAsync("/api/dashboard/" + widget +
            (timeZone is null ? "" : "?timeZone=" + Uri.EscapeDataString(timeZone)), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl!.NoStore);
        return await ReadExampleAsync<T>(response, example);
    }

    private sealed class FailingWeeklyBandsInterceptor : DbCommandInterceptor
    {
        private int _failed;

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("unnest(", StringComparison.Ordinal)
                && Interlocked.Exchange(ref _failed, 1) == 0)
            {
                throw new InvalidOperationException("private-query-details");
            }
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
