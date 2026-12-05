using System.Net;
using System.Text.Json;
using BandUp.Application.Common;
using BandUp.Application.Features.Dashboard.User;
using BandUp.Application.Features.Exams;
using BandUp.Application.Features.Exams.Mistakes;
using BandUp.Application.Features.Learning;
using BandUp.Application.Features.Vocabulary;
using BandUp.Application.Features.Vocabulary.RecordVocabularyReview;
using BandUp.Application.Features.Vocabulary.SaveVocabCard;
using BandUp.Application.Features.Vocabulary.Trainer;
using BandUp.Domain.Content;
using BandUp.Domain.Exams;
using BandUp.Domain.Learning;
using BandUp.Domain.Vocabulary;
using BandUp.Infrastructure;
using BandUp.Infrastructure.Persistence;
using BandUp.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;

namespace BandUp.IntegrationTests;

[Collection(BandUpCollection.Name)]
public sealed class ReadingLearningJourneyTests(BandUpTestEnvironment environment)
{
    private const string Attempts = "/api/attempts";
    private const string Mistakes = "/api/me/mistakes";
    private const string Trainer = "/api/me/paraphrase-trainer/sessions";
    private const string Cards = "/api/vocabulary/cards";
    private const string Summary = "/api/dashboard/summary";
    private const string Reviews = "/api/dashboard/reviews";
    private const string Evidence = "The birds build nests in spring.";
    private const string WrongAnswerExplanation = "The passage confirms the season directly.";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Reading_Diagnosis_To_Practice_And_Dashboard_Survives_A_New_Login()
    {
        TestClock clock = new();
        string connection = await environment.CreateIsolatedMigratedDatabaseAsync(Ct);
        await using var factory = new BandUpApiFactory(environment,
            overrides: new() { ["ConnectionStrings:Default"] = connection },
            configureServices: services => services.AddSingleton<TimeProvider>(clock));
        using HttpClient client = ContentTestData.CreateClient(factory);
        var owner = await ContentTestData.RegisterAndLoginAsync(factory, client, "reading-journey");
        var foreign = await ContentTestData.RegisterAndLoginAsync(factory, client, "reading-other");
        Fixture fixture = await SeedAsync(connection, owner.Id, clock.GetUtcNow());

        JsonElement passage = await GetAsync(client, owner, $"/api/reading/passages/{fixture.PassageId}");
        Assert.Equal(3, passage.GetProperty("questions").GetArrayLength());
        foreach (var question in passage.GetProperty("questions").EnumerateArray())
        {
            foreach (string field in new[] { "answerKey", "correctAnswer", "acceptedVariants", "explanation",
                "evidenceSentence", "unspecifiedPart", "misleadingSentence" })
            {
                Assert.False(question.TryGetProperty(field, out _), field);
            }
        }

        JsonElement started = await SendAsync(client, owner, HttpMethod.Post, Attempts, HttpStatusCode.Created,
            new { passageId = fixture.PassageId });
        Guid attemptId = started.GetProperty("id").GetGuid();
        string attempt = $"{Attempts}/{attemptId}";
        string resultPath = attempt + "/result";
        Assert.Equal(TimeSpan.FromMinutes(20), started.GetProperty("expiresAt").GetDateTimeOffset()
            - started.GetProperty("startedAt").GetDateTimeOffset());
        await SaveAsync(fixture.CompletionId, "a nest");
        await SaveAsync(fixture.WrongId, "False");
        await SaveAsync(fixture.UnansweredId, " ");
        JsonElement resumed = await GetAsync(client, owner, attempt);
        Assert.Equal(2, resumed.GetProperty("answers").GetArrayLength());
        Assert.DoesNotContain("correctAnswer", resumed.GetRawText(), StringComparison.OrdinalIgnoreCase);
        await SendAsync(client, owner, HttpMethod.Get, resultPath, HttpStatusCode.Conflict);

        string submitPath = attempt + "/submit";
        JsonElement raw = await SendAsync(client, owner, HttpMethod.Post, submitPath, HttpStatusCode.OK, new { }, "exam");
        Assert.True(JsonElement.DeepEquals(raw,
            await SendAsync(client, owner, HttpMethod.Post, submitPath, HttpStatusCode.OK, new { }, "exam")));
        Assert.True(JsonElement.DeepEquals(raw, await GetAsync(client, owner, resultPath)));
        var result = Read<AttemptResultDto>(raw);
        Assert.Equal((1, 3), (result.RawScore, result.TotalQuestions));
        var correct = Assert.Single(result.Questions, question => question.QuestionId == fixture.CompletionId);
        Assert.True(correct.IsCorrect);
        Assert.Equal("a nest", correct.SelectedAnswer);
        Assert.Null(correct.ErrorPattern);
        var wrong = Assert.Single(result.Questions, question => question.QuestionId == fixture.WrongId);
        Assert.Equal(ReadingErrorPattern.TrueAsFalse, wrong.ErrorPattern);
        Assert.Equal(Evidence, wrong.EvidenceSentence);
        Assert.Equal(WrongAnswerExplanation, wrong.Explanation);
        var unanswered = Assert.Single(result.Questions, question => question.QuestionId == fixture.UnansweredId);
        Assert.Equal(ReadingErrorPattern.Unanswered, unanswered.ErrorPattern);
        Assert.Null(unanswered.SelectedAnswer);
        Assert.Null(unanswered.EvidenceSentence);
        Assert.Equal("The size of the nests.", unanswered.UnspecifiedPart);
        Assert.Equal(Evidence, unanswered.MisleadingSentence);
        var summary = Read<DashboardSummaryDto>(await GetAsync(client, owner, Summary));
        Assert.Equal(1, summary.CompletedReadingAttempts);
        Assert.Equal(2, summary.MistakesNeedingPracticeCount);
        var recommendation = Assert.IsType<LessonRecommendationDto>(wrong.Recommendation);
        Assert.Equal(fixture.LessonId, recommendation.LessonId);
        Assert.Equal(recommendation, summary.SuggestedLesson?.Recommendation);
        Assert.Equal(recommendation,
            Assert.Single(summary.NextActions, action => action.Kind == DashboardActionKind.StartLesson).Recommendation);

        string retryPath = $"{Mistakes}/{attemptId}/{fixture.WrongId}/retry";
        var mistakes = Read<PagedResult<MistakeItem>>(await GetAsync(client, owner, Mistakes));
        Assert.Equal(2, mistakes.TotalCount);
        Assert.All(mistakes.Items, item => Assert.Equal(attemptId, item.AttemptId));
        var retry = Read<MistakeRetryResult>(await SendAsync(client, owner, HttpMethod.Post, retryPath,
            HttpStatusCode.OK, new { selectedAnswer = "True" }, "retry"));
        Assert.Equal(MistakePracticeStatus.AnsweredCorrectly, retry.Progress.Status);
        Assert.Equal(1, Read<DashboardSummaryDto>(await GetAsync(client, owner, Summary)).MistakesNeedingPracticeCount);

        clock.Advance(TimeSpan.FromSeconds(1));
        string lessonPath = $"/api/lessons/{fixture.LessonId}";
        Assert.True(Read<LessonDto>(await GetAsync(client, owner, lessonPath)).HasPracticeExercises);
        JsonElement completion = await SendAsync(client, owner, HttpMethod.Put, lessonPath + "/completion",
            HttpStatusCode.OK, new { });
        var learned = Read<DashboardSummaryDto>(await GetAsync(client, owner, Summary));
        Assert.Equal(1, learned.CompletedLessons);
        Assert.Null(learned.SuggestedLesson);

        var lesson = Read<TrainerSessionDto>(await SendAsync(client, owner, HttpMethod.Post, Trainer, HttpStatusCode.Created,
            new { mode = "LessonPractice", lessonId = fixture.LessonId }));
        Assert.Equal(fixture.LessonId, lesson.LessonId);
        var lessonExercise = Assert.Single(lesson.Exercises);
        Assert.Equal(fixture.LessonSource, lessonExercise.SourceSentence);
        var lessonAnswer = await AnswerAsync(client, owner, lesson, lessonExercise, correct: true, "lesson");
        DateOnly practiceDate = ParaphraseReviewCalendar.DateAt(clock.GetUtcNow());
        Assert.Equal(new TrainerScheduleDto(true, practiceDate.AddDays(2), 2, 1), lessonAnswer.Scheduling);

        var contextual = Read<TrainerSessionDto>(await SendAsync(client, owner, HttpMethod.Post, Trainer,
            HttpStatusCode.Created, new { mode = "ReadingMistakes", attemptId }));
        var direct = Assert.Single(contextual.Exercises, exercise => exercise.SourceSentence == Evidence);
        Assert.Single(contextual.Exercises, exercise => exercise.SourceSentence == fixture.LessonSource);
        var contextualAnswer = await AnswerAsync(client, owner, contextual, direct, correct: false, "original-error");
        Assert.Equal(new TrainerScheduleDto(true, practiceDate.AddDays(1), 1, 0), contextualAnswer.Scheduling);
        Guid vocabularyId = await CatalogTestData.SeedAsync(connection, "nest", "A bird's home", Evidence);
        await using (var vocabularyDb = BandUpTestEnvironment.CreateContext(connection))
        {
            await vocabularyDb.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO content.question_vocabulary (question_id, vocabulary_id) VALUES ({fixture.CompletionId}, {vocabularyId})");
        }
        var card = Read<SavedVocabCardDto>(await SendAsync(client, owner, HttpMethod.Post, Cards, HttpStatusCode.Created,
            new { vocabularyId, sourceQuestionId = fixture.CompletionId }));
        Assert.Equal(practiceDate.AddDays(1), card.DueDate);

        // A new HTTP client and login recover durable feature state without the original cookies.
        using HttpClient fresh = ContentTestData.CreateClient(factory);
        var signedIn = await ContentTestData.LoginAgainAsync(fresh, owner);
        var recoveredResult = Read<AttemptResultDto>(await GetAsync(fresh, signedIn, resultPath));
        Assert.Equal(result.RawScore, recoveredResult.RawScore);
        Assert.Equal(result.ErrorPatterns.ToArray(), recoveredResult.ErrorPatterns.ToArray());
        var recoveredQuestion = Assert.Single(recoveredResult.Questions, question => question.QuestionId == fixture.WrongId);
        Assert.Equal(fixture.LessonId, recoveredQuestion.RelatedLessonId);
        Assert.Null(recoveredQuestion.Recommendation);
        var recoveredRetry = Read<MistakeRetryResult>(await SendAsync(fresh, signedIn, HttpMethod.Post, retryPath,
            HttpStatusCode.OK, new { selectedAnswer = "True" }, "retry"));
        Assert.Equal(retry.Retry, recoveredRetry.Retry);
        Assert.Equal(retry.Progress, recoveredRetry.Progress);
        Assert.True(JsonElement.DeepEquals(completion, await SendAsync(fresh, signedIn, HttpMethod.Put,
            lessonPath + "/completion", HttpStatusCode.OK, new { })));
        string sessionPath = $"{Trainer}/{contextual.Id}";
        var recovered = Read<TrainerSessionDto>(await GetAsync(fresh, signedIn, sessionPath));
        Assert.Equal(contextualAnswer, Assert.Single(recovered.Exercises, exercise => exercise.Id == direct.Id).Answer);
        Assert.Equal(contextualAnswer, await AnswerAsync(fresh, signedIn, contextual, direct, correct: false, "original-error"));
        var savedCards = Read<PagedResult<VocabCardDto>>(await GetAsync(fresh, signedIn, Cards));
        Assert.Equal(card.Id, Assert.Single(savedCards.Items).Id);

        await SendAsync(fresh, foreign, HttpMethod.Get, resultPath, HttpStatusCode.NotFound);
        await SendAsync(fresh, foreign, HttpMethod.Get, sessionPath, HttpStatusCode.NotFound);
        Assert.Empty(Read<PagedResult<MistakeItem>>(await GetAsync(fresh, foreign, Mistakes)).Items);
        Assert.Empty(Read<PagedResult<VocabCardDto>>(await GetAsync(fresh, foreign, Cards)).Items);
        Assert.False(Read<LessonDto>(await GetAsync(fresh, foreign, lessonPath)).IsCompleted);

        clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal((1, 1, 2), ReviewCounts(await GetAsync(fresh, signedIn, Reviews)));
        Assert.Equal((0, 0, 0), ReviewCounts(await GetAsync(fresh, foreign, Reviews)));
        var dueActions = Read<DashboardSummaryDto>(await GetAsync(fresh, signedIn, Summary)).NextActions;
        Assert.Equal(new[] { DashboardActionKind.ReviewParaphrases, DashboardActionKind.ReviewVocabulary,
            DashboardActionKind.ReviewReadingResult }, dueActions.Select(action => action.Kind));
        var due = Read<TrainerSessionDto>(await SendAsync(fresh, signedIn, HttpMethod.Post, Trainer,
            HttpStatusCode.Created, new { mode = "DueReviews" }));
        var dueExercise = Assert.Single(due.Exercises);
        Assert.Equal(Evidence, dueExercise.SourceSentence);
        Assert.True((await AnswerAsync(fresh, signedIn, due, dueExercise, correct: true, "due")).Scheduling.Applied);
        Assert.Equal((1, 0, 1), ReviewCounts(await GetAsync(fresh, signedIn, Reviews)));

        string reviewPath = $"/api/vocabulary/reviews/{card.ReviewId}/complete";
        var vocabularyReview = Read<VocabularyReviewDto>(await SendAsync(fresh, signedIn, HttpMethod.Post, reviewPath,
            HttpStatusCode.OK, new { isCorrect = true }));
        Assert.Equal(2, vocabularyReview.LeitnerBox);
        Assert.Equal((0, 0, 0), ReviewCounts(await GetAsync(fresh, signedIn, Reviews)));
        await SendAsync(fresh, signedIn, HttpMethod.Delete, $"{Cards}/{card.Id}", HttpStatusCode.NoContent, new { });
        Assert.Empty(Read<PagedResult<VocabCardDto>>(await GetAsync(fresh, signedIn, Cards)).Items);
        Assert.Equal((0, 0, 0), ReviewCounts(await GetAsync(fresh, signedIn, Reviews)));
        await SendAsync(fresh, signedIn, HttpMethod.Post, reviewPath, HttpStatusCode.NotFound, new { isCorrect = true });

        Task<JsonElement> SaveAsync(Guid id, string answer) => SendAsync(client, owner, HttpMethod.Put,
            $"{attempt}/answers/{id}", HttpStatusCode.OK, new { selectedAnswer = answer });
    }

