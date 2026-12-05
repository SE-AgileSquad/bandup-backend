using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BandUp.Application.Common;
using BandUp.Application.Features.Dashboard.User;
using BandUp.Application.Features.Exams;
using BandUp.Application.Features.Learning;
using BandUp.Application.Features.Learning.CompleteLesson;
using BandUp.Domain.Content;
using BandUp.Domain.Exams;
using BandUp.Domain.Learning;
using BandUp.Infrastructure.Persistence;
using BandUp.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BandUp.IntegrationTests;

public sealed partial class UserDashboardTests
{
    [Fact]
    public async Task Lesson_Completion_Is_Idempotent_Private_And_Retained_After_Archiving()
    {
        var owner = await SeedUserAsync();
        var other = await SeedUserAsync();
        await using BandUpDbContext db = Db();
        Lesson lesson = PublishedLesson("Not Given vs False", 1, QuestionType.TrueFalseNotGiven);
        Lesson draft = Lesson.CreateDraft("Draft", "Body", QuestionType.TrueFalseNotGiven, 0);
        db.AddRange(lesson, draft);
        await db.SaveChangesAsync(Ct);

        TestClock clock = new();
        await using BandUpApiFactory factory = Factory(configure: services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(clock);
        });
        using HttpClient client = Client(factory, owner);
        using HttpClient otherClient = Client(factory, other);
        using HttpClient anonymous = factory.CreateClient();
        string lessonUrl = "/api/lessons/" + lesson.Id;
        using HttpResponseMessage unauthorized = await anonymous.PutAsync(lessonUrl + "/completion", JsonContent.Create(new { }), Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        Assert.True(unauthorized.Headers.CacheControl!.NoStore);

        using HttpResponseMessage initial = await client.GetAsync(lessonUrl, Ct);
        Assert.True(initial.Headers.CacheControl!.NoStore);
        LessonDto detail = await ReadExampleAsync<LessonDto>(initial, "lesson-incomplete");
        Assert.False(detail.IsCompleted);
        Assert.Null(detail.CompletedAt);
        Assert.Equal(DashboardExperienceState.NewLearner, (await SummaryAsync(client)).ExperienceState);

        using HttpResponseMessage csrfRejected = await client.PutAsync(lessonUrl + "/completion", JsonContent.Create(new { }), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, csrfRejected.StatusCode);
        Assert.True(csrfRejected.Headers.CacheControl!.NoStore);
        client.DefaultRequestHeaders.Add("X-Requested-With", "bandup");

        foreach (Guid unavailable in new[] { draft.Id, Guid.NewGuid(), Guid.Empty })
        {
            using HttpResponseMessage missing = await client.PutAsync(
                $"/api/lessons/{unavailable}/completion", JsonContent.Create(new { }), Ct);
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
            Assert.True(missing.Headers.CacheControl!.NoStore);
        }

        LessonCompletionDto[] concurrent = await Task.WhenAll(Enumerable.Range(0, 4)
            .Select(_ => CompleteLessonAsync(client, lesson.Id)));
        Assert.All(concurrent, receipt => Assert.Equal(concurrent[0], receipt));
        DateTimeOffset completedAt = concurrent[0].CompletedAt;
        clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(concurrent[0], await CompleteLessonAsync(client, lesson.Id));
        Assert.Equal(1, await db.LessonProgressEntries.CountAsync(Ct));

        using HttpResponseMessage reloaded = await client.GetAsync(lessonUrl, Ct);
        LessonDto completed = await ReadExampleAsync<LessonDto>(reloaded, null);
        Assert.True(completed.IsCompleted);
        Assert.Equal(completedAt, completed.CompletedAt);
        using HttpResponseMessage otherDetail = await otherClient.GetAsync(lessonUrl, Ct);
        Assert.False((await ReadExampleAsync<LessonDto>(otherDetail, null)).IsCompleted);
        Assert.Equal(0, (await SummaryAsync(otherClient)).CompletedLessons);

        const string lessonList = "/api/lessons?page=1&pageSize=1&questionType=TrueFalseNotGiven";
        using HttpResponseMessage ownerList = await client.GetAsync(lessonList, Ct);
        Assert.True(ownerList.Headers.CacheControl!.NoStore);
        var ownerPage = await ReadExampleAsync<PagedResult<LessonSummaryDto>>(ownerList, null);
        Assert.Equal(1, ownerPage.TotalCount);
        LessonSummaryDto ownerRow = Assert.Single(ownerPage.Items);
        Assert.Equal(lesson.Id, ownerRow.Id);
        Assert.True(ownerRow.IsCompleted);
        Assert.Equal(completedAt, ownerRow.CompletedAt);
        using HttpResponseMessage otherList = await otherClient.GetAsync(lessonList, Ct);
        var otherPage = await ReadExampleAsync<PagedResult<LessonSummaryDto>>(otherList, null);
        LessonSummaryDto otherRow = Assert.Single(otherPage.Items);
        Assert.False(otherRow.IsCompleted);
        Assert.Null(otherRow.CompletedAt);

        DashboardSummaryDto updated = await SummaryAsync(client);
        Assert.Equal(1, updated.CompletedLessons);
        Assert.Equal(DashboardExperienceState.Active, updated.ExperienceState);
        Assert.Null(updated.SuggestedLesson);
        Assert.DoesNotContain(updated.NextActions, action => action.Kind == DashboardActionKind.StartLesson);

        lesson.Archive();
        await db.SaveChangesAsync(Ct);
        using HttpResponseMessage archivedRead = await client.GetAsync(lessonUrl, Ct);
        using HttpResponseMessage archivedWrite = await client.PutAsync(lessonUrl + "/completion", JsonContent.Create(new { }), Ct);
        Assert.Equal(HttpStatusCode.NotFound, archivedRead.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, archivedWrite.StatusCode);
        Assert.True(archivedRead.Headers.CacheControl!.NoStore);
        Assert.Equal(1, (await SummaryAsync(client)).CompletedLessons);

        // The admin lifecycle makes archival terminal. Restore the status in the fixture to verify
        // what the learner sees if that same lesson ever becomes published again.
        await db.Lessons.Where(item => item.Id == lesson.Id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.Status, LessonStatus.Published), Ct);
        using HttpResponseMessage restored = await client.GetAsync(lessonUrl, Ct);
        Assert.Equal(completedAt, (await ReadExampleAsync<LessonDto>(restored, null)).CompletedAt);
        Assert.Null((await SummaryAsync(client)).SuggestedLesson);

