using System.Net;
using System.Text.Json;
using BandUp.Application.Common;
using BandUp.Application.Features.Exams.Mistakes;
using BandUp.Domain.Content;
using BandUp.Domain.Exams;
using BandUp.Infrastructure;
using BandUp.Infrastructure.Persistence;
using BandUp.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BandUp.IntegrationTests;

[Collection(BandUpCollection.Name)]
public sealed class MistakeTests(BandUpTestEnvironment environment)
{
    private const string Url = "/api/me/mistakes";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task History_Is_Owner_Scoped_And_Filters_Before_Paging_Across_Batches()
    {
        TestClock clock = new();
        string database = await environment.CreateIsolatedMigratedDatabaseAsync(Ct);
        await using BandUpApiFactory factory = Factory(database, clock);
        using HttpClient client = ContentTestData.CreateClient(factory);
        ContentTestData.TestUser owner = await ContentTestData.RegisterAndLoginAsync(factory, client, "mistakes");
        ContentTestData.TestUser other = await ContentTestData.RegisterAndLoginAsync(factory, client, "other");
        var fixture = await ContentTestData.SeedPublishedPassageAsync(factory.Services, owner.Id, "Original");

        await using BandUpDbContext db = BandUpTestEnvironment.CreateContext(database);
        Passage original = await db.Passages.Include(item => item.Questions).ThenInclude(item => item.AnswerKey)
            .SingleAsync(item => item.Id == fixture.PassageId, Ct);
        ScoringKey[] keys = [.. original.Questions.Select(question => new ScoringKey(question.Id,
            question.Type, question.AnswerKey!.CorrectAnswer, question.AnswerKey!.AcceptedVariants))];
        DateTimeOffset oldest = clock.GetUtcNow().AddDays(-1);
        Attempt first = Graded(owner.Id, oldest, [new(fixture.TrueFalseQuestionId, "not\u2003given")]);
        db.Attempts.Add(first);
        for (int minute = 1; minute <= 51; minute++)
        {
            db.Attempts.Add(Graded(owner.Id, oldest.AddMinutes(minute), [new(fixture.TrueFalseQuestionId, "false")]));
        }

        Attempt perfect = Graded(owner.Id, oldest.AddMinutes(52),
            [new(fixture.TrueFalseQuestionId, "True"), new(fixture.CompletionQuestionId, "nests")]);
        Attempt foreign = Graded(other.Id, oldest.AddMinutes(53), []);
        Attempt open = Attempt.Start(owner.Id, original.Id, clock.GetUtcNow(), TimeSpan.FromMinutes(20));
        Attempt expired = Attempt.Start(owner.Id, original.Id, oldest, TimeSpan.FromMinutes(20));
        expired.Expire(oldest.AddMinutes(21));
        db.AddRange(perfect, foreign, open, expired);

        Passage revision = original.CreateRevision(owner.Id);
        revision.EditDraft("Replacement", "Birds build nests in summer.", original.SourceNote, original.UsageBasis);
        Question revisedTfng = revision.Questions.Single(item => item.Type == QuestionType.TrueFalseNotGiven);
        revisedTfng.SetAnswerKey("False");
        revisedTfng.SetExplanation("The new passage says otherwise.", revision.Body);
        Question revisedCompletion = revision.Questions.Single(item => item.Type == QuestionType.SentenceCompletion);
        revisedCompletion.EditDraft("Birds build ___ in summer.", revisedCompletion.SortOrder);
        revisedCompletion.SetExplanation("The passage names what birds build.", revision.Body);
        foreach (Question question in revision.Questions)
        {
            question.VerifyAnswerKey(owner.Id, clock.GetUtcNow());
        }

        revision.Publish(clock.GetUtcNow());
        original.Archive();
        db.Passages.Add(revision);
        await db.SaveChangesAsync(Ct);

        var page = Deserialize<PagedResult<MistakeItem>>(await GetJsonAsync(
            client, $"{Url}?pageSize=1&page=2&questionType=SentenceCompletion&practiceStatus=NotPracticed", owner));
        Assert.Equal(52, page.TotalCount);
        MistakeItem unanswered = Assert.Single(page.Items);
        Assert.Equal(MistakePracticeStatus.NotPracticed, unanswered.Progress.Status);
        Assert.Equal(ReadingErrorPattern.Unanswered, unanswered.OriginalErrorPattern);
        Assert.Null(unanswered.Progress.LastRetriedAt);
        var filtered = Deserialize<PagedResult<MistakeItem>>(await GetJsonAsync(
            client, $"{Url}?pageSize=1&errorPattern=TrueAsNotGiven", owner));
        Assert.Equal(1, filtered.TotalCount);
        Assert.Equal(first.Id, Assert.Single(filtered.Items).AttemptId);
        Assert.Equal(ReadingErrorPattern.TrueAsNotGiven, filtered.Items[0].OriginalErrorPattern);
        var all = Deserialize<PagedResult<MistakeItem>>(await GetJsonAsync(client, Url, owner));
        Assert.Equal(104, all.TotalCount);

        string occurrence = $"{Url}/{first.Id}/{fixture.TrueFalseQuestionId}";
        JsonElement detail = await GetJsonAsync(client, occurrence, owner);
        Assert.Equal(original.Body, detail.GetProperty("passageBody").GetString());
        Assert.Equal(original.Version, detail.GetProperty("passageVersion").GetInt32());
        foreach (string field in new[] { "correctAnswer", "acceptedVariants", "explanation", "evidenceSentence", "unspecifiedPart" })
        {
            Assert.False(detail.TryGetProperty(field, out _));
        }

        foreach (Guid ineligible in new[] { perfect.Id, open.Id, expired.Id, foreign.Id, Guid.NewGuid() })
        {
            using HttpRequestMessage request = ContentTestData.Get($"{Url}/{ineligible}/{fixture.TrueFalseQuestionId}", owner);
            using HttpResponseMessage response = await client.SendAsync(request, Ct);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        using HttpRequestMessage forbidden = ContentTestData.Get(occurrence, other);
        using HttpResponseMessage denied = await client.SendAsync(forbidden, Ct);
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        using HttpResponseMessage foreignRetry = await RetryAsync(client, occurrence, other, "True", "foreign-key");
        Assert.Equal(HttpStatusCode.NotFound, foreignRetry.StatusCode);
        using HttpResponseMessage anonymous = await client.GetAsync(Url, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.True(anonymous.Headers.CacheControl!.NoStore);

        using HttpResponseMessage practice = await RetryAsync(client, occurrence, owner, "True", "historical-key");
        practice.EnsureSuccessStatusCode();
        MistakeRetryResult result = Deserialize<MistakeRetryResult>(await ReadJsonAsync(practice));
        Assert.True(result.Retry.IsCorrect);
        Assert.Equal("True", result.Retry.CorrectAnswer);
        Assert.Equal("Birds build nests in spring.", result.Retry.EvidenceSentence);

        Attempt Graded(Guid user, DateTimeOffset submittedAt, SubmittedAnswer[] answers)
        {
            Attempt attempt = Attempt.Start(user, original.Id, submittedAt.AddMinutes(-1), TimeSpan.FromMinutes(20));
            attempt.Submit(answers, keys, Guid.NewGuid().ToString(), submittedAt);
            return attempt;
        }
    }

    [Fact]
    public async Task Retry_Is_Append_Only_Replay_Safe_And_Does_Not_Change_Exam_Results_Or_Accuracy()
    {
        TestClock clock = new();
        string database = await environment.CreateIsolatedMigratedDatabaseAsync(Ct);
        await using BandUpApiFactory factory = Factory(database, clock);
        using HttpClient client = ContentTestData.CreateClient(factory);
        ContentTestData.TestUser owner = await ContentTestData.RegisterAndLoginAsync(factory, client, "retry");
        var fixture = await ContentTestData.SeedPublishedPassageAsync(factory.Services, owner.Id, "Practice");
        Guid attemptId = await SubmitAsync(client, owner, fixture);
        string resultUrl = $"/api/attempts/{attemptId}/result";
        const string accuracyUrl = "/api/dashboard/reading-accuracy";
        JsonElement original = await GetJsonAsync(client, resultUrl, owner);
        JsonElement accuracy = (await GetJsonAsync(client, accuracyUrl, owner)).GetProperty("readingAccuracy");
        string tfng = $"{Url}/{attemptId}/{fixture.TrueFalseQuestionId}";
        string completion = $"{Url}/{attemptId}/{fixture.CompletionQuestionId}";

        using (HttpRequestMessage request = ContentTestData.Send(HttpMethod.Post, tfng + "/retry", owner,
            new { selectedAnswer = "True" }))
        {
            request.Headers.Add("Idempotency-Key", "csrf");
            request.Headers.Remove("X-Requested-With");
            using HttpResponseMessage response = await client.SendAsync(request, Ct);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.True(response.Headers.CacheControl!.NoStore);
        }

        using HttpResponseMessage empty = await RetryAsync(client, tfng, owner, " ", "empty");
        using HttpResponseMessage missingKey = await RetryAsync(client, tfng, owner, "True", null);
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, missingKey.StatusCode);

        const string sameKey = "same-key";
        Task<MistakeRetryResult>[] requests = [RetryOkAsync(tfng, "Not Given", sameKey), RetryOkAsync(tfng, "Not Given", sameKey)];
        MistakeRetryResult[] concurrent = await Task.WhenAll(requests);
        Assert.Equal(concurrent[0].Retry, concurrent[1].Retry);
        Assert.Equal(ReadingErrorPattern.TrueAsNotGiven, concurrent[0].Retry.ErrorPattern);
        Assert.Equal(1, concurrent[0].Progress.RetryCount);
        Assert.Equal(MistakePracticeStatus.NeedsPractice, concurrent[1].Progress.Status);
        using HttpResponseMessage conflict = await RetryAsync(client, tfng, owner, "True", sameKey);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);

        MistakeRetryResult completionWrong = await RetryOkAsync(completion, "wrong", sameKey);
        Assert.Equal(ReadingErrorPattern.IncorrectCompletion, completionWrong.Retry.ErrorPattern);
        Assert.Equal(MistakePracticeStatus.NeedsPractice, completionWrong.Progress.Status);

        clock.Advance(TimeSpan.FromSeconds(1));
        MistakeRetryResult correct = await RetryOkAsync(tfng, "true", "new-key");
        Assert.True(correct.Retry.IsCorrect);
        Assert.Equal(new MistakePracticeProgress(MistakePracticeStatus.AnsweredCorrectly, 2, 1, correct.Retry.RetriedAt),
            correct.Progress);
        MistakeRetryResult variant = await RetryOkAsync(completion, " A  Nest ", "variant");
        Assert.True(variant.Retry.IsCorrect);
        Assert.Null(variant.Retry.ErrorPattern);
        Assert.Equal(2, variant.Progress.RetryCount);

        MistakeRetryResult replay = await RetryOkAsync(tfng, "Not Given", sameKey);
        Assert.Equal(concurrent[0].Retry, replay.Retry);
        Assert.Equal(correct.Progress, replay.Progress);

        clock.Advance(TimeSpan.FromSeconds(1));
        MistakeRetryResult again = await RetryOkAsync(tfng, "Not Given", "intentional-repeat");
        Assert.NotEqual(replay.Retry.Id, again.Retry.Id);
        Assert.Equal(new MistakePracticeProgress(MistakePracticeStatus.NeedsPractice, 3, 1, again.Retry.RetriedAt),
            again.Progress);
        var practiced = Deserialize<PagedResult<MistakeItem>>(await GetJsonAsync(client,
            $"{Url}?practiceStatus=AnsweredCorrectly&pageSize=1", owner));
        Assert.Equal(1, practiced.TotalCount);
        Assert.Equal(fixture.CompletionQuestionId, Assert.Single(practiced.Items).QuestionId);

        MistakeRetryResult tied = await RetryOkAsync(tfng, "True", "timestamp-tie");
        Assert.Equal(again.Retry.RetriedAt, tied.Retry.RetriedAt);
        MistakeRetryOutcome latest = new[] { again.Retry, tied.Retry }.OrderByDescending(item => item.Id).First();
        Assert.Equal(new MistakePracticeProgress(
            latest.IsCorrect ? MistakePracticeStatus.AnsweredCorrectly : MistakePracticeStatus.NeedsPractice,
            4, 2, latest.RetriedAt), tied.Progress);

        Assert.True(JsonElement.DeepEquals(original, await GetJsonAsync(client, resultUrl, owner)));
        Assert.True(JsonElement.DeepEquals(accuracy,
            (await GetJsonAsync(client, accuracyUrl, owner)).GetProperty("readingAccuracy")));
        await using BandUpDbContext db = BandUpTestEnvironment.CreateContext(database);
        Assert.Equal(6, await db.MistakeRetries.CountAsync(row => row.AttemptId == attemptId, Ct));

        async Task<MistakeRetryResult> RetryOkAsync(string path, string answer, string key)
        {
            using HttpResponseMessage response = await RetryAsync(client, path, owner, answer, key);
            response.EnsureSuccessStatusCode();
            Assert.True(response.Headers.CacheControl!.NoStore);
            return Deserialize<MistakeRetryResult>(await ReadJsonAsync(response));
        }
    }

