using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Dashboard.User;
using BandUp.Application.Features.Vocabulary.ListDueReviews;
using BandUp.Application.Features.Vocabulary.RecordVocabularyReview;
using BandUp.Application.Features.Vocabulary.SaveVocabCard;
using BandUp.Application.Features.Writing;
using BandUp.Application.Features.Writing.Finalization;
using BandUp.Domain.Exams;
using BandUp.Domain.Writing;
using BandUp.Infrastructure.Persistence;
using BandUp.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BandUp.IntegrationTests;

public sealed partial class UserDashboardTests
{
    private const string TehranQuery = "?timeZone=Asia%2FTehran";
    private const string VocabularyDue = "/api/vocabulary/reviews/due";
    private const string VocabularyCards = "/api/vocabulary/cards";

    [Fact]
    public async Task DASH_60_Vocabulary_Scheduling_Queue_Completion_And_Summary_Agree_Across_Local_Midnight()
    {
        DateTimeOffset savedAt = new(2026, 11, 20, 21, 0, 0, TimeSpan.Zero);
        var clock = new TestClock();
        clock.Advance(savedAt - clock.GetUtcNow());
        var owner = await SeedUserAsync(createdAt: savedAt.AddDays(-1));
        var other = await SeedUserAsync(createdAt: savedAt.AddDays(-1));
        await using var factory = Factory(configure: services => services.AddSingleton<TimeProvider>(clock));
        using var client = Client(factory, owner);
        using var otherClient = Client(factory, other);
        client.DefaultRequestHeaders.Add("X-Requested-With", "bandup");

        using var legacy = await client.PostAsJsonAsync(VocabularyCards, new { vocabularyId = await CatalogTestData.SeedAsync(_connectionString, "legacy", context: "A card.") }, Ct);
        using var local = await client.PostAsJsonAsync(VocabularyCards + TehranQuery,
            new { vocabularyId = await CatalogTestData.SeedAsync(_connectionString, "local", context: "Another card.") }, Ct);
        Assert.Equal(HttpStatusCode.Created, legacy.StatusCode);
        Assert.Equal(HttpStatusCode.Created, local.StatusCode);
        var legacyCard = (await legacy.Content.ReadFromJsonAsync<SavedVocabCardDto>(Ct))!;
        var localCard = (await local.Content.ReadFromJsonAsync<SavedVocabCardDto>(Ct))!;
        Assert.Equal(new DateOnly(2026, 11, 21), legacyCard.DueDate);
        Assert.Equal(new DateOnly(2026, 11, 22), localCard.DueDate);
        Assert.Equal(0, (await DueAsync(client)).TotalCount);
        Assert.Equal(legacyCard.ReviewId, Assert.Single((await DueAsync(client, TehranQuery)).Items).Id);
        Assert.DoesNotContain((await SummaryAsync(client)).NextActions, action => action.Kind == DashboardActionKind.ReviewVocabulary);
        Assert.Contains((await SummaryAsync(client, Url + TehranQuery)).NextActions,
            action => action.Kind == DashboardActionKind.ReviewVocabulary);

        string complete = $"/api/vocabulary/reviews/{localCard.ReviewId}/complete";
        clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(2, (await DueAsync(client, TehranQuery)).TotalCount);
        Assert.Equal(1, (await DueAsync(client)).TotalCount);
        Assert.Equal(0, (await DueAsync(otherClient, TehranQuery)).TotalCount);
        using var earlyUtc = await client.PostAsJsonAsync(complete, new { isCorrect = true }, Ct);
        Assert.Equal(HttpStatusCode.Conflict, earlyUtc.StatusCode);
        using var reviewed = await client.PostAsJsonAsync(complete + TehranQuery, new { isCorrect = true }, Ct);
        Assert.Equal(HttpStatusCode.OK, reviewed.StatusCode);
        var update = (await reviewed.Content.ReadFromJsonAsync<VocabularyReviewDto>(Ct))!;
        Assert.Equal(new DateOnly(2026, 11, 24), update.DueDate);
        Assert.Equal(savedAt.AddDays(1), update.LastReviewedAt);
        Assert.Equal(TimeSpan.Zero, update.LastReviewedAt!.Value.Offset);
        Assert.Equal(legacyCard.ReviewId, Assert.Single((await DueAsync(client, TehranQuery)).Items).Id);
    }

