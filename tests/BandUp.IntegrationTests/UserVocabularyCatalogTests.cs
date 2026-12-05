using System.Net;
using System.Net.Http.Json;
using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Vocabulary;
using BandUp.Application.Features.Vocabulary.ListDueReviews;
using BandUp.Application.Features.Vocabulary.RecordVocabularyReview;
using BandUp.Application.Features.Vocabulary.SaveVocabCard;
using BandUp.Domain.Identity;
using BandUp.Domain.Vocabulary;
using BandUp.Infrastructure.Persistence;
using BandUp.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
namespace BandUp.IntegrationTests;
[Collection(BandUpCollection.Name)]
public sealed partial class UserVocabularyCatalogTests(BandUpTestEnvironment environment)
{
    [Fact]
    public async Task Catalog_Search_Is_Paged_And_Case_Insensitive_And_Has_Per_User_Selection_State()
    {
        await using var factory = new BandUpApiFactory(environment);
        using var owner = await ClientAsync(factory);
        using var other = await ClientAsync(factory);
        string marker = Guid.NewGuid().ToString("N");
        var ids = new List<Guid>();
        for (int i = 0; i < 4; i++)
        {
            ids.Add(await CatalogTestData.SeedAsync(environment.MigratedConnectionString, $"{marker} {i}"));
        }
        var page = await owner.GetFromJsonAsync<PagedResult<CatalogVocabularyDto>>(
            $"/api/vocabulary/catalog?search=%20{marker.ToUpperInvariant()}%20&pageSize=2");
        page!.TotalCount.ShouldBe(4);
        page.Items.Select(item => item.Id).ShouldBe(ids.Take(2));
        foreach (Guid id in ids.Take(2))
        {
            using var save = await owner.PostAsJsonAsync("/api/vocabulary/cards", new { vocabularyId = id });
            save.StatusCode.ShouldBe(HttpStatusCode.Created, await save.Content.ReadAsStringAsync());
        }
        var all = await owner.GetFromJsonAsync<PagedResult<CatalogVocabularyDto>>($"/api/vocabulary/catalog?search={marker}");
        all!.Items.Count(item => item.IsSaved).ShouldBe(2);
        var foreign = await other.GetFromJsonAsync<PagedResult<CatalogVocabularyDto>>($"/api/vocabulary/catalog?search={marker}");
        foreign!.Items.ShouldAllBe(item => !item.IsSaved && item.CardId == null);
        var personal = await owner.GetFromJsonAsync<PagedResult<VocabCardDto>>("/api/vocabulary/cards");
        personal!.Items.Count.ShouldBe(2);
        personal.Items.ShouldAllBe(item => item.VocabularyId.HasValue && item.ReviewId.HasValue && item.LeitnerBox == 1);
        using var anonymous = factory.CreateClient();
        (await anonymous.GetAsync("/api/vocabulary/catalog")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await anonymous.GetAsync("/api/vocabulary/summary")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Shared_Edits_Reach_Saved_Cards_And_Inactive_Words_Keep_Existing_Reviews()
    {
        var clock = new Clock();
        await using var factory = new BandUpApiFactory(environment, configureServices: services => services.AddSingleton<TimeProvider>(clock));
        using var owner = await ClientAsync(factory);
        using var other = await ClientAsync(factory);
        using var admin = await ClientAsync(factory, Role.Admin);
        Guid id = await CatalogTestData.SeedAsync(environment.MigratedConnectionString, Guid.NewGuid().ToString("N"));
        var saved = await SaveAsync(owner, id);
        using var foreignDelete = await DeleteAsync(other, saved.Id);
        foreignDelete.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        string changed = "edited " + Guid.NewGuid().ToString("N");
        using var edit = await admin.PutAsJsonAsync($"/api/admin/vocabulary/{id}", new { word = changed, paraphrase = "Updated equivalent", contextSentence = "Updated context." });
        edit.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var cards = await owner.GetFromJsonAsync<PagedResult<VocabCardDto>>("/api/vocabulary/cards");
        cards!.Items.Single().Word.ShouldBe(changed);
        cards.Items.Single().Paraphrase.ShouldBe("Updated equivalent");
        using var deactivate = await admin.SendAsync(new HttpRequestMessage(HttpMethod.Delete, $"/api/admin/vocabulary/{id}") { Content = JsonContent.Create(new { }) });
        deactivate.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        using var unavailable = await other.PostAsJsonAsync("/api/vocabulary/cards", new { vocabularyId = id });
        unavailable.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await SaveAsync(owner, id)).ShouldBe(saved);
        clock.AdvanceDays(1);
        var due = await owner.GetFromJsonAsync<PagedResult<DueVocabularyReviewDto>>("/api/vocabulary/reviews/due");
        due!.Items.Single().Word.ShouldBe(changed);
        due.Items.Single().VocabularyId.ShouldBe(id);
        using var deleted = await DeleteAsync(owner, saved.Id);
        deleted.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        // The global word remains; the admin can physically remove it after the last user reference disappears.
        using var remove = await admin.SendAsync(new HttpRequestMessage(HttpMethod.Delete, $"/api/admin/vocabulary/{id}") { Content = JsonContent.Create(new { }) });
        remove.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        using var missing = await admin.GetAsync($"/api/admin/vocabulary/{id}");
        missing.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Summary_And_Review_Levels_Agree_And_Deleted_Cards_Keep_Word_History()
    {
        var clock = new Clock();
        await using var factory = new BandUpApiFactory(environment, configureServices: services => services.AddSingleton<TimeProvider>(clock));
        using var owner = await ClientAsync(factory);
        Guid id = await CatalogTestData.SeedAsync(environment.MigratedConnectionString, Guid.NewGuid().ToString("N"));
        var saved = await SaveAsync(owner, id);
        var first = await owner.GetFromJsonAsync<VocabularySummaryDto>("/api/vocabulary/summary");
        first!.TotalCards.ShouldBe(1);
        first.DueCount.ShouldBe(0);
        first.NextReviewDate.ShouldBe(saved.DueDate);
        first.Levels.Select(level => level.IntervalDays).ShouldBe(new[] { 1, 2, 4, 8, 16 });
        first.Levels.Single(level => level.Level == 1).CardCount.ShouldBe(1);
        clock.AdvanceDays(1);
        (await owner.GetFromJsonAsync<VocabularySummaryDto>("/api/vocabulary/summary"))!.DueCount.ShouldBe(1);
        string path = $"/api/vocabulary/reviews/{saved.ReviewId}/complete";
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(new { isCorrect = true }) };
        request.Headers.Add("Idempotency-Key", "catalog-completion");
        using var response = await owner.SendAsync(request);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var review = (await response.Content.ReadFromJsonAsync<VocabularyReviewDto>())!;
        review.LeitnerBox.ShouldBe(2);
        // Paraphrase Trainer history must not inflate the word-card page's daily counts.
        await using (var db = BandUpTestEnvironment.CreateContext(environment.MigratedConnectionString))
        {
            Guid userId = await db.VocabCards.Where(card => card.Id == saved.Id).Select(card => card.UserId).SingleAsync();
            var pair = ParaphrasePair.CreateDraft("Original sentence", "Equivalent sentence", userId);
            pair.Approve();
            var trainerReview = ReviewItem.ScheduleParaphrase(userId, pair, DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime).AddDays(-1));
            trainerReview.RecordReview(false, clock.GetUtcNow());
            db.AddRange(pair, trainerReview, ReviewEvent.Create(trainerReview, false, "UTC", null));
            await db.SaveChangesAsync();
        }
        var completed = await owner.GetFromJsonAsync<VocabularySummaryDto>("/api/vocabulary/summary");
        completed!.ReviewedToday.ShouldBe(1);
        completed.RememberedToday.ShouldBe(1);
        completed.MissedToday.ShouldBe(0);
        completed.DueCount.ShouldBe(0);
        completed.Levels.Single(level => level.Level == 2).CardCount.ShouldBe(1);
        using var deletion = await DeleteAsync(owner, saved.Id);
        deletion.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var empty = await owner.GetFromJsonAsync<VocabularySummaryDto>("/api/vocabulary/summary");
        empty!.TotalCards.ShouldBe(0);
        empty.NextReviewDate.ShouldBeNull();
        empty.ReviewedToday.ShouldBe(1);
        using var stale = await owner.PostAsJsonAsync(path, new { isCorrect = false });
        stale.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var readded = await SaveAsync(owner, id);
        readded.ReviewId.ShouldNotBe(saved.ReviewId);
    }

