using System.Net;
using System.Text.Json;
using BandUp.Application.Abstractions;
using BandUp.Domain.Content;
using BandUp.Domain.Identity;
using BandUp.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace BandUp.IntegrationTests;

[Collection(BandUpCollection.Name)]
public sealed class MatchingHeadingsTests(BandUpTestEnvironment environment)
{
    [Fact]
    public async Task Heading_groups_validate_atomically_and_review_uses_the_archived_layout()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        TestClock clock = new();
        string connection = await environment.CreateIsolatedMigratedDatabaseAsync(ct);
        await using var factory = new BandUpApiFactory(environment,
            overrides: new() { ["ConnectionStrings:Default"] = connection },
            configureServices: services => services.AddSingleton<TimeProvider>(clock));
        using HttpClient client = ContentTestData.CreateClient(factory);
        var learner = await ContentTestData.RegisterAndLoginAsync(factory, client, "matching-learner");
        var author = User.Create("headings-author@example.test", "Headings author", "test-hash", clock.GetUtcNow());
        author.ChangeRole(Role.Admin);
        await using (var db = BandUpTestEnvironment.CreateContext(connection))
        {
            db.Users.Add(author);
            await db.SaveChangesAsync(ct);
        }

        var tokenService = factory.Services.GetRequiredService<ITokenService>();
        var admin = new ContentTestData.TestUser(author.Id,
            "bu_at=" + tokenService.CreateAccessToken(author.Id, Role.Admin.ToString(), clock.GetUtcNow()).Value, author.Email);
        Guid lesson = await ContentTestData.SeedLessonAsync(factory.Services, "Finding main ideas",
            QuestionType.MatchingHeadings, 1, publish: true, mapAsDefault: false);
        string[] paragraphs =
        [
            "🌲 Trees shaded the street.",
            "Workers checked the sensors.",
            "The timetable changed.",
            "The team wrote a report.",
        ];
        var paragraphIds = Enumerable.Range(0, paragraphs.Length).Select(_ => Guid.NewGuid()).ToArray();
        Guid firstGroup = Guid.NewGuid(), secondGroup = Guid.NewGuid();
        QuestionOption[] firstBank =
        [
            new(Guid.NewGuid(), "Street cooling"), new(Guid.NewGuid(), "Monitoring"), new(Guid.NewGuid(), "Road repairs"),
        ];
        QuestionOption[] secondBank =
        [
            new(firstBank[0].Id, "Rescheduling"), new(Guid.NewGuid(), "Sharing results"), new(Guid.NewGuid(), "Forecasting"),
        ];
        HeadingLayout layout = Layout(paragraphs, firstBank);
        const string adminCatalog = "/api/admin/passages";
        var badLayout = new HeadingLayout([layout.Paragraphs[0] with { Start = 1 }, .. layout.Paragraphs.Skip(1)], layout.HeadingGroups);
        await Send(admin, HttpMethod.Post, adminCatalog, HttpStatusCode.BadRequest, PassageInput(paragraphs, badLayout));
        Guid passage = Id(await Send(admin, HttpMethod.Post, adminCatalog, HttpStatusCode.Created, PassageInput(paragraphs, layout)));
        string editor = $"{adminCatalog}/{passage}";
        string catalog = $"/api/reading/passages/{passage}";
        await Send(learner, HttpMethod.Get, catalog, HttpStatusCode.NotFound);
        await Send(learner, HttpMethod.Post, editor + "/questions", HttpStatusCode.Forbidden, Slot(0, firstBank[0].Id));
        Guid one = await Add(0, firstBank[0].Id);
        await Send(admin, HttpMethod.Post, editor + "/publish", HttpStatusCode.Conflict, new { reviewConfirmed = true });
        await Send(admin, HttpMethod.Post, editor + "/questions", HttpStatusCode.BadRequest, Slot(1, secondBank[1].Id));
        await Send(admin, HttpMethod.Post, editor + "/questions", HttpStatusCode.Conflict, Slot(1, firstBank[0].Id));
        Guid two = await Add(1, firstBank[1].Id);
        Guid three = await Add(2, secondBank[0].Id);
        Guid four = await Add(3, secondBank[1].Id);
        await Send(admin, HttpMethod.Post, editor + "/publish", HttpStatusCode.NoContent, new { reviewConfirmed = true });