    [Fact]
    public async Task DASH_61_Invalid_Vocabulary_Timezones_Leave_The_Card_And_Review_Untouched()
    {
        var owner = await SeedUserAsync();
        await using var factory = Factory();
        using var client = Client(factory, owner);
        client.DefaultRequestHeaders.Add("X-Requested-With", "bandup");
        const string invalid = "?timeZone=Invalid%2FZone";
        const string duplicate = "?timeZone=UTC&timeZone=UTC";
        object body = new { vocabularyId = await CatalogTestData.SeedAsync(_connectionString, "word", context: "A card.") };
        using var invalidSave = await client.PostAsJsonAsync(VocabularyCards + invalid, body, Ct);
        using var emptyList = await client.GetAsync(VocabularyDue + "?timeZone=", Ct);
        Assert.Equal(HttpStatusCode.BadRequest, invalidSave.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, emptyList.StatusCode);
        using var saved = await client.PostAsJsonAsync(VocabularyCards, body, Ct);
        Assert.Equal(HttpStatusCode.Created, saved.StatusCode);
        var card = (await saved.Content.ReadFromJsonAsync<SavedVocabCardDto>(Ct))!;
        using var invalidComplete = await client.PostAsJsonAsync(
            $"/api/vocabulary/reviews/{card.ReviewId}/complete{duplicate}", new { isCorrect = true }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, invalidComplete.StatusCode);
        await using var db = Db();
        var stored = await db.ReviewItems.SingleAsync(item => item.Id == card.ReviewId, Ct);
        Assert.Null(stored.LastReviewedAt);
        Assert.Equal(card.DueDate, stored.DueDate);
    }