    private static async Task<Fixture> SeedAsync(string connection, Guid author, DateTimeOffset now)
    {
        // Fictional test fixtures are published only inside the isolated test container.
        Passage passage = Passage.CreateDraft("Synthetic Reading journey", Evidence, "Synthetic fixture",
            "Original test material", author);
        var wrong = passage.AddQuestion(QuestionType.TrueFalseNotGiven, "The birds build nests in spring.", 1);
        wrong.SetAnswerKey("True");
        wrong.SetExplanation(WrongAnswerExplanation, Evidence);
        var completion = passage.AddQuestion(QuestionType.SentenceCompletion, "The birds build ____.", 2);
        completion.SetAnswerKey("nests", ["a nest"]);
        completion.SetExplanation("The passage names what the birds make.", Evidence);
        var unanswered = passage.AddQuestion(QuestionType.TrueFalseNotGiven, "The nests are small.", 3);
        unanswered.SetAnswerKey("Not Given");
        unanswered.SetExplanation("No size is stated.", misleadingSentence: Evidence, unspecifiedPart: "The size of the nests.");
        foreach (var question in passage.Questions)
        {
            question.VerifyAnswerKey(author, now);
        }
        passage.Publish(now);

        Lesson lesson = Lesson.CreateDraft("Recognizing stated facts", "Compare the claim to the passage.",
            QuestionType.TrueFalseNotGiven, 1);
        const string lessonSource = "The fictional library opens at noon.";
        lesson.AddExample(lessonSource, "The library opens at midday.", 1);
        lesson.Publish();
        var direct = ParaphrasePair.CreateExerciseDraft(author, Evidence, "Spring is when the birds make nests.",
            "The birds build nests in winter.", "The birds avoid building nests.", "The equivalent preserves the season.",
            wrong.Id, null);
        var lessonPair = ParaphrasePair.CreateExerciseDraft(author, lessonSource, "The library opens at midday.",
            "The library closes at noon.", "The library opens at dawn.", "Noon and midday are equivalent here.",
            null, lesson.Id);
        direct.ApproveExercise(author, now);
        lessonPair.ApproveExercise(author, now);
        await using var db = BandUpTestEnvironment.CreateContext(connection);
        db.AddRange(passage, lesson, direct, lessonPair);
        await db.SaveChangesAsync(Ct);
        await db.Questions.Where(question => question.Id == wrong.Id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(question => question.LessonId, lesson.Id), Ct);
        await db.SaveChangesAsync(Ct);
        return new(passage.Id, wrong.Id, completion.Id, unanswered.Id, lesson.Id, lessonSource);
    }