        JsonElement published = await Send(learner, HttpMethod.Get, catalog, HttpStatusCode.OK);
        AssertSafe(published);
        Assert.Equal(firstGroup, published.GetProperty("questions")[0].GetProperty("headingGroupId").GetGuid());
        Assert.Equal(paragraphIds[0], published.GetProperty("questions")[0].GetProperty("paragraphId").GetGuid());
        Assert.Equal(lesson, published.GetProperty("questions")[0].GetProperty("relatedLessonId").GetGuid());
        var publicRanges = published.GetProperty("headingLayout").GetProperty("paragraphs");
        var secondRange = publicRanges[1];
        Assert.Equal(paragraphs[1], published.GetProperty("body").GetString()!.Substring(
            secondRange.GetProperty("start").GetInt32(), secondRange.GetProperty("length").GetInt32()));
        Assert.Equal(2, published.GetProperty("headingLayout").GetProperty("headingGroups").GetArrayLength());

        Guid exercise = Id(await Send(admin, HttpMethod.Post, "/api/admin/paraphrase-exercises", HttpStatusCode.Created, new
        {
            sourceSentence = "Trees shaded the street.", equivalentSentence = "The road was in the shadow of the trees.",
            distractorOne = "The trees covered the whole city.", distractorTwo = "The trees were planted indoors.",
            exerciseExplanation = "The equivalent preserves the location and the trees' effect.", questionId = one, lessonId = lesson,
        }));
        await Send(admin, HttpMethod.Post, $"/api/admin/paraphrase-exercises/{exercise}/approve", HttpStatusCode.NoContent,
            new { reviewConfirmed = true });
        string lessonPath = $"/api/lessons/{lesson}";
        Assert.True((await Send(learner, HttpMethod.Get, lessonPath, HttpStatusCode.OK))
            .GetProperty("hasPracticeExercises").GetBoolean());

        Guid attemptId = Id(await Send(learner, HttpMethod.Post, "/api/attempts", HttpStatusCode.Created, new { passageId = passage }));
        string attempt = $"/api/attempts/{attemptId}";
        string resume = attempt + "?includePassage=true";
        await Send(null, HttpMethod.Get, resume, HttpStatusCode.Unauthorized);
        await Send(admin, HttpMethod.Get, resume, HttpStatusCode.NotFound);
        await Send(learner, HttpMethod.Get, attempt + "/result", HttpStatusCode.Conflict);
        await Save(one, firstBank[0].Id);
        await Save(two, firstBank[1].Id);
        await Save(three, secondBank[0].Id);
        var rejected = await Save(two, firstBank[0].Id, HttpStatusCode.BadRequest);
        Assert.True(rejected.GetProperty("errors").TryGetProperty("selectedAnswer", out _));
        await Save(two, secondBank[1].Id, HttpStatusCode.BadRequest);
        JsonElement before = (await Send(learner, HttpMethod.Get, attempt, HttpStatusCode.OK)).GetProperty("answers");
        JsonElement rejectedSubmit = await Send(learner, HttpMethod.Post, attempt + "/submit", HttpStatusCode.BadRequest, new
        {
            answers = new[] { Answer(four, secondBank[1].Id), Answer(one, firstBank[1].Id) },
        }, "heading-submit");
        Assert.True(rejectedSubmit.GetProperty("errors").TryGetProperty("answers", out _));
        Assert.True(JsonElement.DeepEquals(before, (await Send(learner, HttpMethod.Get, attempt, HttpStatusCode.OK)).GetProperty("answers")));

