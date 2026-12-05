using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Identity;
using BandUp.Application.Features.Vocabulary;
using BandUp.Application.Features.Vocabulary.ListDueReviews;
using BandUp.Application.Features.Vocabulary.RecordVocabularyReview;
using BandUp.Application.Features.Vocabulary.SaveVocabCard;
using BandUp.Domain.Content;
using BandUp.Domain.Identity;
using BandUp.Infrastructure.Persistence;
using BandUp.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Shouldly;

namespace BandUp.IntegrationTests;

[Collection(BandUpCollection.Name)]
public sealed partial class VocabularyTests(BandUpTestEnvironment environment)
{
    [Fact]
    public async Task Saving_And_Reviewing_A_Word_Uses_The_Owners_Queue_And_The_Server_Clock()
    {
        ReviewClock clock = new();
        User owner = CreateUser();
        User other = CreateUser();
        await using (BandUpDbContext db = BandUpTestEnvironment.CreateContext(environment.MigratedConnectionString))
        {
            db.Users.AddRange(owner, other);
            await db.SaveChangesAsync();
        }

        await using BandUpApiFactory factory = CreateFactory(clock);
        using HttpClient client = CreateClient(factory, owner);
        using HttpClient otherClient = CreateClient(factory, other);
        using HttpClient anonymousClient = factory.CreateClient();

        using HttpResponseMessage anonymous = await anonymousClient.GetAsync("/api/vocabulary/reviews/due");
        anonymous.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        using HttpResponseMessage saved = await client.PostAsJsonAsync("/api/vocabulary/cards",
            new { vocabularyId = await CatalogTestData.SeedAsync(environment.MigratedConnectionString, "nest") });
        saved.StatusCode.ShouldBe(HttpStatusCode.Created, await saved.Content.ReadAsStringAsync());
        SavedVocabCardDto card = (await saved.Content.ReadFromJsonAsync<SavedVocabCardDto>())!;
        card.DueDate.ShouldBe(new DateOnly(2026, 11, 14));
        string reviewPath = $"/api/vocabulary/reviews/{card.ReviewId}/complete";

        using HttpResponseMessage early = await client.PostAsJsonAsync(reviewPath, new { isCorrect = true });
        early.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        using HttpResponseMessage foreign = await otherClient.PostAsJsonAsync(reviewPath, new { isCorrect = true });
        foreign.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        clock.AdvanceDays(1);
        (await ReadDueAsync(otherClient)).Items.ShouldBeEmpty();
        DueVocabularyReviewDto due = (await ReadDueAsync(client)).Items.Single();
        due.Id.ShouldBe(card.ReviewId);
        due.VocabCardId.ShouldBe(card.Id);
        due.Word.ShouldBe("nest");

        Task<HttpResponseMessage> firstReview = client.PostAsJsonAsync(reviewPath, new { isCorrect = true });
        Task<HttpResponseMessage> secondReview = client.PostAsJsonAsync(reviewPath, new { isCorrect = true });
        await Task.WhenAll(firstReview, secondReview);
        using HttpResponseMessage firstResult = await firstReview;
        using HttpResponseMessage secondResult = await secondReview;
        HttpResponseMessage accepted = firstResult.IsSuccessStatusCode ? firstResult : secondResult;
        HttpResponseMessage rejected = firstResult.IsSuccessStatusCode ? secondResult : firstResult;
        accepted.StatusCode.ShouldBe(HttpStatusCode.OK, await accepted.Content.ReadAsStringAsync());
        rejected.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        VocabularyReviewDto updated = (await accepted.Content.ReadFromJsonAsync<VocabularyReviewDto>())!;
        updated.LeitnerBox.ShouldBe(2);
        updated.DueDate.ShouldBe(new DateOnly(2026, 11, 16));
        (await ReadDueAsync(client)).Items.ShouldBeEmpty();

        clock.AdvanceDays(2);
        using HttpResponseMessage incorrect = await client.PostAsJsonAsync(reviewPath, new { isCorrect = false });
        incorrect.StatusCode.ShouldBe(HttpStatusCode.OK);
        VocabularyReviewDto reset = (await incorrect.Content.ReadFromJsonAsync<VocabularyReviewDto>())!;
        reset.LeitnerBox.ShouldBe(1);
        reset.StreakCorrect.ShouldBe(0);
        reset.DueDate.ShouldBe(new DateOnly(2026, 11, 17));
    }