        using JsonDocument swagger = JsonDocument.Parse(await client.GetStringAsync("/swagger/v1/swagger.json", Ct));
        JsonElement operation = swagger.RootElement.GetProperty("paths")
            .GetProperty("/api/lessons/{lessonId}/completion").GetProperty("put");
        Assert.True(operation.GetProperty("requestBody").GetProperty("required").GetBoolean());
        Assert.Contains(operation.GetProperty("parameters").EnumerateArray(),
            parameter => parameter.GetProperty("name").GetString() == "X-Requested-With");
        Assert.True(operation.GetProperty("responses").GetProperty("200").GetProperty("headers")
            .TryGetProperty("Cache-Control", out _));
    }

    [Fact]
    public async Task Suggested_Lesson_Uses_All_Mistakes_In_Latest_Result_And_Skips_Completed_Lessons_At_Cutoff()
    {
        var owner = await SeedUserAsync();
        await using BandUpDbContext db = Db();
        Lesson starter = PublishedLesson("Catalog starter", 0);
        Lesson tfng = PublishedLesson("Not Given vs False", 1, QuestionType.TrueFalseNotGiven);
        Lesson sentence = PublishedLesson("Sentence completion", 2);
        Passage passage = ReadingPassage(owner.Id, count: 7, tfng: 3);
        // One correct TFNG answer leaves two TFNG misses and four Sentence Completion misses.
        db.AddRange(starter, tfng, sentence, LessonMap.Create(tfng), LessonMap.Create(sentence), passage,
            Scored(owner.Id, passage, _now.AddMinutes(-5), correct: 1, explicitWrong: true),
            Scored(owner.Id, passage, _now.AddDays(1), correct: 7),
            LessonProgress.Complete(owner.Id, starter.Id, _now.AddDays(1)));
        await db.SaveChangesAsync(Ct);

        await db.Questions.Where(question => question.PassageId == passage.Id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(question => question.LessonId,
                question => question.Type == QuestionType.TrueFalseNotGiven ? tfng.Id : sentence.Id), Ct);
        await using BandUpApiFactory factory = Factory();
        using HttpClient client = Client(factory, owner);
        client.DefaultRequestHeaders.Add("X-Requested-With", "bandup");
        DashboardSummaryDto first = await SummaryAsync(client);
        Assert.Equal(0, first.CompletedLessons);
        Assert.Equal(1, first.CompletedReadingAttempts);
        Assert.Equal(sentence.Id, first.SuggestedLesson!.LessonId);
        Assert.Equal(DashboardLessonReason.ReadingMistakes, first.SuggestedLesson.Reason);
        DashboardNextActionDto lessonAction = Assert.Single(first.NextActions,
            action => action.Kind == DashboardActionKind.StartLesson);
        Assert.Equal(sentence.Id, lessonAction.ResourceId);
        Assert.Equal(first.SuggestedLesson.Recommendation, lessonAction.Recommendation);
        using HttpResponseMessage pending = await client.GetAsync($"/api/lessons/{starter.Id}", Ct);
        Assert.Null((await ReadExampleAsync<LessonDto>(pending, null)).CompletedAt);

        await CompleteLessonAsync(client, sentence.Id);
        DashboardSummaryDto next = await SummaryAsync(client);
        Assert.Equal(1, next.CompletedLessons);
        Assert.Equal(tfng.Id, next.SuggestedLesson!.LessonId);

        db.Add(Scored(owner.Id, passage, _now.AddMinutes(-3), correct: 7));
        await db.SaveChangesAsync(Ct);
        DashboardSummaryDto perfect = await SummaryAsync(client);
        Assert.Equal(starter.Id, perfect.SuggestedLesson!.LessonId);
        Assert.Equal(LessonRecommendationReason.StarterFallback, perfect.SuggestedLesson.Recommendation!.ReasonCode);

        await CompleteLessonAsync(client, tfng.Id);
        db.Add(Scored(owner.Id, passage, _now.AddMinutes(-1), correct: 1));
        await db.SaveChangesAsync(Ct);
        DashboardSummaryDto later = await SummaryAsync(client);
        Assert.Equal(2, later.CompletedLessons);
        Assert.Equal(starter.Id, later.SuggestedLesson!.LessonId);
    }

    [Theory]
    [InlineData(LessonStatus.Published, false)]
    [InlineData(LessonStatus.Published, true)]
    [InlineData(LessonStatus.Draft, false)]
    [InlineData(LessonStatus.Archived, true)]
    public async Task Review_And_Dashboard_Use_The_Same_Published_Completion_Aware_Mapping(
        LessonStatus status, bool completed)
    {
        var owner = await SeedUserAsync();
        await using BandUpDbContext db = Db();
        const QuestionType type = QuestionType.TrueFalseNotGiven;
        Lesson fallback = PublishedLesson("TFNG method", 0, type);
        Lesson exact = status == LessonStatus.Draft
            ? Lesson.CreateDraft("True vs False", "Body", type, 1)
            : PublishedLesson("True vs False", 1, type);
        if (status == LessonStatus.Archived)
        {
            exact.Archive();
        }

        Passage passage = ReadingPassage(owner.Id, count: 1, tfng: 1);
        DateTimeOffset submittedAt = _now.AddMinutes(-1);
        Attempt repeated = Attempt.Start(owner.Id, passage.Id, submittedAt.AddMinutes(-1), TimeSpan.FromMinutes(20));
        repeated.SaveAnswer(passage.Questions[0].Id, " false ", repeated.StartedAt);
        Grade(repeated, passage, submittedAt, 0);
        db.AddRange(fallback, exact, LessonMap.Create(fallback),
            LessonMap.Create(exact, nameof(ReadingErrorPattern.TrueAsFalse)), passage, repeated);
        if (completed)
        {
            db.LessonProgressEntries.Add(LessonProgress.Complete(owner.Id, exact.Id, _now.AddMinutes(-3)));
        }
        await db.SaveChangesAsync(Ct);

        await db.Questions.Where(question => question.PassageId == passage.Id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(question => question.LessonId, exact.Id), Ct);
        await using BandUpApiFactory factory = Factory();
        using HttpClient client = Client(factory, owner);
        using HttpResponseMessage response = await client.GetAsync($"/api/attempts/{repeated.Id}/result", Ct);
        response.EnsureSuccessStatusCode();
        AttemptResultDto review = await ReadExampleAsync<AttemptResultDto>(response, null);
        QuestionResultDto question = Assert.Single(review.Questions);
        DashboardSummaryDto dashboard = await SummaryAsync(client);
        bool exactIsPublished = status == LessonStatus.Published;
        bool canReview = exactIsPublished && completed;
        Guid expectedLesson = exact.Id;
        Assert.Equal(exactIsPublished ? expectedLesson : (Guid?)null, question.RelatedLessonId);
        if (!exactIsPublished)
        {
            Assert.Null(question.Recommendation);
            Assert.Equal(fallback.Id, dashboard.SuggestedLesson!.LessonId);
            Assert.Equal(LessonRecommendationReason.StarterFallback, dashboard.SuggestedLesson.Recommendation!.ReasonCode);
            return;
        }
        Assert.NotNull(question.Recommendation);
        Assert.Equal(canReview ? LessonRecommendationAction.Review : LessonRecommendationAction.Learn,
            question.Recommendation.Action);
        LessonRecommendationReason expectedReason = status switch
        {
            LessonStatus.Published when completed => LessonRecommendationReason.MistakeAfterCompletion,
            LessonStatus.Published => LessonRecommendationReason.QuestionMapping,
            _ => LessonRecommendationReason.QuestionTypeFallback,
        };
        Assert.Equal(expectedReason, question.Recommendation.ReasonCode);
        Assert.Null(question.Recommendation.ErrorPattern);
        Assert.Equal(canReview, question.Recommendation.IsCompleted);
        Assert.Equal(question.Recommendation, dashboard.SuggestedLesson!.Recommendation);
        Assert.Equal(question.Recommendation, Assert.Single(dashboard.NextActions,
            action => action.Kind == DashboardActionKind.StartLesson).Recommendation);
        Assert.Equal(0, review.RawScore);
        Assert.Equal("True", question.CorrectAnswer);
        Assert.Equal(ReadingErrorPattern.TrueAsFalse, question.ErrorPattern);
    }

    private static async Task<LessonCompletionDto> CompleteLessonAsync(HttpClient client, Guid lessonId)
    {
        using HttpResponseMessage response = await client.PutAsync(
            $"/api/lessons/{lessonId}/completion", JsonContent.Create(new { }), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl!.NoStore);
        return await ReadExampleAsync<LessonCompletionDto>(response, "lesson-completion");
    }
}