    [Fact]
    public async Task DASH_62_Writing_Preview_Keeps_Older_Scores_And_Uses_The_Request_Cutoff()
    {
        var owner = await SeedUserAsync();
        var other = await SeedUserAsync();
        var clock = new TestClock();
        await using var db = Db();
        var prompt = WritingPrompt.CreateDraft("Snapshot title", "Private prompt text", "Opinion", 100, 350,
            owner.Id, _now.AddDays(-1));
        prompt.Publish(_now.AddDays(-1));
        var passage = PublishedPassage(owner.Id, "Overdue passage");
        var due = Attempt.Start(owner.Id, passage.Id, _now.AddHours(-2), TimeSpan.FromMinutes(20));
        db.AddRange(prompt, passage, due);
        await db.SaveChangesAsync(Ct);

        await using var setup = Factory(writingEnabled: true, configure: services => services.AddSingleton<TimeProvider>(clock));
        using var writer = Client(setup, owner);
        writer.DefaultRequestHeaders.Add("X-Requested-With", "bandup");
        using var foreign = Client(setup, other);
        Assert.Equal(DashboardWidgetState.Empty,
            (await ReadingAsync<DashboardLatestWritingResponse>(
                writer, "latest-writing", example: "latest-writing-empty")).LatestWriting.State);

        Guid success = await SubmitWritingAsync(writer, prompt.Id);
        var firstQueued = (await ReadingAsync<DashboardLatestWritingResponse>(writer, "latest-writing")).LatestWriting.Data!;
        Assert.Equal(WritingEvaluationStatus.Queued, firstQueued.LatestSubmission.Status);
        Assert.Null(firstQueued.LatestSuccessfulFeedback);
        clock.Advance(TimeSpan.FromSeconds(1));
        using var scope = setup.Services.CreateScope();
        var dispatch = scope.ServiceProvider.GetRequiredService<IDispatcher>();
        var firstClaimResult = await dispatch.SendAsync<ClaimWriting, WritingProcessingClaim>(new(success), Ct);
        Assert.True(firstClaimResult.IsSuccess);
        var firstClaim = firstClaimResult.Value;
        var firstProcessing = (await ReadingAsync<DashboardLatestWritingResponse>(
            writer, "latest-writing", example: "latest-writing-pending")).LatestWriting.Data!;
        Assert.Equal(WritingEvaluationStatus.Processing, firstProcessing.LatestSubmission.Status);
        Assert.Null(firstProcessing.LatestSuccessfulFeedback);
        clock.Advance(TimeSpan.FromSeconds(1));
        var feedback = new WritingFeedback(success, "Private feedback text",
            Criterion(6.5m), Criterion(6m), Criterion(7m), Criterion(6.5m));
        Assert.True((await dispatch.SendAsync<CompleteWriting, bool>(new(success, firstClaim.LeaseId, feedback), Ct)).Value);
        clock.Advance(TimeSpan.FromSeconds(1));
        Guid recent = await SubmitWritingAsync(writer, prompt.Id);
        var beforeClaim = clock.GetUtcNow();
        clock.Advance(TimeSpan.FromSeconds(1));
        var recentClaimResult = await dispatch.SendAsync<ClaimWriting, WritingProcessingClaim>(new(recent), Ct);
        Assert.True(recentClaimResult.IsSuccess);
        var recentClaim = recentClaimResult.Value;
        var processing = (await ReadingAsync<DashboardLatestWritingResponse>(writer, "latest-writing")).LatestWriting.Data!;
        Assert.Equal(WritingEvaluationStatus.Processing, processing.LatestSubmission.Status);
        Assert.Equal(success, processing.LatestSuccessfulFeedback!.SubmissionId);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True((await dispatch.SendAsync<FailWriting, bool>(new(recent, recentClaim.LeaseId), Ct)).Value);
        prompt.Archive(clock.GetUtcNow());
        await db.SaveChangesAsync(Ct);

        await using var historical = Factory(configure: services => services.AddSingleton<TimeProvider>(new FixedClock(beforeClaim)));
        using var historicalClient = Client(historical, owner);
        var prior = (await ReadingAsync<DashboardLatestWritingResponse>(
            historicalClient, "latest-writing", example: "latest-writing")).LatestWriting.Data!;
        Assert.Equal(recent, prior.LatestSubmission.SubmissionId);
        Assert.Equal(WritingEvaluationStatus.Queued, prior.LatestSubmission.Status);
        Assert.Null(prior.LatestSubmission.CompletedAt);
        Assert.Equal(success, prior.LatestSuccessfulFeedback!.SubmissionId);

        await using var disabled = Factory(configure: services => services.AddSingleton<TimeProvider>(clock));
        using var reader = Client(disabled, owner);
        var current = (await ReadingAsync<DashboardLatestWritingResponse>(reader, "latest-writing", "Asia/Tehran")).LatestWriting.Data!;
        Assert.Equal(WritingEvaluationStatus.Failed, current.LatestSubmission.Status);
        Assert.NotNull(current.LatestSubmission.CompletedAt);
        Assert.Equal("Snapshot title", current.LatestSubmission.Title);
        var scores = current.LatestSuccessfulFeedback!;
        Assert.Equal(success, scores.SubmissionId);
        Assert.Equal("Snapshot title", scores.Title);
        Assert.Equal("estimated", scores.ScoreLabel);
        Assert.Equal(6.5m, scores.EstimatedOverallBand);
        Assert.Equal(new DashboardWritingCriterionScoresDto(6.5m, 6m, 7m, 6.5m), scores.Criteria);
        string json = await reader.GetStringAsync("/api/dashboard/latest-writing", Ct);
        Assert.DoesNotContain("Private", json, StringComparison.Ordinal);
        Assert.DoesNotContain("essayText", json, StringComparison.Ordinal);
        Assert.DoesNotContain("reasonCode", json, StringComparison.Ordinal);
        Assert.Equal(DashboardWidgetState.Empty,
            (await ReadingAsync<DashboardLatestWritingResponse>(foreign, "latest-writing")).LatestWriting.State);
        await db.Entry(due).ReloadAsync(Ct);
        Assert.Equal(AttemptStatus.InProgress, due.Status);

        await db.Database.ExecuteSqlInterpolatedAsync(
            $"DELETE FROM writing.writing_feedbacks WHERE submission_id = {success}", Ct);
        using var missing = await reader.GetAsync("/api/dashboard/latest-writing", Ct);
        Assert.Equal(HttpStatusCode.InternalServerError, missing.StatusCode);
        Assert.True(missing.Headers.CacheControl!.NoStore);
        using var problem = JsonDocument.Parse(await missing.Content.ReadAsStringAsync(Ct));
        Assert.Equal("INTERNAL_ERROR", problem.RootElement.GetProperty("code").GetString());
    }

    private static CriterionFeedback Criterion(decimal score) =>
        new(score, "Private explanation", [], [], ["Private advice"]);

    private static async Task<Guid> SubmitWritingAsync(HttpClient client, Guid prompt)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/writing/submissions")
        {
            Content = JsonContent.Create(new SubmitWritingEssayRequest(prompt, string.Join(" ", Enumerable.Repeat("word", 100)))),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        using var response = await client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return json.RootElement.GetProperty("submissionId").GetGuid();
    }

    private static async Task<PagedResult<DueVocabularyReviewDto>> DueAsync(HttpClient client, string query = "") =>
        (await client.GetFromJsonAsync<PagedResult<DueVocabularyReviewDto>>(VocabularyDue + query, Ct))!;
}
