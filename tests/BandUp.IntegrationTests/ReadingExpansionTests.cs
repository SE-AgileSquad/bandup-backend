using System.Net;
using System.Text.Json;
using BandUp.Application.Abstractions;
using BandUp.Domain.Content;
using BandUp.Domain.Exams;
using BandUp.Domain.Identity;
using BandUp.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace BandUp.IntegrationTests;

[Collection(BandUpCollection.Name)]
public sealed class ReadingExpansionTests(BandUpTestEnvironment environment)
{
    private const string Evidence = "The team used 2 small sensors.";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Migration_leaves_legacy_keys_and_submitted_grades_intact()
    {
        string connection = await environment.CreateIsolatedMigratedDatabaseAsync(Ct);
        await using var db = BandUpTestEnvironment.CreateContext(connection);
        string[] migrations = db.Database.GetMigrations().ToArray();
        int index = Array.FindIndex(migrations, name => name.EndsWith("_AddReadingSingleChoiceAndShortAnswer", StringComparison.Ordinal));
        Assert.True(index > 0);
        await db.GetService<IMigrator>().MigrateAsync(migrations[index - 1], Ct);
        var now = DateTimeOffset.UtcNow;
        var author = User.Create("historical-reading@example.test", "Test author", "test-hash", now);
        var passage = Passage.CreateDraft("Historical passage", Evidence, "Test source", "Original", author.Id);
        db.Users.Add(author);
        await db.SaveChangesAsync(Ct);

        Guid id = Guid.NewGuid();
        Guid keyId = Guid.NewGuid();
        const string answer = "2 small sensors";
        string[] variants = ["small sensors"];
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO content.passages (id, title, body, source_note, usage_basis, status, version, created_by, published_at)
                VALUES ({passage.Id}, {passage.Title}, {passage.Body}, {passage.SourceNote}, {passage.UsageBasis},
                    'Published', 1, {author.Id}, {now});
            INSERT INTO content.questions (id, passage_id, type, prompt, sort_order, status)
                VALUES ({id}, {passage.Id}, 'SentenceCompletion', 'The team used ___', 1, 'Published');
            INSERT INTO content.answer_keys (id, question_id, correct_answer, accepted_variants, verified_by, verified_at)
                VALUES ({keyId}, {id}, {answer}, {variants}, {author.Id}, {now});
            """, Ct);
        Attempt attempt = Attempt.Start(author.Id, passage.Id, now, TimeSpan.FromMinutes(20));
        attempt.Submit([new(id, answer)], [new(id, QuestionType.SentenceCompletion, answer, variants)], "legacy", now);
        db.Attempts.Add(attempt);
        await db.SaveChangesAsync(Ct);

        db.ChangeTracker.Clear();
        await db.Database.MigrateAsync(Ct);
        Question migrated = await db.Questions.Include(item => item.AnswerKey).SingleAsync(Ct);
        Assert.Null(migrated.Settings);
        Assert.Equal(variants, migrated.AnswerKey!.AcceptedVariants);
        Assert.Equal(1, (await db.Attempts.SingleAsync(Ct)).RawScore);
        Assert.True((await db.AttemptAnswers.SingleAsync(Ct)).IsCorrect);
        Assert.False(db.Database.HasPendingModelChanges());
    }

    [Fact]
    public async Task Downgrade_rejects_limited_sentence_completion_and_preserves_the_saved_settings()
    {
        string connection = await environment.CreateIsolatedMigratedDatabaseAsync(Ct);
        var now = DateTimeOffset.UtcNow;
        var author = User.Create("limited-completion@example.test", "Test author", "test-hash", now);
        var passage = Passage.CreateDraft("Cooling", Evidence, "Test source", "Original", author.Id);
        Question question = passage.AddQuestion(QuestionType.SentenceCompletion, "The team used ___", 1);
        AnswerWordLimit limit = new(2, 1);
        question.SetSettings(null, limit);
        question.SetAnswerKey("2 small sensors", ["small sensors"]);
        question.SetExplanation("The passage names the equipment.", Evidence);
        question.VerifyAnswerKey(author.Id, now, passage.Body);
        passage.Publish(now);

        string[] laterMigrations;
        await using (var db = BandUpTestEnvironment.CreateContext(connection))
        {
            db.AddRange(author, passage);
            await db.SaveChangesAsync(Ct);
            string[] migrations = db.Database.GetMigrations().ToArray();
            int index = Array.FindIndex(migrations, name => name.EndsWith("_AddReadingSingleChoiceAndShortAnswer", StringComparison.Ordinal));
            Assert.True(index > 0);
            laterMigrations = migrations[(index + 1)..];
            await db.GetService<IMigrator>().MigrateAsync(migrations[index], Ct);

            var failure = await Assert.ThrowsAsync<PostgresException>(
                () => db.GetService<IMigrator>().MigrateAsync(migrations[index - 1], Ct));
            Assert.Contains("Cannot downgrade with persisted Reading question settings.", failure.MessageText);
        }

        await using var verify = BandUpTestEnvironment.CreateContext(connection);
        Question saved = await verify.Questions.Include(item => item.AnswerKey).SingleAsync(Ct);
        Assert.Equal(question.Id, saved.Id);
        Assert.Equal(QuestionType.SentenceCompletion, saved.Type);
        Assert.Equal(QuestionStatus.Published, saved.Status);
        Assert.Equal(limit, saved.Settings?.WordLimit);
        Assert.Equal("2 small sensors", saved.AnswerKey!.CorrectAnswer);
        Assert.Equal(new[] { "small sensors" }, saved.AnswerKey.AcceptedVariants);
        Assert.Equal(laterMigrations, await verify.Database.GetPendingMigrationsAsync(Ct));
    }

    [Fact]
    public async Task Admin_publish_through_deadline_review_and_mistake_retry_uses_the_original_version()
    {
        TestClock clock = new();
        string connection = await environment.CreateIsolatedMigratedDatabaseAsync(Ct);
        await using var factory = new BandUpApiFactory(environment,
            overrides: new() { ["ConnectionStrings:Default"] = connection },
            configureServices: services => services.AddSingleton<TimeProvider>(clock));
        using HttpClient client = ContentTestData.CreateClient(factory);
        var learner = await ContentTestData.RegisterAndLoginAsync(factory, client, "reading-expansion");
        var author = User.Create("reading-author@example.test", "Reading author", "test-hash", clock.GetUtcNow());
        author.ChangeRole(Role.Admin);
        await using (var db = BandUpTestEnvironment.CreateContext(connection))
        {
            db.Users.Add(author);
            await db.SaveChangesAsync(Ct);
        }

        var tokenService = factory.Services.GetRequiredService<ITokenService>();
        var admin = new ContentTestData.TestUser(author.Id,
            "bu_at=" + tokenService.CreateAccessToken(author.Id, Role.Admin.ToString(), clock.GetUtcNow()).Value, author.Email);
        var options = new[] { "Sensors", "Fans", "Mirrors", "Lights" }
            .Select(text => new QuestionOption(Guid.NewGuid(), text)).ToArray();
        Guid lessonId = await ContentTestData.SeedLessonAsync(factory.Services, "Finding short answers",
            QuestionType.ShortAnswer, 1, publish: true, mapAsDefault: false);
        Guid passageId = Id(await SendAsync(admin, HttpMethod.Post, "/api/admin/passages", HttpStatusCode.Created,
            new { title = "Cooling", body = Evidence, sourceNote = "Test source", usageBasis = "Original" }));
        string adminPassage = $"/api/admin/passages/{passageId}";
        string authorQuestions = adminPassage + "/questions";
        var choiceInput = new
        {
            type = "SingleChoice", prompt = "What did the team use?", sortOrder = 1, options,
            correctOptionId = options[0].Id, explanation = "The source names sensors.", evidenceSentence = Evidence, isVerified = true,
        };
        await SendAsync(admin, HttpMethod.Post, authorQuestions, HttpStatusCode.BadRequest,
            choiceInput with { correctOptionId = Guid.NewGuid() });
        Guid choice = Id(await SendAsync(admin, HttpMethod.Post, authorQuestions, HttpStatusCode.Created, choiceInput));
        var shortInput = new
        {
            type = "ShortAnswer", prompt = "What equipment did the team use?", sortOrder = 2,
            correctAnswer = "small sensors", acceptedVariants = new[] { "sensors" },
            wordLimit = new { maxWords = 2, maxNumbers = 0 },
            explanation = "The equipment named in the source is sensors.", evidenceSentence = Evidence,
            isVerified = true, lessonId,
        };
        await SendAsync(admin, HttpMethod.Post, authorQuestions, HttpStatusCode.Conflict,
            shortInput with { acceptedVariants = new[] { "sensor" } });
        Guid shortAnswer = Id(await SendAsync(admin, HttpMethod.Post, authorQuestions, HttpStatusCode.Created, shortInput));
        var completionInput = new
        {
            type = "SentenceCompletion", prompt = "The team used ___", sortOrder = 3,
            correctAnswer = "2 small sensors", explanation = "The source states the quantity and equipment.",
            evidenceSentence = Evidence, isVerified = true,
        };
        Guid legacy = Id(await SendAsync(admin, HttpMethod.Post, authorQuestions, HttpStatusCode.Created, completionInput));
        Guid limited = Id(await SendAsync(admin, HttpMethod.Post, authorQuestions, HttpStatusCode.Created, new
        {
            completionInput.type, completionInput.prompt, sortOrder = 4,
            correctAnswer = "2", completionInput.explanation, completionInput.evidenceSentence, completionInput.isVerified,
            wordLimit = new { maxWords = 0, maxNumbers = 1 },
        }));
        await SendAsync(admin, HttpMethod.Put, $"{authorQuestions}/{limited}", HttpStatusCode.BadRequest, completionInput);
        await SendAsync(admin, HttpMethod.Post, adminPassage + "/publish", HttpStatusCode.NoContent, new { reviewConfirmed = true });

        string catalog = $"/api/reading/passages/{passageId}";
        JsonElement passage = await SendAsync(learner, HttpMethod.Get, catalog, HttpStatusCode.OK);
        AssertSafe(passage);
        Assert.Equal(options.Select(option => option.Id), passage.GetProperty("questions")[0].GetProperty("options")
            .EnumerateArray().Select(Id));
        Assert.Equal(lessonId, passage.GetProperty("questions")[1].GetProperty("relatedLessonId").GetGuid());
        Assert.False(passage.GetProperty("questions")[2].TryGetProperty("wordLimit", out _));
        Assert.Equal(0, passage.GetProperty("questions")[3].GetProperty("wordLimit").GetProperty("maxWords").GetInt32());

        string manual = "/api/attempts/" + Id(await SendAsync(learner, HttpMethod.Post, "/api/attempts",
            HttpStatusCode.Created, new { passageId }));
        JsonElement graded = await SendAsync(learner, HttpMethod.Post, manual + "/submit", HttpStatusCode.OK, new
        {
            answers = new[]
            {
                new { questionId = choice, selectedAnswer = options[0].Id.ToString("D").ToUpperInvariant() },
                new { questionId = shortAnswer, selectedAnswer = " SENSORS " },
                new { questionId = legacy, selectedAnswer = "2 small sensors" },
                new { questionId = limited, selectedAnswer = "2" },
            },
        }, "manual");
        Assert.Equal(4, graded.GetProperty("rawScore").GetInt32());

        var attemptId = Id(await SendAsync(learner, HttpMethod.Post, "/api/attempts", HttpStatusCode.Created, new { passageId }));
        string attempt = $"/api/attempts/{attemptId}";
        await SaveAsync(choice, Guid.NewGuid().ToString("D"), HttpStatusCode.BadRequest);
        await SaveAsync(choice, options[1].Id.ToString("D").ToUpperInvariant());
        await SaveAsync(shortAnswer, "2 small sensors");
        await SaveAsync(limited, "2");
        await SendAsync(learner, HttpMethod.Post, attempt + "/submit", HttpStatusCode.BadRequest,
            new { answers = new[] { new { questionId = choice, selectedAnswer = "Sensors" } } }, "invalid-option");
        await SendAsync(learner, HttpMethod.Get, attempt + "/result", HttpStatusCode.Conflict);

        Guid revision = Id(await SendAsync(admin, HttpMethod.Post, adminPassage + "/revisions", HttpStatusCode.Created, new { }));
        JsonElement copied = (await SendAsync(admin, HttpMethod.Get, $"/api/admin/passages/{revision}", HttpStatusCode.OK))
            .GetProperty("questions")[0];
        Assert.NotEqual(choice, Id(copied));
        Assert.Equal(options[0].Id, copied.GetProperty("answerKey").GetProperty("correctOptionId").GetGuid());
        Assert.False(copied.GetProperty("answerKey").GetProperty("isVerified").GetBoolean());
        await SendAsync(admin, HttpMethod.Delete, adminPassage, HttpStatusCode.NoContent, new { });
        await SendAsync(learner, HttpMethod.Get, catalog, HttpStatusCode.NotFound);
        await SendAsync(admin, HttpMethod.Get, attempt + "?includePassage=true", HttpStatusCode.NotFound);
        JsonElement resumed = await SendAsync(learner, HttpMethod.Get, attempt + "?includePassage=true", HttpStatusCode.OK);
        Assert.Equal(passageId, Id(resumed.GetProperty("passage")));
        AssertSafe(resumed);

        clock.Advance(TimeSpan.FromMinutes(21));
        JsonElement result = await SendAsync(learner, HttpMethod.Post, attempt + "/submit", HttpStatusCode.OK,
            new
            {
                answers = new[]
                {
                    new { questionId = choice, selectedAnswer = Guid.NewGuid().ToString("D") },
                    new { questionId = legacy, selectedAnswer = "2 small sensors" },
                },
            }, "deadline");
        Assert.Equal(1, result.GetProperty("rawScore").GetInt32());
        Assert.Equal(4, result.GetProperty("totalQuestions").GetInt32());
        JsonElement choiceReview = result.GetProperty("questions")[0];
        Assert.Equal(options[1].Id.ToString("D"), choiceReview.GetProperty("selectedAnswer").GetString());
        Assert.Equal(options[0].Id, choiceReview.GetProperty("correctOptionId").GetGuid());
        Assert.Equal("Sensors", choiceReview.GetProperty("correctAnswer").GetString());
        Assert.Equal("IncorrectSelection", choiceReview.GetProperty("errorPattern").GetString());
        Assert.Equal("WordLimitExceeded", result.GetProperty("questions")[1].GetProperty("errorPattern").GetString());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("questions")[2].GetProperty("selectedAnswer").ValueKind);
        Assert.True(JsonElement.DeepEquals(result, await SendAsync(learner, HttpMethod.Get, attempt + "/result", HttpStatusCode.OK)));

        string mistakes = $"/api/me/mistakes/{attemptId}";
        AssertSafe(await SendAsync(learner, HttpMethod.Get, $"{mistakes}/{choice}", HttpStatusCode.OK));
        await SendAsync(learner, HttpMethod.Post, $"{mistakes}/{choice}/retry", HttpStatusCode.BadRequest,
            new { selectedAnswer = "Sensors" }, "wrong-shape");
        JsonElement retry = (await SendAsync(learner, HttpMethod.Post, $"{mistakes}/{choice}/retry", HttpStatusCode.OK,
            new { selectedAnswer = options[0].Id.ToString("D") }, "choice")).GetProperty("retry");
        Assert.True(retry.GetProperty("isCorrect").GetBoolean());
        Assert.Equal(options[0].Id, retry.GetProperty("correctOptionId").GetGuid());
        Assert.True((await SendAsync(learner, HttpMethod.Post, $"{mistakes}/{shortAnswer}/retry", HttpStatusCode.OK,
            new { selectedAnswer = "SENSORS" }, "variant")).GetProperty("retry").GetProperty("isCorrect").GetBoolean());
        JsonElement accuracy = (await SendAsync(learner, HttpMethod.Get, "/api/dashboard/reading-accuracy", HttpStatusCode.OK))
            .GetProperty("readingAccuracy").GetProperty("data");
        Assert.Equal("SingleChoice", accuracy.GetProperty("byQuestionType")[2].GetProperty("questionType").GetString());
        Assert.Equal("ShortAnswer", accuracy.GetProperty("byQuestionType")[3].GetProperty("questionType").GetString());
        Assert.Equal(8, accuracy.GetProperty("totalQuestions").GetInt32());
        Assert.Equal(5, accuracy.GetProperty("correctAnswers").GetInt32());

        Task<JsonElement> SaveAsync(Guid id, string answer, HttpStatusCode status = HttpStatusCode.OK) =>
            SendAsync(learner, HttpMethod.Put, $"{attempt}/answers/{id}", status, new { selectedAnswer = answer });

        async Task<JsonElement> SendAsync(ContentTestData.TestUser user, HttpMethod method, string path,
            HttpStatusCode status, object? body = null, string? idempotencyKey = null)
        {
            using var request = ContentTestData.Send(method, path, user, body);
            if (idempotencyKey is not null)
            {
                request.Headers.Add("Idempotency-Key", idempotencyKey);
            }

            using var response = await client.SendAsync(request, Ct);
            string payload = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == status, $"{method} {path}: expected {status}, got {response.StatusCode} {payload}");
            if (payload.Length == 0)
            {
                return default;
            }

            using var json = JsonDocument.Parse(payload);
            return json.RootElement.Clone();
        }
    }

    private static Guid Id(JsonElement element) => element.GetProperty("id").GetGuid();

    private static void AssertSafe(JsonElement value)
    {
        foreach (string field in new[] { "answerKey", "correctAnswer", "correctOptionId", "acceptedVariants", "explanation", "evidenceSentence" })
        {
            Assert.DoesNotContain($"\"{field}\"", value.GetRawText(), StringComparison.OrdinalIgnoreCase);
        }
    }
}