    [Fact]
    public async Task Manual_Creation_Invalid_Ids_And_Invalid_Timezones_Are_Rejected_Without_Writes()
    {
        await using var factory = new BandUpApiFactory(environment);
        using var owner = await ClientAsync(factory);
        foreach (object body in new object[] { new { word = "manual", contextSentence = "Manual context." }, new { vocabularyId = Guid.Empty } })
        {
            using var invalid = await owner.PostAsJsonAsync("/api/vocabulary/cards", body);
            invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }
        using var missing = await owner.PostAsJsonAsync("/api/vocabulary/cards", new { vocabularyId = Guid.NewGuid() });
        missing.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        using var badZone = await owner.GetAsync("/api/vocabulary/summary?timeZone=Invalid%2FZone");
        badZone.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await owner.GetFromJsonAsync<PagedResult<VocabCardDto>>("/api/vocabulary/cards"))!.Items.ShouldBeEmpty();
    }

    private static async Task<SavedVocabCardDto> SaveAsync(HttpClient client, Guid id)
    {
        using var response = await client.PostAsJsonAsync("/api/vocabulary/cards", new { vocabularyId = id });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<SavedVocabCardDto>())!;
    }
    private static Task<HttpResponseMessage> DeleteAsync(HttpClient client, Guid id) => client.SendAsync(
        new HttpRequestMessage(HttpMethod.Delete, $"/api/vocabulary/cards/{id}") { Content = JsonContent.Create(new { }) });
    private async Task<HttpClient> ClientAsync(BandUpApiFactory factory, Role role = Role.User)
    {
        var now = TimeProvider.System.GetUtcNow();
        var user = User.Create($"{Guid.NewGuid():N}@example.test", "Word learner", "hash", now);
        user.ChangeRole(role);
        await using var db = BandUpTestEnvironment.CreateContext(environment.MigratedConnectionString);
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var client = factory.CreateClient();
        var token = factory.Services.GetRequiredService<ITokenService>().CreateAccessToken(user.Id, role.ToString(), now).Value;
        client.DefaultRequestHeaders.Add("Cookie", $"bu_at={token}");
        client.DefaultRequestHeaders.Add("X-Requested-With", "bandup");
        return client;
    }
    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _now;
        public void AdvanceDays(int days) => _now = _now.AddDays(days);
    }
}
