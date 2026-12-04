using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BandUp.Application.Abstractions;
using BandUp.Application.Features.Dashboard.User;
using BandUp.Application.Features.Writing;
using BandUp.Domain.Billing;
using BandUp.Domain.Content;
using BandUp.Domain.Exams;
using BandUp.Domain.Learning;
using BandUp.Domain.Vocabulary;
using BandUp.Domain.Writing;
using BandUp.Infrastructure;
using BandUp.Infrastructure.Persistence;
using BandUp.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using UserEntity = BandUp.Domain.Identity.User;

namespace BandUp.IntegrationTests;

[Collection(BandUpCollection.Name)]
public sealed partial class UserDashboardTests(BandUpTestEnvironment environment) : IAsyncLifetime
{
    private const string Url = "/api/dashboard/summary";
    private readonly DateTimeOffset _now = TimeProvider.System.GetUtcNow();
    private string _connectionString = string.Empty;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() =>
        _connectionString = await environment.CreateIsolatedMigratedDatabaseAsync(Ct);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task DASH_30_New_Learner_Gets_Real_Balance_Published_Actions_And_Documented_OpenApi()
    {
        UserEntity user = await SeedUserAsync(8);
        await using BandUpDbContext db = Db();
        Lesson draft = Lesson.CreateDraft("Draft", "Body", QuestionType.SentenceCompletion, 0);
        Lesson lesson = PublishedLesson("First", 1);
        Passage passage = PublishedPassage(user.Id, "Available");
        Passage future = PublishedPassage(user.Id, "Not yet", _now.AddDays(1));
        db.AddRange(draft, lesson, PublishedLesson("Second", 2), passage, future);
        await db.SaveChangesAsync(Ct);
        await using BandUpApiFactory factory = Factory();
        using HttpClient client = Client(factory, user);
        DashboardSummaryDto result = await SummaryAsync(client, Url + "?timeZone=Asia%2FTehran", "summary-new");
        Assert.Equal(user.Id, result.Learner.Id);
        Assert.Equal(user.DisplayName, result.Learner.DisplayName);
        Assert.Equal(8, result.WritingCredits.Balance);
        Assert.Equal(0, result.CompletedReadingAttempts);
        Assert.Equal(DashboardExperienceState.NewLearner, result.ExperienceState);
        Assert.Equal(_now, result.Context.GeneratedAt);
        Assert.Equal("Asia/Tehran", result.Context.TimeZone);
        Assert.Equal(DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeBySystemTimeZoneId(_now, "Asia/Tehran").DateTime),
            result.Context.Today);
        Assert.Equal(new DashboardCapabilitiesDto(true, false, false, true, false) { ReviewSummary = true },
            result.Capabilities);
        Assert.Collection(result.NextActions,
            action =>
            {
                Assert.Equal(DashboardActionKind.StartLesson, action.Kind);
                Assert.Equal(lesson.Title, action.Title);
                Assert.Equal(lesson.Id, action.ResourceId);
                Assert.Equal(result.SuggestedLesson!.Recommendation, action.Recommendation);
            },
            action => Assert.Equal(new(DashboardActionKind.StartReading, passage.Title, passage.Id), action));
        Assert.Equal("UTC", (await SummaryAsync(client)).Context.TimeZone);

