using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BandUp.Application.Abstractions;
using BandUp.Application.Features.Dashboard.User;
using BandUp.Application.Features.Exams;
using BandUp.Application.Features.Vocabulary;
using BandUp.Application.Features.Vocabulary.ListDueReviews;
using BandUp.Application.Common;
using BandUp.Application.Features.Vocabulary.RecordVocabularyReview;
using BandUp.Application.Features.Vocabulary.SaveVocabCard;
using BandUp.Domain.Billing;
using BandUp.Domain.Content;
using BandUp.Domain.Exams;
using BandUp.Domain.Identity;
using BandUp.Domain.Vocabulary;
using BandUp.Infrastructure;
using BandUp.Infrastructure.Persistence;
using BandUp.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;

namespace BandUp.IntegrationTests;

public sealed partial class VocabularyTests
{
    [Fact]
    public async Task Approved_Reading_Pairs_Save_Without_Evidence_And_Enrich_One_Existing_Card_Without_Rescheduling()
    {
        ReviewClock clock = new();
        await using BandUpApiFactory factory = CreateFactory(clock);
        User owner = CreateUser(), other = CreateUser();
        await SeedVocabularyUsersAsync(factory, owner, other);
        using HttpClient client = CreateClient(factory, owner);
        using HttpClient foreign = CreateClient(factory, other);
        Passage passage = Passage.CreateDraft("Employment", "The company employed fifty people.", "Original", "Original", owner.Id);
        Question question = passage.AddQuestion(QuestionType.TrueFalseNotGiven, "All staff lost their jobs.", 1);
        question.SetAnswerKey("Not Given");
        question.SetExplanation("Job losses are not discussed.", unspecifiedPart: "Whether anyone was laid off.");
        question.VerifyAnswerKey(owner.Id, clock.GetUtcNow());
        passage.Publish(clock.GetUtcNow());
        ParaphrasePair approved = ParaphrasePair.CreateDraft("laid off", "made redundant", owner.Id, question.Id);
        approved.Approve();
        ParaphrasePair draft = ParaphrasePair.CreateDraft("staff", "employees", owner.Id, question.Id);
        Attempt attempt = Attempt.Start(owner.Id, passage.Id, clock.GetUtcNow().AddMinutes(-2), TimeSpan.FromMinutes(20));
        attempt.Submit([], [new(question.Id, question.Type, "Not Given", [])], Guid.NewGuid().ToString(), clock.GetUtcNow().AddMinutes(-1));
        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            BandUpDbContext db = scope.ServiceProvider.GetRequiredService<BandUpDbContext>();
            db.AddRange(passage, approved, draft, attempt);
            await db.SaveChangesAsync();
        }
        AttemptResultDto firstResult = (await client.GetFromJsonAsync<AttemptResultDto>($"/api/attempts/{attempt.Id}/result", JsonSerialization.Options))!;
        firstResult.PassageBody.ShouldBe(passage.Body);
        firstResult.Questions.Single().EvidenceSentence.ShouldBeNull();
        firstResult.Questions.Single().ParaphrasePairs.Single().Id.ShouldBe(approved.Id);
        using HttpResponseMessage saved = await client.PostAsJsonAsync("/api/vocabulary/cards", new { word = "  LAID OFF ", contextSentence = passage.Body });
        saved.StatusCode.ShouldBe(HttpStatusCode.Created);
        SavedVocabCardDto original = (await saved.Content.ReadFromJsonAsync<SavedVocabCardDto>())!;
        clock.AdvanceDays(1);
        using HttpResponseMessage reviewed = await CompleteAsync(client, original.ReviewId, true);
        reviewed.StatusCode.ShouldBe(HttpStatusCode.OK);
        VocabularyReviewDto schedule = (await reviewed.Content.ReadFromJsonAsync<VocabularyReviewDto>())!;
        using HttpResponseMessage enriched = await client.PostAsJsonAsync("/api/vocabulary/cards", new
        {
            sourceParaphrasePairId = approved.Id, word = "forged", paraphrase = "forged", contextSentence = "forged",
        });
        enriched.StatusCode.ShouldBe(HttpStatusCode.Created, await enriched.Content.ReadAsStringAsync());
        SavedVocabCardDto enrichedCard = (await enriched.Content.ReadFromJsonAsync<SavedVocabCardDto>())!;
        enrichedCard.Id.ShouldBe(original.Id);
        enrichedCard.ReviewId.ShouldBe(original.ReviewId);
        enrichedCard.DueDate.ShouldBe(schedule.DueDate);
        using (HttpResponseMessage repeat = await client.PostAsJsonAsync("/api/vocabulary/cards", new
        {
            word = "Laid off", contextSentence = passage.Body, paraphrase = "do not overwrite the original paraphrase",
        }))
        {
            repeat.StatusCode.ShouldBe(HttpStatusCode.Created);
        }
        using (HttpResponseMessage hidden = await foreign.PostAsJsonAsync("/api/vocabulary/cards", new { sourceParaphrasePairId = approved.Id }))
        {
            hidden.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }
        using (HttpResponseMessage unapproved = await client.PostAsJsonAsync("/api/vocabulary/cards", new { sourceParaphrasePairId = draft.Id }))
        {
            unapproved.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }
        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            BandUpDbContext db = scope.ServiceProvider.GetRequiredService<BandUpDbContext>();
            VocabCard stored = await db.VocabCards.SingleAsync(card => card.UserId == owner.Id);
            stored.Word.ShouldBe("LAID OFF");
            stored.Paraphrase.ShouldBe("made redundant");
            stored.ContextSentence.ShouldBe(passage.Body);
            ReviewItem review = await db.ReviewItems.SingleAsync(item => item.Id == original.ReviewId);
            review.LeitnerBox.ShouldBe(schedule.LeitnerBox);
            review.LastReviewedAt.ShouldBe(schedule.LastReviewedAt);
            (await db.Passages.SingleAsync(item => item.Id == passage.Id)).Archive();
            await db.SaveChangesAsync();
        }
        // A submitted result's source remains usable after that exact passage version is archived.
        using (HttpResponseMessage archived = await client.PostAsJsonAsync("/api/vocabulary/cards", new { sourceParaphrasePairId = approved.Id }))
        {
            archived.StatusCode.ShouldBe(HttpStatusCode.Created);
        }
        AttemptResultDto secondResult = (await client.GetFromJsonAsync<AttemptResultDto>($"/api/attempts/{attempt.Id}/result", JsonSerialization.Options))!;
        secondResult.Questions.Single().ParaphrasePairs.Single().Id.ShouldBe(approved.Id);
        clock.AdvanceDays(2);
        (await ReadDueAsync(client)).Items.Single().Paraphrase.ShouldBe("made redundant");
        (await ReadDueAsync(foreign)).Items.ShouldBeEmpty();
        ParaphrasePair fresh = ParaphrasePair.CreateDraft("employed", "hired", owner.Id, question.Id);
        fresh.Approve();
        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            BandUpDbContext db = scope.ServiceProvider.GetRequiredService<BandUpDbContext>();
            db.ParaphrasePairs.Add(fresh);
            await db.SaveChangesAsync();
        }
        using HttpResponseMessage freshResponse = await client.PostAsJsonAsync("/api/vocabulary/cards", new
        {
            sourceParaphrasePairId = fresh.Id, word = "forged", paraphrase = "forged", contextSentence = "forged",
        });
        freshResponse.StatusCode.ShouldBe(HttpStatusCode.Created);
        SavedVocabCardDto freshCard = (await freshResponse.Content.ReadFromJsonAsync<SavedVocabCardDto>())!;
        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            VocabCard stored = await scope.ServiceProvider.GetRequiredService<BandUpDbContext>().VocabCards.SingleAsync(card => card.Id == freshCard.Id);
            stored.Word.ShouldBe(fresh.SourceSentence);
            stored.Paraphrase.ShouldBe(fresh.EquivalentSentence);
            stored.ContextSentence.ShouldBe(passage.Body);
            stored.SourceQuestionId.ShouldBe(question.Id);
        }
    }

    [Fact]
    public async Task Review_Replays_Are_Immutable_And_Weekly_Counts_Include_Both_Outcomes_And_Real_Repeats()
    {
        ReviewClock clock = new();
        clock.SetUtc(new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero));
        await using BandUpApiFactory factory = CreateFactory(clock);
        User owner = CreateUser();
        await SeedVocabularyUsersAsync(factory, owner);
        using HttpClient client = CreateClient(factory, owner);
        ReviewItem item = await SeedDueCardAsync(factory, owner, clock.GetUtcNow());
        (await DashboardAsync(client)).Reviews.Data!.DueCount.ShouldBe(1);
        string key = Guid.NewGuid().ToString();
        using HttpResponseMessage first = await CompleteAsync(client, item.Id, true, key, "Asia/Tehran");
        first.StatusCode.ShouldBe(HttpStatusCode.OK, await first.Content.ReadAsStringAsync());
        string firstBody = await first.Content.ReadAsStringAsync();
        using (HttpResponseMessage replay = await CompleteAsync(client, item.Id, true, key, "Asia/Tehran"))
        {
            replay.StatusCode.ShouldBe(HttpStatusCode.OK);
            (await replay.Content.ReadAsStringAsync()).ShouldBe(firstBody);
        }
        DashboardReviewsResponse after = await DashboardAsync(client);
        after.Reviews.State.ShouldBe(DashboardWidgetState.Ready);
        after.Reviews.Data!.DueCount.ShouldBe(0);
        after.Reviews.Data.ReviewedThisWeek.ShouldBe(1);
        after.Reviews.Data.PreviewItems.ShouldNotBeNull();
        after.Reviews.Data.PreviewItems.ShouldBeEmpty();
        using (HttpResponseMessage early = await CompleteAsync(client, item.Id, true, Guid.NewGuid().ToString(), "Asia/Tehran"))
        {
            early.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        }
        clock.AdvanceDays(2);
        using HttpResponseMessage genuine = await CompleteAsync(client, item.Id, false, timeZone: "Asia/Tehran");
        genuine.StatusCode.ShouldBe(HttpStatusCode.OK);
        VocabularyReviewDto latest = (await genuine.Content.ReadFromJsonAsync<VocabularyReviewDto>())!;
        latest.LeitnerBox.ShouldBe(1);
        using (HttpResponseMessage oldReplay = await CompleteAsync(client, item.Id, true, key, "Asia/Tehran"))
        {
            oldReplay.StatusCode.ShouldBe(HttpStatusCode.OK);
            (await oldReplay.Content.ReadAsStringAsync()).ShouldBe(firstBody);
        }
        using (HttpResponseMessage changed = await CompleteAsync(client, item.Id, false, key, "Asia/Tehran"))
        {
            changed.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        }
        using (HttpResponseMessage changedZone = await CompleteAsync(client, item.Id, true, key, "UTC"))
        {
            changedZone.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        }
        (await DashboardAsync(client)).Reviews.Data!.ReviewedThisWeek.ShouldBe(2);
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        BandUpDbContext db = scope.ServiceProvider.GetRequiredService<BandUpDbContext>();
        (await db.ReviewEvents.CountAsync(completion => completion.UserId == owner.Id)).ShouldBe(2);
        ReviewItem persisted = await db.ReviewItems.SingleAsync(review => review.Id == item.Id);
        persisted.DueDate.ShouldBe(latest.DueDate);
        persisted.LastReviewedAt.ShouldBe(latest.LastReviewedAt);
        (await client.GetFromJsonAsync<DashboardSummaryDto>("/api/dashboard/summary", JsonSerialization.Options))!
            .Capabilities.ReviewHistory.ShouldBeTrue();
    }

    [Fact]
    public async Task Concurrent_Retries_Replay_One_Event_And_Keys_Are_Owner_Scoped_And_Optional_In_Swagger()
    {
        ReviewClock clock = new();
        await using BandUpApiFactory factory = CreateFactory(clock);
        User owner = CreateUser(), other = CreateUser();
        await SeedVocabularyUsersAsync(factory, owner, other);
        ReviewItem firstReview = await SeedDueCardAsync(factory, owner, clock.GetUtcNow());
        ReviewItem otherReview = await SeedDueCardAsync(factory, other, clock.GetUtcNow());
        using HttpClient client = CreateClient(factory, owner);
        using HttpClient otherClient = CreateClient(factory, other);
        const string key = "one-logical-completion";
        Task<HttpResponseMessage> first = CompleteAsync(client, firstReview.Id, true, key);
        Task<HttpResponseMessage> second = CompleteAsync(client, firstReview.Id, true, key);
        await Task.WhenAll(first, second);
        using HttpResponseMessage firstResponse = await first;
        using HttpResponseMessage secondResponse = await second;
        firstResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        secondResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await firstResponse.Content.ReadAsStringAsync()).ShouldBe(await secondResponse.Content.ReadAsStringAsync());
        using (HttpResponseMessage independent = await CompleteAsync(otherClient, otherReview.Id, false, key))
        {
            independent.StatusCode.ShouldBe(HttpStatusCode.OK);
        }
        using (HttpResponseMessage wrongReview = await CompleteAsync(client, otherReview.Id, true))
        {
            wrongReview.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }
        using (HttpResponseMessage sameKeyDifferentReview = await CompleteAsync(client, Guid.NewGuid(), true, key))
        {
            sameKeyDifferentReview.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        }
        foreach (string invalidKey in new[] { "", new string('x', 101) })
        {
            // HttpClient/TestServer can normalize an empty custom header away. Set the raw
            // request headers to test an actually supplied blank header as well as a long one.
            using MemoryStream body = new("{\"isCorrect\":true}"u8.ToArray());
            HttpContext invalid = await factory.Server.SendAsync(context =>
            {
                context.Request.Method = "POST";
                context.Request.Path = $"/api/vocabulary/reviews/{firstReview.Id}/complete";
                context.Request.ContentType = "application/json";
                context.Request.Body = body;
                context.Request.ContentLength = body.Length;
                context.Request.Headers.Cookie = client.DefaultRequestHeaders.GetValues("Cookie").Single();
                context.Request.Headers["X-Requested-With"] = "bandup";
                context.Request.Headers["Idempotency-Key"] = invalidKey;
            });
            invalid.Response.StatusCode.ShouldBe(StatusCodes.Status400BadRequest);
        }
        using (HttpRequestMessage multiple = new(HttpMethod.Post, $"/api/vocabulary/reviews/{firstReview.Id}/complete")
        {
            Content = JsonContent.Create(new { isCorrect = true }),
        })
        {
            multiple.Headers.TryAddWithoutValidation("Idempotency-Key", new[] { "first", "second" });
            using HttpResponseMessage rejected = await client.SendAsync(multiple);
            rejected.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }
        JsonElement spec = await client.GetFromJsonAsync<JsonElement>("/swagger/v1/swagger.json");
        JsonElement parameter = spec.GetProperty("paths").GetProperty("/api/vocabulary/reviews/{reviewId}/complete")
            .GetProperty("post").GetProperty("parameters").EnumerateArray()
            .Single(candidate => candidate.GetProperty("name").GetString() == "Idempotency-Key");
        (parameter.TryGetProperty("required", out JsonElement required) && required.GetBoolean()).ShouldBeFalse();
        (await DashboardAsync(client)).Reviews.Data!.ReviewedThisWeek.ShouldBe(1);
        (await DashboardAsync(otherClient)).Reviews.Data!.ReviewedThisWeek.ShouldBe(1);
    }

    [Fact]
    public async Task Projection_Uses_Inclusive_Week_Bounds_The_Same_Overdue_Queue_And_Four_Ordered_Previews()
    {
        ReviewClock clock = new();
        DateTimeOffset monday = new(2026, 11, 29, 20, 30, 0, TimeSpan.Zero);
        DateTimeOffset cutoff = monday.AddDays(2);
        clock.SetUtc(cutoff);
        await using BandUpApiFactory factory = CreateFactory(clock);
        User owner = CreateUser(), other = CreateUser(), empty = CreateUser();
        await SeedVocabularyUsersAsync(factory, owner, other, empty);
        using HttpClient client = CreateClient(factory, owner);
        using HttpClient emptyClient = CreateClient(factory, empty);
        for (int i = 0; i < 6; i++)
        {
            await SeedDueCardAsync(factory, owner, cutoff, scheduledOn: new DateOnly(2026, 11, 24 + i));
        }
        // At the cutoff it is already Wednesday in Tehran, while UTC is still Tuesday.
        await SeedDueCardAsync(factory, owner, cutoff, scheduledOn: new DateOnly(2026, 12, 1));
        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            BandUpDbContext db = scope.ServiceProvider.GetRequiredService<BandUpDbContext>();
            foreach ((DateTimeOffset at, bool correct) in new[]
            {
                (monday.AddTicks(-10), true), (monday, false), (cutoff, true), (cutoff.AddTicks(10), true),
            })
            {
                VocabCard card = VocabCard.Create(owner.Id, Guid.NewGuid().ToString(), "Context", monday.AddDays(-8));
                ReviewItem review = ReviewItem.ScheduleVocabulary(card, new DateOnly(2026, 11, 20));
                review.RecordReview(correct, at);
                db.AddRange(card, review, ReviewEvent.Create(review, correct, "Asia/Tehran", null));
            }
            VocabCard foreignCard = VocabCard.Create(other.Id, "foreign", "Foreign context", monday.AddDays(-2));
            ReviewItem foreignReview = ReviewItem.ScheduleVocabulary(foreignCard, new DateOnly(2026, 11, 20));
            foreignReview.RecordReview(true, monday);
            db.AddRange(foreignCard, foreignReview, ReviewEvent.Create(foreignReview, true, "UTC", null));
            VocabCard future = VocabCard.Create(owner.Id, "future", "Not created at cutoff", cutoff.AddDays(1));
            db.AddRange(future, ReviewItem.ScheduleVocabulary(future, new DateOnly(2026, 11, 20)));
            ParaphrasePair pair = ParaphrasePair.CreateDraft("Source", "Equivalent", owner.Id);
            pair.Approve();
            db.AddRange(pair, ReviewItem.ScheduleParaphrase(owner.Id, pair, new DateOnly(2026, 11, 20)));
            await db.SaveChangesAsync();
        }
        var due = (await client.GetFromJsonAsync<PagedResult<DueVocabularyReviewDto>>(
            "/api/vocabulary/reviews/due?timeZone=Asia%2FTehran"))!.Items;
        DashboardReviewsResponse response = await DashboardAsync(client);
        response.Reviews.Data!.DueCount.ShouldBe(due.Count);
        response.Reviews.Data.ReviewedThisWeek.ShouldBe(2);
        response.Reviews.Data.PreviewItems.Select(item => item.ReviewId).ShouldBe(due.Take(4).Select(item => item.Id));
        response.Reviews.Data.PreviewItems.Count.ShouldBe(4);
        response.Reviews.Data.PreviewItems.ShouldContain(item => item.Paraphrase == null);
        DashboardReviewsResponse noActivity = await DashboardAsync(emptyClient);
        noActivity.Reviews.State.ShouldBe(DashboardWidgetState.Empty);
        noActivity.Reviews.Data.ShouldBeNull();
    }

    [Fact]
    public async Task A_Failed_Commit_Rolls_Back_Both_The_Schedule_And_History_And_The_Same_Key_Can_Retry()
    {
        ReviewClock clock = new();
        ReviewSaveFailure failure = new();
        await using BandUpApiFactory factory = new(environment, configureServices: services =>
        {
            services.AddSingleton<TimeProvider>(clock);
            services.RemoveAll<IUnitOfWork>();
            services.AddScoped<IUnitOfWork>(provider => new ReviewFailingUnitOfWork(
                new EfUnitOfWork(provider.GetRequiredService<BandUpDbContext>()), failure));
        });
        User owner = CreateUser();
        await SeedVocabularyUsersAsync(factory, owner);
        ReviewItem original = await SeedDueCardAsync(factory, owner, clock.GetUtcNow());
        using HttpClient client = CreateClient(factory, owner);
        failure.Enabled = true;
        using (HttpResponseMessage failed = await CompleteAsync(client, original.Id, true, "retry-after-rollback"))
        {
            failed.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        }
        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            BandUpDbContext db = scope.ServiceProvider.GetRequiredService<BandUpDbContext>();
            (await db.ReviewEvents.AnyAsync(completion => completion.UserId == owner.Id)).ShouldBeFalse();
            ReviewItem unchanged = await db.ReviewItems.SingleAsync(item => item.Id == original.Id);
            unchanged.LeitnerBox.ShouldBe(original.LeitnerBox);
            unchanged.DueDate.ShouldBe(original.DueDate);
            unchanged.LastReviewedAt.ShouldBeNull();
        }
        failure.Enabled = false;
        using HttpResponseMessage retry = await CompleteAsync(client, original.Id, true, "retry-after-rollback");
        retry.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await DashboardAsync(client)).Reviews.Data!.ReviewedThisWeek.ShouldBe(1);
    }

    private static async Task SeedVocabularyUsersAsync(BandUpApiFactory factory, params User[] users)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        BandUpDbContext db = scope.ServiceProvider.GetRequiredService<BandUpDbContext>();
        db.Users.AddRange(users);
        foreach (User user in users)
        {
            db.CreditAccounts.Add(CreditAccount.Open(user.Id, 0, user.CreatedAt));
        }
        await db.SaveChangesAsync();
    }

    private static async Task<ReviewItem> SeedDueCardAsync(BandUpApiFactory factory, User owner, DateTimeOffset now, DateOnly? scheduledOn = null)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        BandUpDbContext db = scope.ServiceProvider.GetRequiredService<BandUpDbContext>();
        VocabCard card = VocabCard.Create(owner.Id, Guid.NewGuid().ToString(), "A context sentence.", now.AddDays(-10));
        ReviewItem review = ReviewItem.ScheduleVocabulary(card, scheduledOn ?? DateOnly.FromDateTime(now.UtcDateTime).AddDays(-3));
        db.AddRange(card, review);
        await db.SaveChangesAsync();
        return review;
    }

    private static Task<HttpResponseMessage> CompleteAsync(HttpClient client, Guid reviewId, bool correct,
        string? key = null, string? timeZone = null)
    {
        HttpRequestMessage request = new(HttpMethod.Post, $"/api/vocabulary/reviews/{reviewId}/complete" +
            (timeZone is null ? "" : $"?timeZone={Uri.EscapeDataString(timeZone)}")) { Content = JsonContent.Create(new { isCorrect = correct }) };
        if (key is not null)
        {
            request.Headers.TryAddWithoutValidation("Idempotency-Key", key);
        }
        return SendAndDisposeAsync(client, request);
    }

    private static async Task<HttpResponseMessage> SendAndDisposeAsync(HttpClient client, HttpRequestMessage request)
    {
        using (request)
        {
            return await client.SendAsync(request);
        }
    }

    private static async Task<DashboardReviewsResponse> DashboardAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<DashboardReviewsResponse>("/api/dashboard/reviews?timeZone=Asia%2FTehran", JsonSerialization.Options))!;

    private sealed class ReviewSaveFailure { public bool Enabled { get; set; } }
    private sealed class ReviewFailingUnitOfWork(EfUnitOfWork inner, ReviewSaveFailure failure) : IUnitOfWork
    {
        public Task BeginTransactionAsync(CancellationToken ct) => inner.BeginTransactionAsync(ct);
        public Task RollbackTransactionAsync(CancellationToken ct) => inner.RollbackTransactionAsync(ct);
        public Task CommitTransactionAsync(CancellationToken ct) => inner.CommitTransactionAsync(ct);
        public async Task<int> SaveChangesAsync(CancellationToken ct)
        {
            int saved = await inner.SaveChangesAsync(ct);
            if (failure.Enabled)
            {
                throw new InvalidOperationException("Simulated failure after saving but before commit");
            }
            return saved;
        }
    }
}
