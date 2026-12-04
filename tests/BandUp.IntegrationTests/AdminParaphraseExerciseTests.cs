using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Vocabulary.Admin;
using BandUp.Domain.Content;
using BandUp.Domain.Identity;
using BandUp.Domain.Learning;
using BandUp.Domain.Vocabulary;
using BandUp.Infrastructure;
using BandUp.Infrastructure.Persistence;
using BandUp.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BandUp.IntegrationTests;

[Collection(BandUpCollection.Name)]
public sealed class AdminParaphraseExerciseTests(BandUpTestEnvironment environment)
{
    private const string Url = "/api/admin/paraphrase-exercises";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Admin_Lifecycle_Keeps_Review_Examples_And_Freezes_Approved_Exercise_Content()
    {
        string database = await environment.CreateIsolatedMigratedDatabaseAsync(Ct);
        await using BandUpApiFactory factory = Factory(database);
        using HttpClient learner = ContentTestData.CreateClient(factory);
        ContentTestData.TestUser owner = await ContentTestData.RegisterAndLoginAsync(factory, learner, "paraphrase");
        var (author, authorClient) = await AdminClientAsync(factory, database, Role.Admin);
        var (reviewer, reviewerClient) = await AdminClientAsync(factory, database, Role.SuperAdmin);
        using HttpClient editor = authorClient;
        using HttpClient review = reviewerClient;
        var passage = await ContentTestData.SeedPublishedPassageAsync(factory.Services, author, "Exercise source");
        Guid lesson = await ContentTestData.SeedLessonAsync(factory.Services, "Paraphrase lesson",
            QuestionType.TrueFalseNotGiven, 1, publish: true, mapAsDefault: false);
        await using BandUpDbContext db = BandUpTestEnvironment.CreateContext(database);
        ParaphrasePair legacy = ParaphrasePair.CreateDraft(
            "Birds build nests in spring.", "In spring, birds make nests.", author, passage.TrueFalseQuestionId);
        legacy.Approve();
        db.ParaphrasePairs.Add(legacy);
        await db.SaveChangesAsync(Ct);

        using HttpResponseMessage anonymous = await learner.GetAsync(Url, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        ParaphraseExerciseInput input = ValidInput() with { QuestionId = passage.TrueFalseQuestionId, LessonId = lesson };
        using HttpRequestMessage learnerRequest = ContentTestData.Send(HttpMethod.Post, Url, owner, input);
        using HttpResponseMessage denied = await learner.SendAsync(learnerRequest, Ct);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.False((await ReadAsync(editor, legacy.Id)).IsTrainerEligible);
        await PostExpectAsync(review, $"{Url}/{legacy.Id}/approve", new { reviewConfirmed = true }, HttpStatusCode.Conflict);

        Guid id = await CreateAsync(editor, input);
        ParaphraseExerciseDetails draft = await ReadAsync(editor, id);
        Assert.Equal(ParaphrasePairStatus.Draft, draft.Status);
        Assert.Equal(author, draft.CreatedBy);
        Assert.Equal(lesson, draft.LessonId);
        Assert.False(draft.IsTrainerEligible);
        ParaphraseExerciseInput edited = input with { DistractorTwo = "Birds only build nests in winter." };
        await PutExpectAsync(editor, id, edited, HttpStatusCode.NoContent);
        await PostExpectAsync(review, $"{Url}/{id}/approve", new { reviewConfirmed = false }, HttpStatusCode.Conflict);
        await PostExpectAsync(review, $"{Url}/{id}/approve", new { reviewConfirmed = true }, HttpStatusCode.NoContent);
        ParaphraseExerciseDetails approved = await ReadAsync(editor, id);
        Assert.Equal(ParaphrasePairStatus.Approved, approved.Status);
        Assert.Equal(reviewer, approved.TrainerApprovedBy);
        Assert.NotNull(approved.TrainerApprovedAt);
        Assert.True(approved.IsTrainerEligible);
        Assert.Equal(edited.DistractorTwo, approved.DistractorTwo);

        var page = await editor.GetFromJsonAsync<PagedResult<ParaphraseExerciseDetails>>(
            Url + "?pageSize=1&status=Approved", JsonSerialization.Options, Ct);
        Assert.NotNull(page);
        Assert.Equal(2, page.TotalCount);
        Assert.Single(page.Items);
        await PutExpectAsync(editor, id, edited with { EquivalentSentence = "A replacement answer." }, HttpStatusCode.Conflict);

        Guid unapprovedId = await CreateAsync(editor, input with { EquivalentSentence = "In spring, birds assemble nests." });
        Assert.Equal(ParaphrasePairStatus.Draft, (await ReadAsync(editor, unapprovedId)).Status);

        Guid attemptId = await StartAsync(learner, owner, passage.PassageId);
        using (HttpRequestMessage openResult = ContentTestData.Get($"/api/attempts/{attemptId}/result", owner))
        using (HttpResponseMessage hidden = await learner.SendAsync(openResult, Ct))
        {
            Assert.Equal(HttpStatusCode.Conflict, hidden.StatusCode);
        }

        await SubmitAsync(learner, owner, attemptId);
        JsonElement pairs = await ReviewPairsAsync(learner, owner, attemptId, passage.TrueFalseQuestionId);
        Assert.Equal(2, pairs.GetArrayLength());
        Assert.DoesNotContain(pairs.EnumerateArray(), pair => pair.GetProperty("id").GetGuid() == unapprovedId);
        AssertPair(legacy.Id, legacy.SourceSentence, legacy.EquivalentSentence);
        AssertPair(id, input.SourceSentence, input.EquivalentSentence);

        ContentTestData.TestUser other = await ContentTestData.RegisterAndLoginAsync(factory, learner, "other-paraphrase");
        using (HttpRequestMessage foreignResult = ContentTestData.Get($"/api/attempts/{attemptId}/result", other))
        using (HttpResponseMessage hidden = await learner.SendAsync(foreignResult, Ct))
        {
            Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        }

        Lesson linkedLesson = await db.Lessons.SingleAsync(item => item.Id == lesson, Ct);
        linkedLesson.Archive();
        await db.SaveChangesAsync(Ct);
        Assert.False((await ReadAsync(editor, id)).IsTrainerEligible);

        await PostExpectAsync(review, $"{Url}/{id}/withdraw", new { }, HttpStatusCode.NoContent);
        ParaphraseExerciseDetails withdrawn = await ReadAsync(editor, id);
        await PostExpectAsync(editor, $"{Url}/{id}/withdraw", new { }, HttpStatusCode.NoContent);
        Assert.Equal(reviewer, withdrawn.TrainerWithdrawnBy);
        Assert.NotNull(withdrawn.TrainerWithdrawnAt);
        Assert.False(withdrawn.IsTrainerEligible);
        Assert.Equal(ParaphrasePairStatus.Approved, withdrawn.Status);
        Assert.Equal(withdrawn, await ReadAsync(editor, id));
        await PutExpectAsync(editor, id, edited, HttpStatusCode.Conflict);
        Assert.True(JsonElement.DeepEquals(pairs,
            await ReviewPairsAsync(learner, owner, attemptId, passage.TrueFalseQuestionId)));

        void AssertPair(Guid pairId, string sourceSentence, string equivalentSentence)
        {
            JsonElement pair = Assert.Single(pairs.EnumerateArray(), item => item.GetProperty("id").GetGuid() == pairId);
            Assert.Equal(new[] { "equivalentSentence", "id", "sourceSentence" },
                pair.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
            Assert.Equal(sourceSentence, pair.GetProperty("sourceSentence").GetString());
            Assert.Equal(equivalentSentence, pair.GetProperty("equivalentSentence").GetString());
        }
    }

    [Fact]
    public async Task Admin_Rejects_Invalid_Fields_And_Requires_Published_Links_For_Approval()
    {
        string database = await environment.CreateIsolatedMigratedDatabaseAsync(Ct);
        await using BandUpApiFactory factory = Factory(database);
        var (author, client) = await AdminClientAsync(factory, database, Role.Admin);
        using HttpClient editor = client;
        ParaphraseExerciseInput input = ValidInput();
        foreach (var invalid in new[]
        {
            input with { DistractorOne = " birds MAKE\t nests in the spring. " },
            input with { DistractorTwo = "" },
            input with { ExerciseExplanation = null! },
            input with { QuestionId = Guid.NewGuid() },
            input with { LessonId = Guid.NewGuid() },
            input with { SourceSentence = new string('x', ParaphrasePair.MaxExerciseSentenceLength + 1) },
        })
        {
            await PostExpectAsync(editor, Url, invalid, HttpStatusCode.BadRequest);
        }

        await using BandUpDbContext db = BandUpTestEnvironment.CreateContext(database);
        Passage draft = Passage.CreateDraft("Draft passage", input.SourceSentence, "Original", "Original", author);
        Question linkedQuestion = draft.AddQuestion(QuestionType.TrueFalseNotGiven, input.SourceSentence, 1);
        Lesson linkedLesson = Lesson.CreateDraft("Draft lesson", "Lesson body", QuestionType.TrueFalseNotGiven, 1);
        db.AddRange(draft, linkedLesson);
        await db.SaveChangesAsync(Ct);

        Guid id = await CreateAsync(editor, input with { QuestionId = linkedQuestion.Id, LessonId = linkedLesson.Id });
        await PostExpectAsync(editor, $"{Url}/{id}/approve", new { reviewConfirmed = true }, HttpStatusCode.Conflict);
        Assert.Equal(ParaphrasePairStatus.Draft, (await ReadAsync(editor, id)).Status);
        await PutExpectAsync(editor, id, input, HttpStatusCode.NoContent);
        await PostExpectAsync(editor, $"{Url}/{id}/approve", new { reviewConfirmed = true }, HttpStatusCode.NoContent);
        Assert.True((await ReadAsync(editor, id)).IsTrainerEligible);
        await PostExpectAsync(editor, $"{Url}/{id}/withdraw", new { }, HttpStatusCode.NoContent);
        Assert.False((await ReadAsync(editor, id)).IsTrainerEligible);
        await PostExpectAsync(editor, $"{Url}/{id}/approve", new { reviewConfirmed = true }, HttpStatusCode.Conflict);
    }

    private BandUpApiFactory Factory(string database) =>
        new(environment, overrides: new() { ["ConnectionStrings:Default"] = database });

    private static async Task<(Guid Id, HttpClient Client)> AdminClientAsync(
        BandUpApiFactory factory, string database, Role role)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        User actor = User.Create($"paraphrase-{Guid.NewGuid():N}@example.test", "Reviewer", "test-hash", now);
        actor.ChangeRole(role);
        await using BandUpDbContext db = BandUpTestEnvironment.CreateContext(database);
        db.Users.Add(actor);
        await db.SaveChangesAsync(Ct);

        HttpClient client = ContentTestData.CreateClient(factory);
        string token = factory.Services.GetRequiredService<ITokenService>()
            .CreateAccessToken(actor.Id, role.ToString(), now).Value;
        client.DefaultRequestHeaders.Add("Cookie", $"bu_at={token}");
        client.DefaultRequestHeaders.Add("X-Requested-With", "bandup");
        return (actor.Id, client);
    }

    private static ParaphraseExerciseInput ValidInput() => new(
        "Birds build nests in spring.", "Birds make nests in the spring.", "Birds leave their nests in spring.",
        "Birds never build nests.", "Build and make both describe creating the nest, while the season stays the same.");

    private static async Task<Guid> CreateAsync(HttpClient client, ParaphraseExerciseInput input)
    {
        using HttpResponseMessage response = await client.PostAsJsonAsync(Url, input, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Guid id = body.GetProperty("id").GetGuid();
        Assert.Equal($"{Url}/{id}", response.Headers.Location?.OriginalString);
        return id;
    }

    private static async Task PutExpectAsync(
        HttpClient client, Guid id, ParaphraseExerciseInput input, HttpStatusCode expected)
    {
        using HttpResponseMessage response = await client.PutAsJsonAsync($"{Url}/{id}", input, Ct);
        Assert.Equal(expected, response.StatusCode);
    }

    private static async Task PostExpectAsync(HttpClient client, string path, object input, HttpStatusCode expected)
    {
        using HttpResponseMessage response = await client.PostAsJsonAsync(path, input, Ct);
        Assert.Equal(expected, response.StatusCode);
    }

    private static async Task<ParaphraseExerciseDetails> ReadAsync(HttpClient client, Guid id) =>
        (await client.GetFromJsonAsync<ParaphraseExerciseDetails>($"{Url}/{id}", JsonSerialization.Options, Ct))!;

    private static async Task<Guid> StartAsync(HttpClient client, ContentTestData.TestUser owner, Guid passageId)
    {
        using HttpRequestMessage start = ContentTestData.Send(HttpMethod.Post, "/api/attempts", owner, new { passageId });
        using HttpResponseMessage started = await client.SendAsync(start, Ct);
        started.EnsureSuccessStatusCode();
        return (await started.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
    }

    private static async Task SubmitAsync(HttpClient client, ContentTestData.TestUser owner, Guid attemptId)
    {
        using HttpRequestMessage submit = ContentTestData.Send(HttpMethod.Post, $"/api/attempts/{attemptId}/submit", owner, new { });
        submit.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        using HttpResponseMessage submitted = await client.SendAsync(submit, Ct);
        submitted.EnsureSuccessStatusCode();
    }

    private static async Task<JsonElement> ReviewPairsAsync(
        HttpClient client, ContentTestData.TestUser owner, Guid attemptId, Guid questionId)
    {
        using HttpRequestMessage request = ContentTestData.Get($"/api/attempts/{attemptId}/result", owner);
        using HttpResponseMessage response = await client.SendAsync(request, Ct);
        response.EnsureSuccessStatusCode();
        JsonElement result = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        return result.GetProperty("questions").EnumerateArray()
            .Single(question => question.GetProperty("questionId").GetGuid() == questionId).GetProperty("paraphrasePairs");
    }
}