        await AssertReleaseOpenApiAsync(client);
    }

    [Fact]
    public async Task DASH_31_Finalization_Counts_And_Action_Priority_Are_Owner_Scoped_And_Repeat_Safe()
    {
        UserEntity owner = await SeedUserAsync();
        UserEntity other = await SeedUserAsync();
        UserEntity untouched = await SeedUserAsync();
        await using BandUpDbContext db = Db();
        Passage runningPassage = PublishedPassage(owner.Id, "Running");
        Passage duePassage = PublishedPassage(owner.Id, "Due with answers");
        Passage emptyPassage = PublishedPassage(owner.Id, "Due without answers");
        Passage futurePassage = PublishedPassage(owner.Id, "Future activity");
        db.AddRange(runningPassage, duePassage, emptyPassage, futurePassage);
        Attempt running = Attempt.Start(owner.Id, runningPassage.Id, _now.AddMinutes(-2), TimeSpan.FromMinutes(20));
        Attempt due = Attempt.Start(owner.Id, duePassage.Id, _now.AddHours(-2), TimeSpan.FromMinutes(20));
        due.SaveAnswer(duePassage.Questions.Single().Id, "wrong", due.StartedAt.AddMinutes(1));
        Attempt empty = Attempt.Start(owner.Id, emptyPassage.Id, _now.AddHours(-2), TimeSpan.FromMinutes(20));
        Attempt old = Submitted(owner.Id, runningPassage, _now.AddHours(-4), false);
        Attempt foreignDue = Attempt.Start(other.Id, duePassage.Id, _now.AddHours(-2), TimeSpan.FromMinutes(20));
        foreignDue.SaveAnswer(duePassage.Questions.Single().Id, "word", foreignDue.StartedAt.AddMinutes(1));
        Attempt future = Attempt.Start(owner.Id, futurePassage.Id, _now.AddDays(1), TimeSpan.FromMinutes(20));
        VocabCard card = VocabCard.Create(owner.Id, "word", "A word.", _now.AddDays(-4));
        ReviewItem review = ReviewItem.ScheduleVocabulary(card, DateOnly.FromDateTime(_now.UtcDateTime).AddDays(-2));
        db.AddRange(running, due, empty, old, foreignDue, future, card, review);
        db.Add(Submitted(other.Id, runningPassage, _now.AddHours(-1), true));
        await db.SaveChangesAsync(Ct);
        await using BandUpApiFactory factory = Factory();
        using HttpClient client = Client(factory, owner);
        for (int repeat = 0; repeat < 2; repeat++)
        {
            DashboardSummaryDto result = await SummaryAsync(client);
            Assert.Equal(2, result.CompletedReadingAttempts);
            Assert.Equal(DashboardExperienceState.Active, result.ExperienceState);
            Assert.Collection(result.NextActions,
                action => Assert.Equal(new(DashboardActionKind.ResumeReading, runningPassage.Title, running.Id), action),
                action => Assert.Equal(DashboardActionKind.ReviewVocabulary, action.Kind),
                action => Assert.Equal(new(DashboardActionKind.ReviewReadingResult, duePassage.Title, due.Id), action));
        }
        await db.Entry(due).ReloadAsync(Ct);
        await db.Entry(empty).ReloadAsync(Ct);
        await db.Entry(foreignDue).ReloadAsync(Ct);
        Assert.Equal(AttemptStatus.Submitted, due.Status);
        Assert.Equal(AttemptStatus.Expired, empty.Status);
        Assert.Equal(AttemptStatus.InProgress, foreignDue.Status);
        db.Add(Submitted(owner.Id, runningPassage, _now.AddMinutes(-5), true));
        await db.SaveChangesAsync(Ct);
        DashboardSummaryDto afterPerfectResult = await SummaryAsync(client);
        Assert.Equal(3, afterPerfectResult.CompletedReadingAttempts);
        Assert.DoesNotContain(afterPerfectResult.NextActions,
            action => action.Kind == DashboardActionKind.ReviewReadingResult);
        runningPassage.Archive();
        await db.SaveChangesAsync(Ct);
        DashboardSummaryDto afterArchive = await SummaryAsync(client);
        Assert.DoesNotContain(afterArchive.NextActions, action => action.Kind == DashboardActionKind.ResumeReading);
        using HttpResponseMessage storedAttempt = await client.GetAsync($"/api/attempts/{running.Id}", Ct);
        Assert.Equal(HttpStatusCode.OK, storedAttempt.StatusCode);
        using HttpClient cleanClient = Client(factory, untouched);
        DashboardSummaryDto clean = await SummaryAsync(cleanClient);
        Assert.Equal(0, clean.CompletedReadingAttempts);
        Assert.Equal(DashboardExperienceState.NewLearner, clean.ExperienceState);
        Assert.DoesNotContain(clean.NextActions, action => action.Kind is DashboardActionKind.ReviewVocabulary
            or DashboardActionKind.ResumeReading or DashboardActionKind.ReviewReadingResult);
    }

    [Theory]
    [InlineData("?timeZone=")]
    [InlineData("?timeZone=Unknown%2FZone")]
    [InlineData("?timeZone=UTC&timeZone=Asia%2FTehran")]
    [InlineData("?timeZone=Iran%20Standard%20Time")]
    [InlineData("?userId=00000000-0000-0000-0000-000000000001")]
    [InlineData("?days=30")]
    public async Task DASH_32_Invalid_Query_Fails_Before_Any_Deadline_Finalization(string query)
    {
        UserEntity user = await SeedUserAsync();
        await using BandUpDbContext db = Db();
        Passage passage = PublishedPassage(user.Id, "Due");
        Attempt due = Attempt.Start(user.Id, passage.Id, _now.AddHours(-1), TimeSpan.FromMinutes(20));
        db.AddRange(passage, due);
        await db.SaveChangesAsync(Ct);
        await using BandUpApiFactory factory = Factory();
        using HttpClient client = Client(factory, user);
        using HttpResponseMessage response = await client.GetAsync(Url + query, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True(response.Headers.CacheControl!.NoStore);
        using JsonDocument json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal("VALIDATION_ERROR", json.RootElement.GetProperty("code").GetString());
        Assert.Equal(response.Headers.GetValues("X-Request-Id").Single(), json.RootElement.GetProperty("traceId").GetString());
        await db.Entry(due).ReloadAsync(Ct);
        Assert.Equal(AttemptStatus.InProgress, due.Status);
    }

    [Theory]
    [InlineData("vocabulary")]
    [InlineData("lesson")]
    [InlineData("writing")]
    [InlineData("future-only")]
    public async Task DASH_33_Recorded_Activity_Controls_Onboarding_And_Future_Records_Are_Excluded(string source)
    {
        UserEntity user = await SeedUserAsync();
        await using BandUpDbContext db = Db();
        Lesson lesson = PublishedLesson("Lesson", 1);
        Passage passage = PublishedPassage(user.Id, "Passage");
        db.AddRange(lesson, passage);
        DateTimeOffset eventTime = source == "future-only" ? _now.AddDays(1) : _now.AddDays(-1);
        if (source is "vocabulary" or "future-only")
        {
            db.Add(VocabCard.Create(user.Id, "word", "A word.", eventTime));
        }
        if (source is "lesson" or "future-only")
        {
            db.Add(LessonProgress.Complete(user.Id, lesson.Id, eventTime));
        }
        if (source == "future-only")
        {
            db.Add(Attempt.Start(user.Id, passage.Id, eventTime, TimeSpan.FromMinutes(20)));
        }
        WritingPrompt prompt = WritingPrompt.CreateDraft("Cities", "Discuss growth.", "Opinion", 100, 350,
            user.Id, _now.AddDays(-1));
        prompt.Publish(_now.AddDays(-1));
        db.Add(prompt);
        await db.SaveChangesAsync(Ct);
        await using BandUpApiFactory factory = Factory(writingEnabled: source == "writing");
        using HttpClient client = Client(factory, user);
        if (source == "writing")
        {
            client.DefaultRequestHeaders.Add("X-Requested-With", "bandup");
            using HttpRequestMessage request = new(HttpMethod.Post, "/api/writing/submissions")
            {
                Content = JsonContent.Create(new SubmitWritingEssayRequest(prompt.Id,
                    string.Join(" ", Enumerable.Repeat("word", 100)))),
            };
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
            using HttpResponseMessage accepted = await client.SendAsync(request, Ct);
            Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
            using IServiceScope scope = factory.Services.CreateScope();
            IWritingSubmissionQueries writing = scope.ServiceProvider.GetRequiredService<IWritingSubmissionQueries>();
            Assert.False(await writing.HasSubmissionsAsync(user.Id, _now.AddDays(-1), Ct));
            Assert.False(await writing.HasSubmissionsAsync(Guid.NewGuid(), _now, Ct));
        }
        DashboardSummaryDto result = await SummaryAsync(client);
        Assert.Equal(source == "future-only" ? DashboardExperienceState.NewLearner : DashboardExperienceState.Active,
            result.ExperienceState);
        Assert.Equal(source == "writing" ? 2 : 3, result.WritingCredits.Balance);
        Assert.Equal(source == "writing", result.Capabilities.WritingSubmissionEnabled);
        Assert.Equal(0, result.CompletedReadingAttempts);
        if (source == "writing")
        {
            await using BandUpApiFactory disabledFactory = Factory();
            using HttpClient disabledClient = Client(disabledFactory, user);
            DashboardSummaryDto disabled = await SummaryAsync(disabledClient);
            Assert.False(disabled.Capabilities.WritingSubmissionEnabled);
            Assert.Equal(DashboardExperienceState.Active, disabled.ExperienceState);
            Assert.Equal(2, disabled.WritingCredits.Balance);
        }
    }

    [Fact]
    public async Task DASH_34_Anonymous_And_Deactivated_Accounts_Get_Private_401_Responses()
    {
        UserEntity user = await SeedUserAsync();
        await using BandUpApiFactory factory = Factory();
        using HttpClient anonymous = factory.CreateClient();
        using HttpResponseMessage first = await anonymous.GetAsync(Url, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, first.StatusCode);
        Assert.True(first.Headers.CacheControl!.NoStore);
        using HttpClient client = Client(factory, user);
        await using BandUpDbContext db = Db();
        UserEntity stored = await db.Users.SingleAsync(row => row.Id == user.Id, Ct);
        stored.Deactivate();
        await db.SaveChangesAsync(Ct);
        using HttpResponseMessage second = await client.GetAsync(Url, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, second.StatusCode);
        Assert.True(second.Headers.CacheControl!.NoStore);
    }

    [Fact]
    public async Task DASH_35_Missing_Account_Returns_Safe_500_And_Zero_Balance_Is_Valid()
    {
        UserEntity missing = await SeedUserAsync(null);
        UserEntity zero = await SeedUserAsync(0);
        await using BandUpApiFactory factory = Factory();
        using HttpClient client = Client(factory, missing);
        using HttpResponseMessage response = await client.GetAsync(Url, Ct);
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.True(response.Headers.CacheControl!.NoStore);
        string body = await response.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain("credit account", body, StringComparison.OrdinalIgnoreCase);
        using JsonDocument json = JsonDocument.Parse(body);
        Assert.Equal("INTERNAL_ERROR", json.RootElement.GetProperty("code").GetString());
        using HttpClient zeroClient = Client(factory, zero);
        Assert.Equal(0, (await SummaryAsync(zeroClient)).WritingCredits.Balance);
    }

    private BandUpApiFactory Factory(bool writingEnabled = false, Action<IServiceCollection>? configure = null,
        bool studyTimeEnabled = false) => new(environment,
        overrides: new()
        {
            ["ConnectionStrings:Default"] = _connectionString,
            ["Features:WritingSubmissionEnabled"] = writingEnabled.ToString(),
            ["Features:StudyTimeTrackingEnabled"] = studyTimeEnabled.ToString(),
        }, configureServices: services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(new FixedClock(_now));
            configure?.Invoke(services);
        });

    private BandUpDbContext Db() => BandUpTestEnvironment.CreateContext(_connectionString);

    private async Task<UserEntity> SeedUserAsync(int? balance = 3, DateTimeOffset? createdAt = null)
    {
        DateTimeOffset created = createdAt ?? _now.AddDays(-5);
        UserEntity user = UserEntity.Create($"{Guid.NewGuid():N}@example.test", "Dashboard learner", "test-hash", created);
        await using BandUpDbContext db = Db();
        db.Add(user);
        if (balance is { } amount)
        {
            CreditAccount account = CreditAccount.Open(user.Id, 0, created);
            if (amount > 0)
            {
                db.Add(account.RecordTransaction(amount, CreditDelta.Grant, CreditLedgerEntry.SignupBonusReason, created));
            }
            db.Add(account);
        }
        await db.SaveChangesAsync(Ct);
        return user;
    }

    private HttpClient Client(BandUpApiFactory factory, UserEntity user)
    {
        HttpClient client = factory.CreateClient();
        string token = factory.Services.GetRequiredService<ITokenService>()
            .CreateAccessToken(user.Id, user.Role.ToString(), TimeProvider.System.GetUtcNow()).Value;
        client.DefaultRequestHeaders.Add("Cookie", $"bu_at={token}");
        return client;
    }

    private static async Task<DashboardSummaryDto> SummaryAsync(HttpClient client, string url = Url, string? example = null)
    {
        using HttpResponseMessage response = await client.GetAsync(url, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl!.NoStore);
        return await ReadExampleAsync<DashboardSummaryDto>(response, example);
    }

    private Passage PublishedPassage(Guid author, string title, DateTimeOffset? publishedAt = null)
    {
        Passage passage = Passage.CreateDraft(title, "A word appears here.", "Original", "Original", author);
        Question question = passage.AddQuestion(QuestionType.SentenceCompletion, "A ____ appears here.", 1);
        question.SetAnswerKey("word");
        question.SetExplanation("The passage says word.", "A word appears here.");
        question.VerifyAnswerKey(author, publishedAt ?? _now.AddDays(-2));
        passage.Publish(publishedAt ?? _now.AddDays(-2));
        return passage;
    }

    private static Lesson PublishedLesson(string title, int order, QuestionType type = QuestionType.SentenceCompletion)
    {
        Lesson lesson = Lesson.CreateDraft(title, "Body", type, order);
        lesson.AddExample("Evidence", "Paraphrase", 1);
        lesson.Publish();
        return lesson;
    }

    private static Attempt Submitted(Guid userId, Passage passage, DateTimeOffset started, bool correct)
    {
        Attempt attempt = Attempt.Start(userId, passage.Id, started, TimeSpan.FromMinutes(20));
        Guid questionId = passage.Questions.Single().Id;
        attempt.Submit([new(questionId, correct ? "word" : "wrong")],
            [new(questionId, QuestionType.SentenceCompletion, "word", [])], Guid.NewGuid().ToString(), started.AddMinutes(1));
        return attempt;
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