        Guid revision = Id(await Send(admin, HttpMethod.Post, editor + "/revisions", HttpStatusCode.Created, new { }));
        string revisedEditor = $"{adminCatalog}/{revision}";
        JsonElement copied = await Send(admin, HttpMethod.Get, revisedEditor, HttpStatusCode.OK);
        var copies = copied.GetProperty("questions");
        Assert.NotEqual(one, Id(copies[0]));
        Assert.False(copies[0].GetProperty("answerKey").GetProperty("isVerified").GetBoolean());
        Assert.True(JsonElement.DeepEquals(published.GetProperty("headingLayout"), copied.GetProperty("headingLayout")));

        string[] revisedParagraphs = ["🌲🌳 More trees shaded the street.", .. paragraphs.Skip(1)];
        var revisedBank = firstBank.ToArray();
        revisedBank[0] = revisedBank[0] with { Text = "New description of street cooling" };
        await Send(admin, HttpMethod.Put, revisedEditor, HttpStatusCode.BadRequest, PassageInput(revisedParagraphs, null));
        await Send(admin, HttpMethod.Put, revisedEditor, HttpStatusCode.NoContent,
            PassageInput(revisedParagraphs, Layout(revisedParagraphs, revisedBank)));
        Guid[] keys = [firstBank[0].Id, firstBank[1].Id, secondBank[0].Id, secondBank[1].Id];
        for (int index = 0; index < keys.Length; index++)
        {
            await Send(admin, HttpMethod.Put, $"{revisedEditor}/questions/{Id(copies[index])}", HttpStatusCode.NoContent,
                Slot(index, keys[index]));
        }

        await Send(admin, HttpMethod.Post, revisedEditor + "/publish", HttpStatusCode.NoContent, new { reviewConfirmed = true });
        await Send(learner, HttpMethod.Get, catalog, HttpStatusCode.NotFound);
        Assert.False((await Send(learner, HttpMethod.Get, lessonPath, HttpStatusCode.OK))
            .GetProperty("hasPracticeExercises").GetBoolean());
        JsonElement archived = (await Send(learner, HttpMethod.Get, resume, HttpStatusCode.OK)).GetProperty("passage");
        AssertSafe(archived);
        Assert.Equal(string.Join("\n\n", paragraphs), archived.GetProperty("body").GetString());
        Assert.True(JsonElement.DeepEquals(published.GetProperty("headingLayout"), archived.GetProperty("headingLayout")));

        // The two headings may swap in a single request even though either individual save would conflict.
        var swap = new { answers = new[] { Answer(one, firstBank[1].Id), Answer(two, firstBank[0].Id) } };
        JsonElement result = await Send(learner, HttpMethod.Post, attempt + "/submit", HttpStatusCode.OK, swap, "heading-submit");
        Assert.Equal(1, result.GetProperty("rawScore").GetInt32());
        Assert.Equal(4, result.GetProperty("totalQuestions").GetInt32());
        Assert.True(JsonElement.DeepEquals(archived.GetProperty("headingLayout"), result.GetProperty("headingLayout")));
        JsonElement review = result.GetProperty("questions")[0];
        Assert.Equal("Street cooling", review.GetProperty("correctAnswer").GetString());
        Assert.Equal(firstBank[0].Id, review.GetProperty("correctOptionId").GetGuid());
        Assert.Equal("IncorrectSelection", review.GetProperty("errorPattern").GetString());
        Assert.Equal(lesson, review.GetProperty("recommendation").GetProperty("lessonId").GetGuid());
        Assert.True(JsonElement.DeepEquals(result, await Send(learner, HttpMethod.Post, attempt + "/submit",
            HttpStatusCode.OK, swap, "heading-submit")));