    private BandUpApiFactory Factory(string database, TestClock clock) => new(environment,
        overrides: new() { ["ConnectionStrings:Default"] = database },
        configureServices: services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(clock);
        });

    private static async Task<Guid> SubmitAsync(
        HttpClient client, ContentTestData.TestUser owner, ContentTestData.SeededPassage passage)
    {
        using HttpRequestMessage start = ContentTestData.Send(HttpMethod.Post, "/api/attempts", owner,
            new { passageId = passage.PassageId });
        using HttpResponseMessage started = await client.SendAsync(start, Ct);
        started.EnsureSuccessStatusCode();
        Guid attemptId = (await ReadJsonAsync(started)).GetProperty("id").GetGuid();
        using HttpRequestMessage submit = ContentTestData.Send(HttpMethod.Post, $"/api/attempts/{attemptId}/submit", owner,
            new { answers = new[] { new { questionId = passage.TrueFalseQuestionId, selectedAnswer = "False" },
                new { questionId = passage.CompletionQuestionId, selectedAnswer = "wrong" } } });
        submit.Headers.Add("Idempotency-Key", "original-submit");
        using HttpResponseMessage submitted = await client.SendAsync(submit, Ct);
        submitted.EnsureSuccessStatusCode();
        return attemptId;
    }

    private static async Task<HttpResponseMessage> RetryAsync(
        HttpClient client, string path, ContentTestData.TestUser owner, string answer, string? key)
    {
        using HttpRequestMessage request = ContentTestData.Send(HttpMethod.Post, path + "/retry", owner,
            new { selectedAnswer = answer });
        if (key is not null)
        {
            request.Headers.Add("Idempotency-Key", key);
        }

        return await client.SendAsync(request, Ct);
    }

    private static async Task<JsonElement> GetJsonAsync(HttpClient client, string path, ContentTestData.TestUser owner)
    {
        using HttpRequestMessage request = ContentTestData.Get(path, owner);
        using HttpResponseMessage response = await client.SendAsync(request, Ct);
        response.EnsureSuccessStatusCode();
        return await ReadJsonAsync(response);
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return document.RootElement.Clone();
    }

    private static T Deserialize<T>(JsonElement json) => json.Deserialize<T>(JsonSerialization.Options)!;
}