    [Fact]
    public async Task A_Card_Can_Link_To_A_Published_Question_And_Concurrent_Duplicates_Resolve_To_The_Same_Card()
    {
        ReviewClock clock = new();
        User owner = CreateUser();
        Passage published = Passage.CreateDraft("Birds", "The birds build nests.", "BandUp", "Original", owner.Id);
        Question question = published.AddQuestion(QuestionType.SentenceCompletion, "The birds build ___.", 1);
        question.SetExplanation("The birds build nests.", "The birds build nests.");
        question.SetAnswerKey("nests");
        question.VerifyAnswerKey(owner.Id, clock.GetUtcNow());
        var vocabularyId = await CatalogTestData.SeedAsync(environment.MigratedConnectionString, "nest");
        question.SetVocabulary([vocabularyId]);
        question.VerifyAnswerKey(owner.Id, clock.GetUtcNow());
        published.Publish(clock.GetUtcNow());
        Passage draft = Passage.CreateDraft("Draft", "Draft body", "BandUp", "Original", owner.Id);
        Question draftQuestion = draft.AddQuestion(QuestionType.SentenceCompletion, "Draft ___.", 1);
        await using (BandUpDbContext db = BandUpTestEnvironment.CreateContext(environment.MigratedConnectionString))
        {
            db.Users.Add(owner);
            db.Passages.AddRange(published, draft);
            var attempt = BandUp.Domain.Exams.Attempt.Start(owner.Id, published.Id, clock.GetUtcNow().AddMinutes(-2), TimeSpan.FromMinutes(20));
            attempt.Submit([], [new(question.Id, question.Type, "nests", [])], Guid.NewGuid().ToString(), clock.GetUtcNow().AddMinutes(-1));
            db.Attempts.Add(attempt);
            await db.SaveChangesAsync();
        }

        await using BandUpApiFactory factory = CreateFactory(clock);
        using HttpClient client = CreateClient(factory, owner);
        const string cardsPath = "/api/vocabulary/cards";
        using HttpResponseMessage draftSource = await client.PostAsJsonAsync(cardsPath,
            new { vocabularyId, sourceQuestionId = draftQuestion.Id });
        draftSource.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        object input = new { vocabularyId, sourceQuestionId = question.Id };
        Task<HttpResponseMessage> first = client.PostAsJsonAsync(cardsPath, input);
        Task<HttpResponseMessage> second = client.PostAsJsonAsync(cardsPath,
            new { vocabularyId, sourceQuestionId = question.Id });
        await Task.WhenAll(first, second);
        using HttpResponseMessage firstResult = await first;
        using HttpResponseMessage secondResult = await second;
        HttpStatusCode[] statuses = [firstResult.StatusCode, secondResult.StatusCode];
        statuses.ShouldAllBe(status => status == HttpStatusCode.Created);
        (await firstResult.Content.ReadFromJsonAsync<SavedVocabCardDto>())
            .ShouldBe(await secondResult.Content.ReadFromJsonAsync<SavedVocabCardDto>());
        var savedCards = await client.GetFromJsonAsync<PagedResult<VocabCardDto>>(cardsPath);
        Assert.Equal(question.Id, Assert.Single(savedCards!.Items).SourceQuestionId);

        clock.AdvanceDays(1);
        (await ReadDueAsync(client)).Items.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task Cards_Can_Be_Listed_And_Deleted_Only_By_Owner_With_Concurrent_Review()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        const string cards = "/api/vocabulary/cards";
        ReviewClock clock = new();
        User owner = CreateUser();
        User other = CreateUser();
        ReviewDeleteGate gate = new();
        await using (var db = BandUpTestEnvironment.CreateContext(environment.MigratedConnectionString))
        {
            db.AddRange(owner, other);
            await db.SaveChangesAsync(ct);
        }
        await using var factory = CreateFactory(clock, gate);
        using HttpClient client = CreateClient(factory, owner);
        using HttpClient foreign = CreateClient(factory, other);

        using var tooLong = await client.PostAsJsonAsync(cards,
            new { word = "nest", contextSentence = "The birds build nests.", meaning = new string('x', 501) }, ct);
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        var first = await SaveAsync(" nest ", "  a bird's home  ");
        clock.AdvanceDays(1);
        var second = await SaveAsync("spring", "  ");
        Assert.Null(second.Meaning);
        using var duplicate = await client.PostAsJsonAsync(cards,
            new { vocabularyId = first.VocabularyId, word = "forged", contextSentence = "forged", meaning = "forged" }, ct);
        Assert.Equal(HttpStatusCode.Created, duplicate.StatusCode);

        using var pageOneResponse = await client.GetAsync(cards + "?pageSize=1", ct);
        Assert.True(pageOneResponse.Headers.CacheControl!.NoStore);
        var pageOne = await pageOneResponse.Content.ReadFromJsonAsync<PagedResult<VocabCardDto>>(ct);
        Assert.Equal(2, pageOne!.TotalCount);
        Assert.Equal(second.Id, Assert.Single(pageOne.Items).Id);
        var pageTwo = await client.GetFromJsonAsync<PagedResult<VocabCardDto>>(cards + "?page=2&pageSize=1", ct);
        var listed = Assert.Single(pageTwo!.Items);
        Assert.Equal(first.Id, listed.Id);
        Assert.Equal("nest", listed.Word);
        Assert.Equal("The birds build nests.", listed.ContextSentence);
        Assert.Equal("a bird's home", listed.Paraphrase);
        Assert.Equal(listed.Meaning, first.Meaning);
        Assert.Empty((await foreign.GetFromJsonAsync<PagedResult<VocabCardDto>>(cards, ct))!.Items);
        using var foreignDelete = await DeleteAsync(foreign, first.Id);
        Assert.Equal(HttpStatusCode.NotFound, foreignDelete.StatusCode);

        var reviewPath = $"/api/vocabulary/reviews/{first.ReviewId}/complete";
        gate.Arm();
        using HttpRequestMessage original = Completion();
        Task<HttpResponseMessage> review = client.SendAsync(original, ct);
        Task<HttpResponseMessage> deletion;
        try
        {
            int reviewerPid = await gate.ReviewLocked.Task.WaitAsync(TimeSpan.FromSeconds(15), ct);
            deletion = DeleteAsync(client, first.Id);
            int deletePid = await gate.DeleteStarted.Task.WaitAsync(TimeSpan.FromSeconds(15), ct);
            await WaitForBlockedDeleteAsync(reviewerPid, deletePid);
        }
        finally
        {
            gate.ResumeReview.TrySetResult();
        }

        using var reviewed = await review;
        using var deleted = await deletion;
        Assert.Equal(HttpStatusCode.OK, reviewed.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.True(deleted.Headers.CacheControl!.NoStore);
        using var stale = await client.PostAsJsonAsync(reviewPath, new { isCorrect = true }, ct);
        Assert.Equal(HttpStatusCode.NotFound, stale.StatusCode);
        using HttpRequestMessage retry = Completion();
        using var replayed = await client.SendAsync(retry, ct);
        Assert.Equal(HttpStatusCode.OK, replayed.StatusCode);
        Assert.Equal(await reviewed.Content.ReadAsStringAsync(ct), await replayed.Content.ReadAsStringAsync(ct));
        await using var verification = BandUpTestEnvironment.CreateContext(environment.MigratedConnectionString);
        Assert.False(await verification.VocabCards.AnyAsync(card => card.Id == first.Id, ct));
        Assert.False(await verification.ReviewItems.AnyAsync(item => item.Id == first.ReviewId, ct));
        var history = await verification.ReviewEvents.SingleAsync(item => item.UserId == owner.Id, ct);
        Assert.Equal(first.ReviewId, history.ReviewItemId);
        Assert.Null(history.ActiveReviewItemId);
        Assert.Equal(second.Id, Assert.Single((await client.GetFromJsonAsync<PagedResult<VocabCardDto>>(cards, ct))!.Items).Id);
        Assert.NotEqual(first.ReviewId, (await SaveAsync("nest", "a bird's home")).ReviewId);

        HttpRequestMessage Completion()
        {
            HttpRequestMessage request = new(HttpMethod.Post, reviewPath) { Content = JsonContent.Create(new { isCorrect = true }) };
            request.Headers.Add("Idempotency-Key", "review-before-delete");
            return request;
        }

        async Task<SavedVocabCardDto> SaveAsync(string word, string meaning)
        {
            using var response = await client.PostAsJsonAsync(cards,
                new { vocabularyId = await CatalogTestData.SeedAsync(environment.MigratedConnectionString, word, meaning) }, ct);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<SavedVocabCardDto>(ct))!;
        }

        async Task<HttpResponseMessage> DeleteAsync(HttpClient caller, Guid id)
        {
            using HttpRequestMessage request = new(HttpMethod.Delete, $"{cards}/{id}") { Content = JsonContent.Create(new { }) };
            return await caller.SendAsync(request, ct);
        }

        async Task WaitForBlockedDeleteAsync(int reviewerPid, int deletePid)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            await using var connection = new NpgsqlConnection(environment.MigratedConnectionString);
            await connection.OpenAsync(timeout.Token);
            await using var command = new NpgsqlCommand(
                "SELECT @reviewer = ANY(pg_blocking_pids(@deleter))", connection);
            command.Parameters.AddWithValue("reviewer", reviewerPid);
            command.Parameters.AddWithValue("deleter", deletePid);
            while (await command.ExecuteScalarAsync(timeout.Token) is not true)
            {
                timeout.Token.ThrowIfCancellationRequested();
            }
        }
    }

    private BandUpApiFactory CreateFactory(ReviewClock clock, ReviewDeleteGate? gate = null) =>
        new(environment, configureServices: services =>
        {
            services.AddSingleton<TimeProvider>(clock);
            if (gate is not null)
            {
                services.ConfigureDbContext<BandUpDbContext>(options => options.AddInterceptors(gate));
            }
        });

    private sealed class ReviewDeleteGate : DbCommandInterceptor
    {
        private int _armed;
        public TaskCompletionSource<int> ReviewLocked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<int> DeleteStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ResumeReview { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Arm() => Volatile.Write(ref _armed, 1);

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Volatile.Read(ref _armed) == 1
                && command.Connection is NpgsqlConnection connection
                && command.CommandText.Contains("DELETE FROM vocabulary.vocab_cards", StringComparison.Ordinal))
            {
                DeleteStarted.TrySetResult(connection.ProcessID);
            }
            return new(result);
        }

        public override async ValueTask<int> NonQueryExecutedAsync(DbCommand command,
            CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            if (Volatile.Read(ref _armed) == 1
                && command.Connection is NpgsqlConnection connection
                && command.CommandText.Contains("FROM vocabulary.review_items", StringComparison.Ordinal)
                && command.CommandText.Contains("FOR UPDATE", StringComparison.Ordinal)
                && ReviewLocked.TrySetResult(connection.ProcessID))
            {
                await ResumeReview.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
            }
            return result;
        }
    }

    private static User CreateUser() =>
        User.Create($"{Guid.NewGuid():N}@example.test", "Learner", "test-hash", DateTimeOffset.UtcNow);

    private static HttpClient CreateClient(BandUpApiFactory factory, User user)
    {
        HttpClient client = factory.CreateClient();
        AccessToken token = factory.Services.GetRequiredService<ITokenService>()
            .CreateAccessToken(user.Id, nameof(Role.User), DateTimeOffset.UtcNow);
        client.DefaultRequestHeaders.Add("Cookie", $"bu_at={token.Value}");
        client.DefaultRequestHeaders.Add("X-Requested-With", "bandup");
        return client;
    }

    private static async Task<PagedResult<DueVocabularyReviewDto>> ReadDueAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<PagedResult<DueVocabularyReviewDto>>("/api/vocabulary/reviews/due"))!;

    private sealed class ReviewClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 11, 13, 23, 55, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void AdvanceDays(int days) => _now = _now.AddDays(days);
        public void SetUtc(DateTimeOffset now) => _now = now;
    }
}