    private static async Task<TrainerAnswerDto> AnswerAsync(HttpClient client, ContentTestData.TestUser user,
        TrainerSessionDto session, TrainerExerciseDto exercise, bool correct, string key)
    {
        string equivalent = exercise.SourceSentence == Evidence
            ? "Spring is when the birds make nests." : "The library opens at midday.";
        var option = correct ? Assert.Single(exercise.Options, item => item.Text == equivalent)
            : exercise.Options.First(item => item.Text != equivalent);
        return Read<SubmitTrainerAnswerDto>(await SendAsync(client, user, HttpMethod.Post, $"{Trainer}/{session.Id}/answers",
            HttpStatusCode.OK, new { exerciseId = exercise.Id, optionId = option.Id }, key)).Answer;
    }

    private static (int, int, int) ReviewCounts(JsonElement response)
    {
        var widget = Read<DashboardReviewsResponse>(response).Reviews;
        return widget.State == DashboardWidgetState.Empty ? (0, 0, 0)
            : (widget.Data!.DueVocabularyCount, widget.Data.DueParaphraseCount, widget.Data.TotalDueCount);
    }

    private static Task<JsonElement> GetAsync(HttpClient client, ContentTestData.TestUser user, string path) =>
        SendAsync(client, user, HttpMethod.Get, path, HttpStatusCode.OK);

    private static async Task<JsonElement> SendAsync(HttpClient client, ContentTestData.TestUser user, HttpMethod method,
        string path, HttpStatusCode expected, object? body = null, string? key = null)
    {
        using HttpRequestMessage request = method == HttpMethod.Get
            ? ContentTestData.Get(path, user) : ContentTestData.Send(method, path, user, body);
        if (key is not null)
        {
            request.Headers.Add("Idempotency-Key", key);
        }
        using HttpResponseMessage response = await client.SendAsync(request, Ct);
        string json = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == expected, $"{method} {path}: expected {expected}, received {response.StatusCode}. {json}");
        if (response.StatusCode == HttpStatusCode.NoContent)
        {
            return default;
        }
        using JsonDocument document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static T Read<T>(JsonElement json) => json.Deserialize<T>(JsonSerialization.Options)!;

    private sealed record Fixture(Guid PassageId, Guid WrongId, Guid CompletionId, Guid UnansweredId, Guid LessonId,
        string LessonSource);
}