        string mistake = $"/api/me/mistakes/{attemptId}/{one}";
        AssertSafe(await Send(learner, HttpMethod.Get, mistake, HttpStatusCode.OK));
        await Send(admin, HttpMethod.Get, mistake, HttpStatusCode.NotFound);
        // A single-question retry may choose a heading used by another submitted slot.
        JsonElement retry = (await Send(learner, HttpMethod.Post, mistake + "/retry", HttpStatusCode.OK,
            Answer(one, firstBank[0].Id), "retry")).GetProperty("retry");
        Assert.True(retry.GetProperty("isCorrect").GetBoolean());
        Assert.Equal("Street cooling", retry.GetProperty("correctAnswer").GetString());

        var accuracy = (await Send(learner, HttpMethod.Get, "/api/dashboard/reading-accuracy", HttpStatusCode.OK))
            .GetProperty("readingAccuracy").GetProperty("data").GetProperty("byQuestionType");
        JsonElement headings = Assert.Single(accuracy.EnumerateArray(),
            row => row.GetProperty("questionType").GetString() == "MatchingHeadings");
        Assert.Equal(4, headings.GetProperty("totalQuestions").GetInt32());
        Assert.Equal(1, headings.GetProperty("correctAnswers").GetInt32());

        HeadingLayout Layout(string[] text, QuestionOption[] bank)
        {
            int position = 0;
            HeadingParagraph[] ranges = new HeadingParagraph[text.Length];
            for (int index = 0; index < text.Length; index++)
            {
                ranges[index] = new(paragraphIds[index], position, text[index].Length);
                position += text[index].Length + 2;
            }

            return new(ranges, [new(firstGroup, "Choose one heading.", bank), new(secondGroup, "Choose one heading.", secondBank)]);
        }

        object Slot(int index, Guid option) => new
        {
            type = "MatchingHeadings", prompt = "Choose the best heading.", sortOrder = index + 1,
            headingGroupId = index < 2 ? firstGroup : secondGroup, paragraphId = paragraphIds[index],
            correctOptionId = option, explanation = "This heading expresses the main idea.", isVerified = true,
            lessonId = index == 0 ? (Guid?)lesson : null,
        };

        async Task<Guid> Add(int index, Guid option) => Id(await Send(admin, HttpMethod.Post, editor + "/questions",
            HttpStatusCode.Created, Slot(index, option)));

        Task<JsonElement> Save(Guid id, Guid option, HttpStatusCode status = HttpStatusCode.OK) =>
            Send(learner, HttpMethod.Put, $"{attempt}/answers/{id}", status, Answer(id, option));

        async Task<JsonElement> Send(ContentTestData.TestUser? user, HttpMethod method, string path,
            HttpStatusCode status, object? body = null, string? idempotencyKey = null)
        {
            using var request = user is null ? new HttpRequestMessage(method, path) : ContentTestData.Send(method, path, user, body);
            if (idempotencyKey is not null)
            {
                request.Headers.Add("Idempotency-Key", idempotencyKey);
            }

            using var response = await client.SendAsync(request, ct);
            string payload = await response.Content.ReadAsStringAsync(ct);
            Assert.True(response.StatusCode == status, $"{method} {path}: expected {status}, got {response.StatusCode} {payload}");
            if (payload.Length == 0)
            {
                return default;
            }

            using var json = JsonDocument.Parse(payload);
            return json.RootElement.Clone();
        }
    }

    private static object PassageInput(string[] paragraphs, HeadingLayout? layout) => new
    {
        title = "A trial of street trees", body = string.Join("\n\n", paragraphs),
        sourceNote = "BandUp", usageBasis = "Original", headingLayout = layout,
    };

    private static object Answer(Guid questionId, Guid optionId) =>
        new { questionId, selectedAnswer = optionId.ToString("D") };

    private static Guid Id(JsonElement element) => element.GetProperty("id").GetGuid();

    private static void AssertSafe(JsonElement value)
    {
        foreach (string field in new[] { "answerKey", "correctAnswer", "correctOptionId", "acceptedVariants", "explanation", "evidenceSentence" })
        {
            Assert.DoesNotContain($"\"{field}\"", value.GetRawText(), StringComparison.OrdinalIgnoreCase);
        }
    }
}
