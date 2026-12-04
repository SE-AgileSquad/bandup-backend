using System.Data.Common;
using System.Net;
using System.Text.Json;
using BandUp.Application.Features.Learning;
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
    public async Task Lesson_Practice_Uses_Only_Eligible_Lesson_Exercises_And_Preserves_Existing_Schedules()
    {
        TestClock clock = new();
        string database = await environment.CreateIsolatedMigratedDatabaseAsync(Ct);
        await using var factory = Factory(database, clock);
        using HttpClient client = ContentTestData.CreateClient(factory);
        var owner = await ContentTestData.RegisterAndLoginAsync(factory, client, "trainer-lesson");
        Guid lesson = await ContentTestData.SeedLessonAsync(factory.Services, "Practice lesson",
            QuestionType.TrueFalseNotGiven, 1, publish: true, mapAsDefault: false);
        Guid empty = await ContentTestData.SeedLessonAsync(factory.Services, "Empty lesson",
            QuestionType.TrueFalseNotGiven, 2, publish: true, mapAsDefault: false);
        Guid otherLesson = await ContentTestData.SeedLessonAsync(factory.Services, "Other lesson",
            QuestionType.TrueFalseNotGiven, 3, publish: true, mapAsDefault: false);
        var fresh = Pair(owner.Id, "Initial practice", lessonId: lesson);
        var existing = Pair(owner.Id, "Existing practice", lessonId: lesson);
        var scheduled = ReviewItem.ScheduleParaphrase(owner.Id, existing,
            ParaphraseReviewCalendar.DateAt(clock.GetUtcNow()).AddDays(-10));
        scheduled.RecordReview(true, clock.GetUtcNow().AddDays(-5));
        var withdrawn = Pair(owner.Id, "Withdrawn", lessonId: empty);
        withdrawn.WithdrawExercise(owner.Id, clock.GetUtcNow());
        var passage = await ContentTestData.SeedPublishedPassageAsync(factory.Services, owner.Id, "Archived link");
        await using var db = BandUpTestEnvironment.CreateContext(database);
        var archivedPassage = await db.Passages.SingleAsync(item => item.Id == passage.PassageId, Ct);
        archivedPassage.Archive();
        db.AddRange(fresh, existing, scheduled, withdrawn, Pair(owner.Id, "General"),
            Pair(owner.Id, "Other lesson exercise", lessonId: otherLesson),
            Pair(owner.Id, "Unapproved", lessonId: empty, approved: false),
            Pair(owner.Id, "Archived question", passage.TrueFalseQuestionId, empty));
        await db.SaveChangesAsync(Ct);
        await db.Entry(scheduled).ReloadAsync(Ct);
        var before = (scheduled.DueDate, scheduled.LeitnerBox, scheduled.StreakCorrect, scheduled.LastReviewedAt);

        Assert.False((await LessonAsync(empty)).HasPracticeExercises);
        var none = Read<TrainerSessionDto>(await StartAsync(client, owner, "LessonPractice", lessonId: empty,
            expected: HttpStatusCode.OK));
        Assert.Equal(TrainerSessionStatus.Empty, none.Status);
        Assert.Null(none.Id);
        Assert.Equal(empty, none.LessonId);
        Assert.Empty(none.Exercises);
        await StartAsync(client, owner, "LessonPractice", lessonId: Guid.NewGuid(), expected: HttpStatusCode.NotFound);
        await StartAsync(client, owner, "LessonPractice", expected: HttpStatusCode.BadRequest);
        await StartAsync(client, owner, "LessonPractice", lessonId: Guid.Empty, expected: HttpStatusCode.BadRequest);
        await StartAsync(client, owner, "LessonPractice", Guid.NewGuid(), lessonId: lesson, expected: HttpStatusCode.BadRequest);
        await StartAsync(client, owner, "ReadingMistakes", Guid.NewGuid(), lessonId: lesson, expected: HttpStatusCode.BadRequest);
        await StartAsync(client, owner, "DueReviews", lessonId: lesson, expected: HttpStatusCode.BadRequest);
        await StartAsync(client, owner, "GeneralPractice", lessonId: lesson, expected: HttpStatusCode.BadRequest);
        await StartAsync(client, owner, "999", lessonId: lesson, expected: HttpStatusCode.BadRequest);

        Assert.True((await LessonAsync(lesson)).HasPracticeExercises);
        Assert.False(await db.Attempts.AnyAsync(attempt => attempt.UserId == owner.Id, Ct));
        JsonElement raw = await StartAsync(client, owner, "LessonPractice", timeZone: "Pacific/Kiritimati", lessonId: lesson);
        var session = Read<TrainerSessionDto>(raw);
        Guid sessionId = session.Id!.Value;
        Assert.Null(session.AttemptId);
        Assert.Equal(lesson, session.LessonId);
        Assert.True(JsonElement.DeepEquals(raw, await GetJsonAsync(client, owner, $"{Url}/{sessionId}")));
        Assert.Equal(2, session.Exercises.Count);
        var freshExercise = Assert.Single(session.Exercises, item => item.SourceSentence == fresh.SourceSentence);
        var existingExercise = Assert.Single(session.Exercises, item => item.SourceSentence == existing.SourceSentence);
        Assert.False(await db.ReviewItems.AnyAsync(item => item.ParaphrasePairId == fresh.Id, Ct));
        var initial = await AnswerAsync(client, owner, sessionId, freshExercise.Id, Correct(freshExercise), "initial");
        Assert.Equal(HttpStatusCode.OK, initial.Status);
        Assert.Equal(new TrainerScheduleDto(true, ParaphraseReviewCalendar.DateAt(clock.GetUtcNow()).AddDays(2), 2, 1),
            Read<SubmitTrainerAnswerDto>(initial.Body).Answer.Scheduling);
        Assert.True(await db.ReviewItems.AnyAsync(item => item.UserId == owner.Id && item.ParaphrasePairId == fresh.Id, Ct));
        var contextual = await AnswerAsync(client, owner, sessionId, existingExercise.Id, Wrong(existingExercise), "existing");
        Assert.Equal(HttpStatusCode.OK, contextual.Status);
        Assert.False(Read<SubmitTrainerAnswerDto>(contextual.Body).Answer.Scheduling.Applied);
        await db.Entry(scheduled).ReloadAsync(Ct);
        Assert.Equal(before, (scheduled.DueDate, scheduled.LeitnerBox, scheduled.StreakCorrect, scheduled.LastReviewedAt));
        Assert.False((await LessonAsync(lesson)).IsCompleted);

        var pending = Read<TrainerSessionDto>(await StartAsync(client, owner, "LessonPractice", lessonId: lesson));
        Guid pendingId = pending.Id!.Value;
        fresh.WithdrawExercise(owner.Id, clock.GetUtcNow());
        await db.SaveChangesAsync(Ct);
        Assert.True((await LessonAsync(lesson)).HasPracticeExercises);
        await AssertUnavailableAsync(fresh.SourceSentence);

        var lessonEntity = await db.Lessons.SingleAsync(item => item.Id == lesson, Ct);
        lessonEntity.Archive();
        await db.SaveChangesAsync(Ct);
        await AssertUnavailableAsync(existing.SourceSentence);
        await StartAsync(client, owner, "LessonPractice", lessonId: lesson, expected: HttpStatusCode.NotFound);
        JsonElement general = await StartAsync(client, owner, "GeneralPractice");
        Assert.False(general.TryGetProperty("lessonId", out _));
        Assert.Equal("General", Assert.Single(Read<TrainerSessionDto>(general).Exercises).SourceSentence);

        async Task<LessonDto> LessonAsync(Guid id) =>
            Read<LessonDto>(await GetJsonAsync(client, owner, $"/api/lessons/{id}"));

        async Task AssertUnavailableAsync(string source)
        {
            var original = Assert.Single(pending.Exercises, item => item.SourceSentence == source);
            var recovered = Read<TrainerSessionDto>(await GetJsonAsync(client, owner, $"{Url}/{pendingId}"));
            var unavailable = Assert.Single(recovered.Exercises, item => item.Id == original.Id);
            Assert.Equal(TrainerExerciseStatus.Unavailable, unavailable.Status);
            Assert.Empty(unavailable.Options);
            var stale = await AnswerAsync(client, owner, pendingId, original.Id, Correct(original), "stale");
            Assert.Equal(HttpStatusCode.Conflict, stale.Status);
            Assert.Equal("TRAINER_EXERCISE_STALE", stale.Body.GetProperty("code").GetString());
        }
    }

    [Fact]
    public async Task Lesson_Practice_Offers_Unenrolled_Exercises_Beyond_The_First_Five()
    {
        TestClock clock = new();
        string database = await environment.CreateIsolatedMigratedDatabaseAsync(Ct);
        await using var factory = Factory(database, clock);
        using HttpClient client = ContentTestData.CreateClient(factory);
        var owner = await ContentTestData.RegisterAndLoginAsync(factory, client, "trainer-lesson-order");
        Guid lesson = await ContentTestData.SeedLessonAsync(factory.Services, "Long lesson",
            QuestionType.TrueFalseNotGiven, 1, publish: true, mapAsDefault: false);
        ParaphrasePair[] pairs = [.. Enumerable.Range(1, 6)
            .Select(number => Pair(owner.Id, $"Lesson exercise {number}", lessonId: lesson))];
        await using var db = BandUpTestEnvironment.CreateContext(database);
        db.ParaphrasePairs.AddRange(pairs);
        await db.SaveChangesAsync(Ct);

        var first = Read<TrainerSessionDto>(await StartAsync(client, owner, "LessonPractice", lessonId: lesson));
        var ordered = pairs.OrderBy(pair => pair.Id).ToArray();
        Assert.Equal(ordered.Take(5).Select(pair => pair.SourceSentence),
            first.Exercises.Select(item => item.SourceSentence));
        foreach (var exercise in first.Exercises)
        {
            var answer = await AnswerAsync(client, owner, first.Id!.Value, exercise.Id, Correct(exercise), $"initial-{exercise.Id}");
            Assert.Equal(HttpStatusCode.OK, answer.Status);
            Assert.True(Read<SubmitTrainerAnswerDto>(answer.Body).Answer.Scheduling.Applied);
        }

        var completed = Read<TrainerSessionDto>(await GetJsonAsync(client, owner, $"{Url}/{first.Id}"));
        Assert.Equal(TrainerSessionStatus.Completed, completed.Status);
        var next = Read<TrainerSessionDto>(await StartAsync(client, owner, "LessonPractice", lessonId: lesson));
        Assert.Equal(ordered.Skip(5).Concat(ordered.Take(4)).Select(pair => pair.SourceSentence),
            next.Exercises.Select(item => item.SourceSentence));
        var newlyOffered = next.Exercises[0];
        var enrolled = await AnswerAsync(client, owner, next.Id!.Value, newlyOffered.Id, Correct(newlyOffered), "sixth");
        Assert.Equal(HttpStatusCode.OK, enrolled.Status);
        Assert.True(Read<SubmitTrainerAnswerDto>(enrolled.Body).Answer.Scheduling.Applied);
    }

    [Fact]
    public async Task Reading_Mistake_Practice_Offers_Unenrolled_Direct_Exercises_Beyond_The_First_Five()
    {
        TestClock clock = new();
        string database = await environment.CreateIsolatedMigratedDatabaseAsync(Ct);
        await using var factory = Factory(database, clock);
        using HttpClient client = ContentTestData.CreateClient(factory);
        var owner = await ContentTestData.RegisterAndLoginAsync(factory, client, "trainer-direct-order");
        var passage = await ContentTestData.SeedPublishedPassageAsync(factory.Services, owner.Id, "Direct links");
        Guid lesson = await ContentTestData.SeedLessonAsync(factory.Services, "Mapped lesson",
            QuestionType.TrueFalseNotGiven, 1, publish: true, mapAsDefault: true);
        ParaphrasePair[] firstQuestion = [.. Enumerable.Range(1, 6)
            .Select(number => Pair(owner.Id, $"First question {number}", passage.TrueFalseQuestionId))];
        var secondQuestion = Pair(owner.Id, "Second question", passage.CompletionQuestionId);
        await using var db = BandUpTestEnvironment.CreateContext(database);
        db.ParaphrasePairs.AddRange(firstQuestion);
        db.ParaphrasePairs.AddRange(secondQuestion, Pair(owner.Id, "Mapped exercise", lessonId: lesson));
        await db.SaveChangesAsync(Ct);

        Guid attemptId = await SubmitReadingAsync(client, owner, passage, correctCompletion: false);
        var ordered = firstQuestion.OrderBy(pair => pair.Id).ToArray();
        var first = Read<TrainerSessionDto>(await StartAsync(client, owner, "ReadingMistakes", attemptId));
        Assert.Equal(ordered.Take(5).Select(pair => pair.SourceSentence),
            first.Exercises.Select(item => item.SourceSentence));
        Guid firstId = first.Id!.Value;
        foreach (var exercise in first.Exercises)
        {
            var answer = await AnswerAsync(client, owner, firstId, exercise.Id, Correct(exercise), $"first-{exercise.Id}");
            Assert.Equal(HttpStatusCode.OK, answer.Status);
            Assert.True(Read<SubmitTrainerAnswerDto>(answer.Body).Answer.Scheduling.Applied);
        }

        var completed = Read<TrainerSessionDto>(await GetJsonAsync(client, owner, $"{Url}/{firstId}"));
        Assert.Equal(TrainerSessionStatus.Completed, completed.Status);
        var next = Read<TrainerSessionDto>(await StartAsync(client, owner, "ReadingMistakes", attemptId));
        Assert.Equal(new[] { ordered[5].SourceSentence, secondQuestion.SourceSentence }
            .Concat(ordered.Take(3).Select(pair => pair.SourceSentence)),
            next.Exercises.Select(item => item.SourceSentence));
    }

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
        var events = await db.ReviewEvents.Where(item => item.UserId == owner.Id)
            .OrderBy(item => item.ReviewedAtUtc).ToArrayAsync(Ct);
        Assert.Equal(new[] { true, true, false }, events.Select(item => item.IsCorrect));
        Assert.Equal(new[] { today.AddDays(2), today.AddDays(6), today.AddDays(7) }, events.Select(item => item.DueDate));
        Assert.Single(events.Select(item => item.ReviewItemId).Distinct());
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
        string mode, Guid? attemptId = null, string? timeZone = null, HttpStatusCode expected = HttpStatusCode.Created,
        Guid? lessonId = null)
    {
        object input = lessonId.HasValue ? new { mode, attemptId, timeZone, lessonId } : new { mode, attemptId, timeZone };
        using HttpRequestMessage request = ContentTestData.Send(HttpMethod.Post, Url, user, input);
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
