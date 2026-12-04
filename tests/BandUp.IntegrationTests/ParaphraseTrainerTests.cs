using System.Data.Common;
using System.Net;
using System.Text.Json;
using BandUp.Application.Features.Vocabulary.Trainer;
using BandUp.Domain.Content;
using BandUp.Domain.Learning;
using BandUp.Domain.Vocabulary;
using BandUp.Infrastructure;
using BandUp.Infrastructure.Persistence;
using BandUp.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BandUp.IntegrationTests;

[Collection(BandUpCollection.Name)]
public sealed class ParaphraseTrainerTests(BandUpTestEnvironment environment)
{
    private const string Url = "/api/me/paraphrase-trainer/sessions";
    private const string CorrectText = "Visitors could enter for free.";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Selection_Recovery_Ownership_And_Withdrawal_Keep_Reading_History_Intact()
    {
        TestClock clock = new();
        string database = await environment.CreateIsolatedMigratedDatabaseAsync(Ct);
        await using BandUpApiFactory factory = Factory(database, clock);
        using HttpClient client = ContentTestData.CreateClient(factory);
        var owner = await ContentTestData.RegisterAndLoginAsync(factory, client, "trainer-owner");
        var other = await ContentTestData.RegisterAndLoginAsync(factory, client, "trainer-other");
        var passage = await ContentTestData.SeedPublishedPassageAsync(factory.Services, owner.Id, "Original");
        Guid lesson = await ContentTestData.SeedLessonAsync(factory.Services, "Mapped lesson",
            QuestionType.TrueFalseNotGiven, 1, publish: true, mapAsDefault: true);
        Guid archivedLessonId = await ContentTestData.SeedLessonAsync(factory.Services, "Archived lesson",
            QuestionType.TrueFalseNotGiven, 2, publish: true, mapAsDefault: false);
        await using BandUpDbContext db = BandUpTestEnvironment.CreateContext(database);
        Lesson archivedLesson = await db.Lessons.SingleAsync(item => item.Id == archivedLessonId, Ct);
        archivedLesson.Archive();
        var direct = Pair(owner.Id, "Direct mistake", passage.TrueFalseQuestionId);
        var mapped = Pair(owner.Id, "Mapped mistake", lessonId: lesson);
        var correctOnly = Pair(owner.Id, "Completion question", passage.CompletionQuestionId);
        var withdrawn = Pair(owner.Id, "Withdrawn", passage.TrueFalseQuestionId);
        withdrawn.WithdrawExercise(owner.Id, clock.GetUtcNow());
        var legacy = ParaphrasePair.CreateDraft("Legacy", "Original pair", owner.Id, passage.TrueFalseQuestionId);
        legacy.Approve();
        db.AddRange(direct, mapped, correctOnly, withdrawn, legacy,
            Pair(owner.Id, "Archived link", passage.TrueFalseQuestionId, archivedLessonId),
            Pair(owner.Id, "Draft", passage.TrueFalseQuestionId, approved: false));
        db.ParaphrasePairs.AddRange(Enumerable.Range(1, 6).Select(number => Pair(owner.Id, $"General {number}")));
        await db.SaveChangesAsync(Ct);

        Guid attemptId = await SubmitReadingAsync(client, owner, passage, correctCompletion: true);
        string readingResult = $"/api/attempts/{attemptId}/result";
        JsonElement original = await GetJsonAsync(client, owner, readingResult);
        using HttpResponseMessage anonymous = await client.GetAsync($"{Url}/{Guid.NewGuid()}", Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        var forbiddenStart = await StartAsync(client, other, "ReadingMistakes", attemptId,
            expected: HttpStatusCode.NotFound);
        Assert.Equal("NOT_FOUND", forbiddenStart.GetProperty("code").GetString());
        using HttpRequestMessage openRequest = ContentTestData.Send(HttpMethod.Post, "/api/attempts", owner,
            new { passageId = passage.PassageId });
        using HttpResponseMessage open = await client.SendAsync(openRequest, Ct);
        open.EnsureSuccessStatusCode();
        Guid openId = (await ReadJsonAsync(open)).GetProperty("id").GetGuid();
        await StartAsync(client, owner, "ReadingMistakes", openId, expected: HttpStatusCode.NotFound);
        JsonElement raw = await StartAsync(client, owner, "ReadingMistakes", attemptId);
        TrainerSessionDto session = Read<TrainerSessionDto>(raw);
        Assert.Equal(new[] { "Direct mistake", "Mapped mistake" }, session.Exercises.Select(item => item.SourceSentence));
        Assert.Equal(TrainerSessionStatus.Active, session.Status);
        Assert.All(session.Exercises, item =>
        {
            Assert.Equal(3, item.Options.Select(option => option.Id).Distinct().Count());
            Assert.Null(item.Answer);
        });
        Assert.DoesNotContain("correctOptionId", raw.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("explanation", raw.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Guid id = session.Id!.Value;
        Assert.True(JsonElement.DeepEquals(raw, await GetJsonAsync(client, owner, $"{Url}/{id}")));
        using HttpRequestMessage foreignGet = ContentTestData.Get($"{Url}/{id}", other);
        using HttpResponseMessage foreign = await client.SendAsync(foreignGet, Ct);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        var foreignAnswer = await AnswerAsync(client, other, id, session.Exercises[0].Id,
            Correct(session.Exercises[0]), "foreign");
        Assert.Equal(HttpStatusCode.NotFound, foreignAnswer.Status);

        direct.WithdrawExercise(owner.Id, clock.GetUtcNow());
        await db.SaveChangesAsync(Ct);
        var unavailable = await AnswerAsync(client, owner, id, session.Exercises[0].Id,
            Correct(session.Exercises[0]), "withdrawn");
        Assert.Equal("TRAINER_EXERCISE_STALE", unavailable.Body.GetProperty("code").GetString());
        var invalid = await AnswerAsync(client, owner, id, session.Exercises[1].Id, Guid.NewGuid(), "invalid");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.Status);
        var mappedAnswer = await AnswerAsync(client, owner, id, session.Exercises[1].Id,
            Correct(session.Exercises[1]), "mapped");
        var finished = Read<SubmitTrainerAnswerDto>(mappedAnswer.Body);
        Assert.Equal(HttpStatusCode.OK, mappedAnswer.Status);
        Assert.Equal(TrainerSessionStatus.Completed, finished.Status);
        Assert.Equal(1, finished.Progress.Unavailable);
        Assert.True(finished.Answer.Scheduling.Applied);
        Assert.True(JsonElement.DeepEquals(original, await GetJsonAsync(client, owner, readingResult)));

        Guid repeat = await SubmitReadingAsync(client, owner, passage, correctCompletion: false);
        var second = Read<TrainerSessionDto>(await StartAsync(client, owner, "ReadingMistakes", repeat));
        Assert.Equal(new[] { "Completion question", "Mapped mistake" }, second.Exercises.Select(item => item.SourceSentence));
        var repeated = await AnswerAsync(client, owner, second.Id!.Value, second.Exercises[1].Id,
            Correct(second.Exercises[1]), "mapped-again");
        Assert.Equal(HttpStatusCode.OK, repeated.Status);
        Assert.False(Read<SubmitTrainerAnswerDto>(repeated.Body).Answer.Scheduling.Applied);
        Assert.Equal("TRAINER_ANSWER_CONFLICT", (await AnswerAsync(client, owner, second.Id!.Value,
            second.Exercises[0].Id, Correct(second.Exercises[0]), "mapped-again")).Body.GetProperty("code").GetString());
        Assert.Equal(1, await db.ReviewItems.CountAsync(item => item.UserId == owner.Id && item.ParaphrasePairId == mapped.Id, Ct));
        mapped.WithdrawExercise(owner.Id, clock.GetUtcNow());
        await db.SaveChangesAsync(Ct);

        var general = Read<TrainerSessionDto>(await StartAsync(client, owner, "GeneralPractice"));
        Assert.Equal(5, general.Exercises.Count);
        Assert.All(general.Exercises, item => Assert.StartsWith("General ", item.SourceSentence!));
        clock.Advance(TimeSpan.FromMinutes(15));
        var late = await AnswerAsync(client, owner, general.Id!.Value, general.Exercises[0].Id,
            Correct(general.Exercises[0]), "late");
        Assert.Equal("TRAINER_SESSION_EXPIRED", late.Body.GetProperty("code").GetString());
        var expired = Read<TrainerSessionDto>(await GetJsonAsync(client, owner, $"{Url}/{general.Id}"));
        Assert.Equal(TrainerSessionStatus.Expired, expired.Status);
        Assert.All(expired.Exercises, item => Assert.Empty(item.Options));
        var replay = await AnswerAsync(client, owner, id, session.Exercises[1].Id, Correct(session.Exercises[1]), "mapped");
        Assert.Equal(finished.Answer, Read<SubmitTrainerAnswerDto>(replay.Body).Answer);
    }

    [Fact]
    public async Task Concurrent_Sessions_Consume_One_Review_Opportunity_And_Leave_Vocabulary_Alone()
    {
        const string zone = "Asia/Tehran";
        TestClock clock = new();
        string database = await environment.CreateIsolatedMigratedDatabaseAsync(Ct);
        await using BandUpApiFactory factory = Factory(database, clock);
        using HttpClient client = ContentTestData.CreateClient(factory);
        var owner = await ContentTestData.RegisterAndLoginAsync(factory, client, "trainer-srs");
        DateTimeOffset initialNow = new DateTimeOffset(clock.GetUtcNow().UtcDateTime.Date.AddHours(22));
        clock.Advance(initialNow - clock.GetUtcNow());
        DateOnly today = DateOnly.FromDateTime(initialNow.UtcDateTime);
        await using BandUpDbContext db = BandUpTestEnvironment.CreateContext(database);
        var pair = Pair(owner.Id, "General");
        VocabCard card = VocabCard.Create(owner.Id, "waive", "They waived the fee.", initialNow.AddDays(-1));
        ReviewItem vocab = ReviewItem.ScheduleVocabulary(card, today);
        db.AddRange(pair, card, vocab);
        await db.SaveChangesAsync(Ct);

        var empty = Read<TrainerSessionDto>(await StartAsync(client, owner, "DueReviews", timeZone: zone,
            expected: HttpStatusCode.OK));
        Assert.Equal(TrainerSessionStatus.Empty, empty.Status);
        Assert.Null(empty.Id);
        var one = Read<TrainerSessionDto>(await StartAsync(client, owner, "GeneralPractice", timeZone: zone));
        var two = Read<TrainerSessionDto>(await StartAsync(client, owner, "GeneralPractice", timeZone: zone));
        var first = Assert.Single(one.Exercises);
        var second = Assert.Single(two.Exercises);
        Guid firstSessionId = one.Id!.Value;
        Guid secondSessionId = two.Id!.Value;
        var initial = await Task.WhenAll(
            AnswerAsync(client, owner, firstSessionId, first.Id, Correct(first), "first"),
            AnswerAsync(client, owner, firstSessionId, first.Id, Correct(first), "first"),
            AnswerAsync(client, owner, secondSessionId, second.Id, Correct(second), "second"));
        Assert.All(initial, reply => Assert.Equal(HttpStatusCode.OK, reply.Status));
        TrainerAnswerDto[] initialAnswers = [.. initial.Select(reply => Read<SubmitTrainerAnswerDto>(reply.Body).Answer)];
        Assert.Equal(initialAnswers[0], initialAnswers[1]);
        var advanced = Assert.Single(new[] { initialAnswers[0], initialAnswers[2] }, answer => answer.Scheduling.Applied);
        Assert.Equal(new TrainerScheduleDto(true, today.AddDays(2), 2, 1), advanced.Scheduling);
        Assert.Equal("TRAINER_ANSWER_CONFLICT", (await AnswerAsync(client, owner, firstSessionId, first.Id,
            Correct(first), "different-key")).Body.GetProperty("code").GetString());
        Assert.Equal("TRAINER_ANSWER_CONFLICT", (await AnswerAsync(client, owner, firstSessionId, first.Id,
            Wrong(first), "first")).Body.GetProperty("code").GetString());

        var extra = Read<TrainerSessionDto>(await StartAsync(client, owner, "GeneralPractice", timeZone: zone));
        var extraExercise = Assert.Single(extra.Exercises);
        var extraAnswer = Read<SubmitTrainerAnswerDto>((await AnswerAsync(client, owner, extra.Id!.Value,
            extraExercise.Id, Wrong(extraExercise), "extra")).Body).Answer;
        Assert.False(extraAnswer.IsCorrect);
        Assert.False(extraAnswer.Scheduling.Applied);
        await StartAsync(client, owner, "DueReviews", timeZone: zone, expected: HttpStatusCode.OK);

        clock.Advance(TimeSpan.FromDays(2));
        var dueOne = Read<TrainerSessionDto>(await StartAsync(client, owner, "DueReviews", timeZone: zone));
        var dueTwo = Read<TrainerSessionDto>(await StartAsync(client, owner, "DueReviews", timeZone: zone));
        var due = await Task.WhenAll(
            AnswerAsync(client, owner, dueOne.Id!.Value, dueOne.Exercises[0].Id, Correct(dueOne.Exercises[0]), "due1"),
            AnswerAsync(client, owner, dueTwo.Id!.Value, dueTwo.Exercises[0].Id, Correct(dueTwo.Exercises[0]), "due2"));
        var winner = Assert.Single(due, reply => reply.Status == HttpStatusCode.OK);
        var loser = Assert.Single(due, reply => reply.Status == HttpStatusCode.Conflict);
        Assert.Equal("TRAINER_EXERCISE_STALE", loser.Body.GetProperty("code").GetString());
        Assert.Equal(new TrainerScheduleDto(true, today.AddDays(6), 3, 2),
            Read<SubmitTrainerAnswerDto>(winner.Body).Answer.Scheduling);

        clock.Advance(TimeSpan.FromDays(4));
        var reset = Read<TrainerSessionDto>(await StartAsync(client, owner, "DueReviews", timeZone: zone));
        var resetExercise = Assert.Single(reset.Exercises);
        var resetAnswer = Read<SubmitTrainerAnswerDto>((await AnswerAsync(client, owner, reset.Id!.Value,
            resetExercise.Id, Wrong(resetExercise), "reset")).Body).Answer;
        Assert.Equal(new TrainerScheduleDto(true, today.AddDays(7), 1, 0), resetAnswer.Scheduling);
        Assert.Equal(1, await db.ReviewItems.CountAsync(item => item.UserId == owner.Id && item.ParaphrasePairId == pair.Id, Ct));
        JsonElement words = await GetJsonAsync(client, owner, $"/api/vocabulary/reviews/due?timeZone={Uri.EscapeDataString(zone)}");
        Assert.Equal(vocab.Id, Assert.Single(words.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        await db.Entry(vocab).ReloadAsync(Ct);
        Assert.Null(vocab.LastReviewedAt);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 2)]
    public async Task Timezone_Switch_Cannot_Advance_Paraphrase_Review_Before_Utc_Midnight(bool correct, int days)
    {
        const string west = "Etc/GMT+12";
        const string east = "Pacific/Kiritimati";
        TestClock clock = new();
        string database = await environment.CreateIsolatedMigratedDatabaseAsync(Ct);
        await using BandUpApiFactory factory = Factory(database, clock);
        using HttpClient client = ContentTestData.CreateClient(factory);
        var owner = await ContentTestData.RegisterAndLoginAsync(factory, client, "trainer-calendar");
        DateTimeOffset initialNow = new(clock.GetUtcNow().UtcDateTime.Date.AddHours(11));
        clock.Advance(initialNow - clock.GetUtcNow());
        DateOnly today = DateOnly.FromDateTime(initialNow.UtcDateTime);
        DateOnly due = today.AddDays(days);

        await using BandUpDbContext db = BandUpTestEnvironment.CreateContext(database);
        VocabCard word = VocabCard.Create(owner.Id, "waive", "They waived the fee.", initialNow.AddDays(-1));
        db.AddRange(Pair(owner.Id, "UTC review"), word, ReviewItem.ScheduleVocabulary(word, today));
        await db.SaveChangesAsync(Ct);

        var session = Read<TrainerSessionDto>(await StartAsync(client, owner, "GeneralPractice", timeZone: west));
        var exercise = Assert.Single(session.Exercises);
        var first = await AnswerAsync(client, owner, session.Id!.Value, exercise.Id,
            correct ? Correct(exercise) : Wrong(exercise), "initial");
        Assert.Equal(HttpStatusCode.OK, first.Status);
        Assert.Equal(due, Read<SubmitTrainerAnswerDto>(first.Body).Answer.Scheduling.DueDate);

        Assert.Equal(TrainerSessionStatus.Empty, Read<TrainerSessionDto>(
            await StartAsync(client, owner, "DueReviews", timeZone: east, expected: HttpStatusCode.OK)).Status);
        var westWords = await GetJsonAsync(client, owner, $"/api/vocabulary/reviews/due?timeZone={Uri.EscapeDataString(west)}");
        var eastWords = await GetJsonAsync(client, owner, $"/api/vocabulary/reviews/due?timeZone={Uri.EscapeDataString(east)}");
        Assert.Empty(westWords.GetProperty("items").EnumerateArray());
        Guid wordReviewId = Assert.Single(eastWords.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid();
        using HttpRequestMessage reviewWord = ContentTestData.Send(HttpMethod.Post,
            $"/api/vocabulary/reviews/{wordReviewId}/complete?timeZone={Uri.EscapeDataString(east)}",
            owner, new { isCorrect = true });
        using HttpResponseMessage wordReply = await client.SendAsync(reviewWord, Ct);
        Assert.Equal(HttpStatusCode.OK, wordReply.StatusCode);
        var wordOutcome = Read<BandUp.Application.Features.Vocabulary.RecordVocabularyReview.VocabularyReviewDto>(
            await ReadJsonAsync(wordReply));
        Assert.Equal(today.AddDays(3), wordOutcome.DueDate);

        DateTimeOffset midnight = new(due.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
        clock.Advance(midnight.AddTicks(-1) - clock.GetUtcNow());
        Assert.Equal(TrainerSessionStatus.Empty, Read<TrainerSessionDto>(
            await StartAsync(client, owner, "DueReviews", timeZone: east, expected: HttpStatusCode.OK)).Status);
        clock.Advance(TimeSpan.FromTicks(1));
        var atBoundary = Read<TrainerSessionDto>(await StartAsync(client, owner, "DueReviews", timeZone: west));
        Assert.Equal(TrainerExerciseStatus.Pending, Assert.Single(atBoundary.Exercises).Status);
        var recovered = Read<TrainerSessionDto>(await GetJsonAsync(client, owner, $"{Url}/{atBoundary.Id}"));
        Assert.Equal(TrainerSessionStatus.Active, recovered.Status);
        var next = await AnswerAsync(client, owner, atBoundary.Id!.Value, recovered.Exercises[0].Id,
            Wrong(recovered.Exercises[0]), "utc-boundary");
        Assert.Equal(HttpStatusCode.OK, next.Status);
        Assert.Equal(due.AddDays(1), Read<SubmitTrainerAnswerDto>(next.Body).Answer.Scheduling.DueDate);
    }

    [Fact]
    public async Task Recovery_Keeps_Its_Snapshot_When_An_Answer_Commits_Between_The_Two_Reads()
    {
        TestClock clock = new();
        var gate = new RecoveryReadGate();
        string database = await environment.CreateIsolatedMigratedDatabaseAsync(Ct);
        await using BandUpApiFactory factory = Factory(database, clock, gate);
        using HttpClient client = ContentTestData.CreateClient(factory);
        var owner = await ContentTestData.RegisterAndLoginAsync(factory, client, "trainer-snapshot");
        await using BandUpDbContext db = BandUpTestEnvironment.CreateContext(database);
        var pair = Pair(owner.Id, "Snapshot review");
        DateOnly today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        db.AddRange(pair, ReviewItem.ScheduleParaphrase(owner.Id, pair, today.AddDays(-1)));
        await db.SaveChangesAsync(Ct);

        var session = Read<TrainerSessionDto>(await StartAsync(client, owner, "DueReviews"));
        var exercise = Assert.Single(session.Exercises);
        Guid sessionId = session.Id!.Value;
        gate.Arm();
        Task<JsonElement> recovery = GetJsonAsync(client, owner, $"{Url}/{sessionId}");
        try
        {
            await gate.Reached.Task.WaitAsync(TimeSpan.FromSeconds(15), Ct);
            var answer = await AnswerAsync(client, owner, sessionId, exercise.Id, Correct(exercise), "snapshot-answer");
            Assert.Equal(HttpStatusCode.OK, answer.Status);
        }
        finally
        {
            gate.Resume.TrySetResult();
        }

        var old = Read<TrainerSessionDto>(await recovery);
        Assert.Equal(TrainerSessionStatus.Active, old.Status);
        Assert.Equal(0, old.Progress.Answered);
        Assert.Equal(TrainerExerciseStatus.Pending, Assert.Single(old.Exercises).Status);
        var current = Read<TrainerSessionDto>(await GetJsonAsync(client, owner, $"{Url}/{sessionId}"));
        Assert.Equal(TrainerSessionStatus.Completed, current.Status);
        Assert.Equal(1, current.Progress.Answered);
        Assert.True(Assert.Single(current.Exercises).Answer?.IsCorrect == true);
    }

    private sealed class RecoveryReadGate : DbCommandInterceptor
    {
        private int _armed;
        public TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Arm() => Interlocked.Exchange(ref _armed, 1);

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("vocabulary.paraphrase_pairs", StringComparison.Ordinal) &&
                command.CommandText.Contains("vocabulary.review_items", StringComparison.Ordinal) &&
                Interlocked.Exchange(ref _armed, 0) == 1)
            {
                Reached.TrySetResult();
                await Resume.Task.WaitAsync(cancellationToken);
            }

            return result;
        }
    }

    [Fact]
    public async Task Commit_Failure_Rolls_Back_Both_Answer_And_Schedule()
    {
        TestClock clock = new();
        string database = await environment.CreateIsolatedMigratedDatabaseAsync(Ct);
        await using BandUpApiFactory factory = Factory(database, clock);
        using HttpClient client = ContentTestData.CreateClient(factory);
        var user = await ContentTestData.RegisterAndLoginAsync(factory, client, "trainer-rollback");
        await using BandUpDbContext db = BandUpTestEnvironment.CreateContext(database);
        var pair = Pair(user.Id, "Rollback");
        db.ParaphrasePairs.Add(pair);
        await db.SaveChangesAsync(Ct);
        var session = Read<TrainerSessionDto>(await StartAsync(client, user, "GeneralPractice"));
        var exercise = Assert.Single(session.Exercises);
        Guid sessionId = session.Id!.Value;

        await db.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION vocabulary.fail_trainer_answer() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                RAISE EXCEPTION 'Trainer test commit failure';
            END; $$;
            CREATE CONSTRAINT TRIGGER fail_trainer_answer
                AFTER UPDATE ON vocabulary.paraphrase_trainer_exercises
                DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION vocabulary.fail_trainer_answer();
            """, Ct);
        var failed = await AnswerAsync(client, user, sessionId, exercise.Id, Correct(exercise), "repeatable");
        Assert.Equal(HttpStatusCode.InternalServerError, failed.Status);
        Assert.False(await db.ReviewItems.AnyAsync(item => item.UserId == user.Id && item.ParaphrasePairId == pair.Id, Ct));
        var pending = Read<TrainerSessionDto>(await GetJsonAsync(client, user, $"{Url}/{session.Id}"));
        Assert.Equal(TrainerExerciseStatus.Pending, Assert.Single(pending.Exercises).Status);
        Assert.Equal(0, pending.Progress.Answered);

        await db.Database.ExecuteSqlRawAsync(
            "DROP TRIGGER fail_trainer_answer ON vocabulary.paraphrase_trainer_exercises", Ct);
        var retried = await AnswerAsync(client, user, sessionId, exercise.Id, Correct(exercise), "repeatable");
        Assert.Equal(HttpStatusCode.OK, retried.Status);
        Assert.True(Read<SubmitTrainerAnswerDto>(retried.Body).Answer.Scheduling.Applied);
    }

    private BandUpApiFactory Factory(string database, TestClock clock, RecoveryReadGate? gate = null) => new(environment,
        overrides: new() { ["ConnectionStrings:Default"] = database },
        configureServices: services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(clock);
            if (gate is not null)
            {
                services.ConfigureDbContext<BandUpDbContext>(options => options.AddInterceptors(gate));
            }
        });

    private static ParaphrasePair Pair(
        Guid author, string source, Guid? questionId = null, Guid? lessonId = null, bool approved = true)
    {
        var pair = ParaphrasePair.CreateExerciseDraft(author, source, CorrectText, "Admission cost more.",
            "Nobody could enter.", "Waiving the fee makes admission free.", questionId, lessonId);
        if (approved)
        {
            pair.ApproveExercise(author, DateTimeOffset.UtcNow);
        }

        return pair;
    }

    private static Guid Correct(TrainerExerciseDto item) => item.Options.Single(option => option.Text == CorrectText).Id;
    private static Guid Wrong(TrainerExerciseDto item) => item.Options.First(option => option.Text != CorrectText).Id;

    private static async Task<JsonElement> StartAsync(HttpClient client, ContentTestData.TestUser user,
        string mode, Guid? attemptId = null, string? timeZone = null, HttpStatusCode expected = HttpStatusCode.Created)
    {
        using HttpRequestMessage request = ContentTestData.Send(HttpMethod.Post, Url, user, new { mode, attemptId, timeZone });
        using HttpResponseMessage response = await client.SendAsync(request, Ct);
        Assert.Equal(expected, response.StatusCode);
        Assert.True(response.Headers.CacheControl!.NoStore);
        return await ReadJsonAsync(response);
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> AnswerAsync(HttpClient client,
        ContentTestData.TestUser user, Guid id, Guid exerciseId, Guid optionId, string key)
    {
        using HttpRequestMessage request = ContentTestData.Send(HttpMethod.Post, $"{Url}/{id}/answers", user,
            new { exerciseId, optionId });
        request.Headers.Add("Idempotency-Key", key);
        using HttpResponseMessage response = await client.SendAsync(request, Ct);
        Assert.True(response.Headers.CacheControl!.NoStore);
        return (response.StatusCode, await ReadJsonAsync(response));
    }

    private static async Task<Guid> SubmitReadingAsync(
        HttpClient client, ContentTestData.TestUser user, ContentTestData.SeededPassage passage, bool correctCompletion)
    {
        using HttpRequestMessage start = ContentTestData.Send(HttpMethod.Post, "/api/attempts", user,
            new { passageId = passage.PassageId });
        using HttpResponseMessage started = await client.SendAsync(start, Ct);
        started.EnsureSuccessStatusCode();
        Guid id = (await ReadJsonAsync(started)).GetProperty("id").GetGuid();
        using HttpRequestMessage submit = ContentTestData.Send(HttpMethod.Post, $"/api/attempts/{id}/submit", user, new
        {
            answers = new[]
            {
                new { questionId = passage.TrueFalseQuestionId, selectedAnswer = (string?)"False" },
                new { questionId = passage.CompletionQuestionId, selectedAnswer = correctCompletion ? "nests" : null },
            },
        });
        submit.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        using HttpResponseMessage submitted = await client.SendAsync(submit, Ct);
        submitted.EnsureSuccessStatusCode();
        return id;
    }

    private static async Task<JsonElement> GetJsonAsync(HttpClient client, ContentTestData.TestUser user, string path)
    {
        using HttpRequestMessage request = ContentTestData.Get(path, user);
        using HttpResponseMessage response = await client.SendAsync(request, Ct);
        response.EnsureSuccessStatusCode();
        return await ReadJsonAsync(response);
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return document.RootElement.Clone();
    }

    private static T Read<T>(JsonElement json) => json.Deserialize<T>(JsonSerialization.Options)!;
}
