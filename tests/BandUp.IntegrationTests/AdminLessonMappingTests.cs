using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Content.Admin;
using BandUp.Application.Features.Exams;
using BandUp.Application.Features.Learning.Admin;
using BandUp.Domain.Content;
using BandUp.Domain.Identity;
using BandUp.Domain.Learning;
using BandUp.Infrastructure;
using BandUp.Infrastructure.Persistence;
using BandUp.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
namespace BandUp.IntegrationTests;
[Collection(BandUpCollection.Name)]
public sealed class AdminLessonMappingTests(BandUpTestEnvironment environment)
{
    [Theory]
    [InlineData(Role.Admin)]
    [InlineData(Role.SuperAdmin)]
    public async Task Lesson_Search_And_Question_Selection_Replace_The_Global_Mapping_Page(Role role)
    {
        await using var factory = new BandUpApiFactory(environment);
        using var client = await ClientAsync(factory, role);
        string marker = Guid.NewGuid().ToString("N");
        var first = MakeLesson(marker + " alpha", QuestionType.TrueFalseNotGiven);
        var second = MakeLesson(marker + " beta", QuestionType.TrueFalseNotGiven);
        var wrong = MakeLesson(marker + " other type", QuestionType.SentenceCompletion);
        var draft = Lesson.CreateDraft(marker + " draft", "Body", QuestionType.TrueFalseNotGiven, 0);
        var archived = MakeLesson(marker + " archived", QuestionType.TrueFalseNotGiven);
        archived.Archive();
        await using (var db = BandUpTestEnvironment.CreateContext(environment.MigratedConnectionString))
        {
            db.AddRange(first, second, wrong, draft, archived);
            await db.SaveChangesAsync();
        }
        string search = $"/api/admin/lessons/suggestions?questionType=TrueFalseNotGiven&search=%20{marker.ToUpperInvariant()}%20&pageSize=1";
        var page = await client.GetFromJsonAsync<PagedResult<LessonSummary>>(search, JsonSerialization.Options);
        page!.TotalCount.ShouldBe(2);
        page.Items.Single().Id.ShouldBe(first.Id);
        (await client.GetFromJsonAsync<PagedResult<LessonSummary>>(search + "&page=2", JsonSerialization.Options))!.Items.Single().Id.ShouldBe(second.Id);
        (await client.GetAsync("/api/admin/lessons/suggestions")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await client.GetAsync("/api/admin/lesson-mappings")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        using var swagger = JsonDocument.Parse(await client.GetStringAsync("/swagger/v1/swagger.json"));
        swagger.RootElement.GetProperty("paths").TryGetProperty("/api/admin/lesson-mappings", out _).ShouldBeFalse();
        string passage = await CreateAsync(client, "/api/admin/passages", new
        { title = "Question lessons", body = "A sentence.", sourceNote = "BandUp", usageBasis = "Original" });
        string question = await CreateAsync(client, passage + "/questions", Input(first.Id));
        (await DetailsAsync(client, question)).LessonId.ShouldBe(first.Id);
        string otherQuestion = await CreateAsync(client, passage + "/questions", Input(second.Id));
        foreach (Guid id in new[] { wrong.Id, draft.Id, archived.Id, Guid.NewGuid(), Guid.Empty })
        {
            using var invalid = await client.PutAsJsonAsync(question, Input(id));
            invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await invalid.Content.ReadAsStringAsync());
            (await DetailsAsync(client, question)).LessonId.ShouldBe(first.Id);
        }
        using var changed = await client.PutAsJsonAsync(question, Input(second.Id));
        changed.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await DetailsAsync(client, question)).LessonId.ShouldBe(second.Id);
        using var cleared = await client.PutAsJsonAsync(question, Input(null));
        cleared.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await DetailsAsync(client, question)).LessonId.ShouldBeNull();
        using var relinked = await client.PutAsJsonAsync(question, Input(first.Id));
        relinked.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        using var published = await client.PostAsJsonAsync(passage + "/publish", new { reviewConfirmed = true });
        published.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        string revision = await CreateAsync(client, passage + "/revisions", new { });
        var copy = await client.GetFromJsonAsync<PassageDetails>(revision, JsonSerialization.Options);
        copy!.Questions.Count.ShouldBe(2);
        copy.Questions.ShouldContain(item => item.LessonId == first.Id);
        copy.Questions.ShouldContain(item => item.LessonId == second.Id);
        Guid passageId = Guid.Parse(passage.Split('/')[^1]);
        Guid firstId = Guid.Parse(question.Split('/')[^1]);
        Guid secondId = Guid.Parse(otherQuestion.Split('/')[^1]);
        var publicPassage = await client.GetFromJsonAsync<JsonElement>($"/api/reading/passages/{passageId}");
        var publicQuestions = publicPassage.GetProperty("questions").EnumerateArray().ToArray();
        publicQuestions.Single(item => item.GetProperty("id").GetGuid() == firstId)
            .GetProperty("relatedLessonId").GetGuid().ShouldBe(first.Id);
        string attempt = await CreateAsync(client, "/api/attempts", new { passageId });
        using var request = new HttpRequestMessage(HttpMethod.Post, attempt + "/submit")
        { Content = JsonContent.Create(new { answers = new[]
            { new { questionId = firstId, selectedAnswer = "True" }, new { questionId = secondId, selectedAnswer = "False" } } }) };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        using var submitted = await client.SendAsync(request);
        submitted.StatusCode.ShouldBe(HttpStatusCode.OK, await submitted.Content.ReadAsStringAsync());
        var result = (await submitted.Content.ReadFromJsonAsync<AttemptResultDto>(JsonSerialization.Options))!;
        result.Questions.Single(item => item.QuestionId == firstId).RelatedLessonId.ShouldBe(first.Id);
        result.Questions.Single(item => item.QuestionId == firstId).Recommendation.ShouldBeNull();
        result.Questions.Single(item => item.QuestionId == secondId).RelatedLessonId.ShouldBe(second.Id);
        result.Questions.Single(item => item.QuestionId == secondId).Recommendation!.ReasonCode
            .ShouldBe(BandUp.Application.Features.Learning.LessonRecommendationReason.QuestionMapping);
    }

    [Theory]
    [InlineData(false, HttpStatusCode.Unauthorized)]
    [InlineData(true, HttpStatusCode.Forbidden)]
    public async Task Suggestions_Require_An_Active_Administrator(bool authenticated, HttpStatusCode expected)
    {
        await using var factory = new BandUpApiFactory(environment);
        using var client = authenticated ? await ClientAsync(factory, Role.User) : factory.CreateClient();
        (await client.GetAsync("/api/admin/lessons/suggestions?questionType=TrueFalseNotGiven")).StatusCode.ShouldBe(expected);
    }
    private static object Input(Guid? lessonId) => new
    { type = "TrueFalseNotGiven", prompt = "A sentence.", sortOrder = 1, correctAnswer = "True", explanation = "Confirmed.", evidenceSentence = "A sentence.", isVerified = true, lessonId };
    private static Lesson MakeLesson(string title, QuestionType type)
    {
        var lesson = Lesson.CreateDraft(title, "Body", type, 0);
        lesson.AddExample("Evidence", "Equivalent", 1);
        lesson.Publish();
        return lesson;
    }
    private static async Task<QuestionDetails> DetailsAsync(HttpClient client, string path) =>
        (await client.GetFromJsonAsync<QuestionDetails>(path, JsonSerialization.Options))!;
    private static async Task<string> CreateAsync(HttpClient client, string path, object input)
    {
        using var response = await client.PostAsJsonAsync(path, input);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return response.Headers.Location!.OriginalString;
    }
    private async Task<HttpClient> ClientAsync(BandUpApiFactory factory, Role role)
    {
        var now = TimeProvider.System.GetUtcNow();
        var user = User.Create($"{Guid.NewGuid():N}@example.test", "Editor", "hash", now);
        user.ChangeRole(role);
        await using var db = BandUpTestEnvironment.CreateContext(environment.MigratedConnectionString);
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("Cookie", "bu_at=" + factory.Services.GetRequiredService<ITokenService>().CreateAccessToken(user.Id, role.ToString(), now).Value);
        client.DefaultRequestHeaders.Add("X-Requested-With", "bandup");
        return client;
    }
}
