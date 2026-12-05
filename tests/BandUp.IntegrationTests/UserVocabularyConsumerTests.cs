using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BandUp.Application.Common;
using BandUp.Application.Features.Dashboard.User;
using BandUp.Application.Features.Vocabulary;
using BandUp.Application.Features.Vocabulary.ListDueReviews;
using BandUp.Domain.Billing;
using BandUp.Domain.Identity;
using BandUp.Domain.Vocabulary;
using BandUp.Infrastructure;
using BandUp.Infrastructure.Persistence;
using BandUp.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace BandUp.IntegrationTests;

public sealed partial class UserVocabularyCatalogTests
{
    [Fact]
    public async Task Dashboard_Preview_Uses_Shared_Content_And_Counts_Only_The_Owners_Selected_Cards()
    {
        var clock = new Clock();
        await using var factory = new BandUpApiFactory(environment,
            configureServices: services => services.AddSingleton<TimeProvider>(clock));
        using var owner = await ClientAsync(factory);
        using var other = await ClientAsync(factory);
        using var admin = await ClientAsync(factory, Role.Admin);
        Guid ownerId = (await owner.GetFromJsonAsync<JsonElement>("/api/auth/me")).GetProperty("id").GetGuid();
        Guid otherId = (await other.GetFromJsonAsync<JsonElement>("/api/auth/me")).GetProperty("id").GetGuid();
        Guid wordId = await CatalogTestData.SeedAsync(environment.MigratedConnectionString, Guid.NewGuid().ToString("N"));
        await CatalogTestData.SeedAsync(environment.MigratedConnectionString, "unsaved " + Guid.NewGuid().ToString("N"));
        var mine = await SaveAsync(owner, wordId);
        var theirs = await SaveAsync(other, wordId);
        ReviewItem legacySchedule;
        await using (var db = BandUpTestEnvironment.CreateContext(environment.MigratedConnectionString))
        {
            var legacy = VocabCard.Create(ownerId, "Legacy private expression", "Private context", clock.GetUtcNow().AddDays(-4));
            legacySchedule = ReviewItem.ScheduleVocabulary(legacy, new DateOnly(2026, 11, 27));
            db.AddRange(legacy, legacySchedule,
                CreditAccount.Open(ownerId, 0, clock.GetUtcNow()), CreditAccount.Open(otherId, 0, clock.GetUtcNow()));
            await db.SaveChangesAsync();
        }
        clock.AdvanceDays(1);
        var reviews = await owner.GetFromJsonAsync<DashboardReviewsResponse>("/api/dashboard/reviews", JsonSerialization.Options);
        reviews!.Reviews.Data!.DueVocabularyCount.ShouldBe(2);
        reviews.Reviews.Data.PreviewItems.Select(item => item.ReviewId).ShouldBe(new[] { legacySchedule.Id, mine.ReviewId });
        reviews.Reviews.Data.PreviewItems.ShouldNotContain(item => item.ReviewId == theirs.ReviewId);
        var otherReviews = await other.GetFromJsonAsync<DashboardReviewsResponse>("/api/dashboard/reviews", JsonSerialization.Options);
        otherReviews!.Reviews.Data!.DueVocabularyCount.ShouldBe(1);
        var summary = await owner.GetFromJsonAsync<DashboardSummaryDto>("/api/dashboard/summary", JsonSerialization.Options);
        summary!.NextActions.ShouldContain(action => action.Kind == DashboardActionKind.ReviewVocabulary);
        using var changed = await admin.PutAsJsonAsync($"/api/admin/vocabulary/{wordId}", new
        { word = "Updated shared " + Guid.NewGuid().ToString("N"), paraphrase = "Updated equivalent", contextSentence = "Updated shared example." });
        changed.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var after = await owner.GetFromJsonAsync<DashboardReviewsResponse>("/api/dashboard/reviews", JsonSerialization.Options);
        var preview = after!.Reviews.Data!.PreviewItems.Single(item => item.ReviewId == mine.ReviewId);
        preview.Word.ShouldStartWith("Updated shared ");
        preview.Paraphrase.ShouldBe("Updated equivalent");
        var due = await owner.GetFromJsonAsync<PagedResult<DueVocabularyReviewDto>>("/api/vocabulary/reviews/due");
        due!.Items.Single(item => item.Id == mine.ReviewId).Word.ShouldBe(preview.Word);
        using var deactivated = await admin.SendAsync(new HttpRequestMessage(HttpMethod.Delete, $"/api/admin/vocabulary/{wordId}")
        { Content = JsonContent.Create(new { }) });
        deactivated.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await owner.GetFromJsonAsync<DashboardReviewsResponse>("/api/dashboard/reviews", JsonSerialization.Options))!
            .Reviews.Data!.DueVocabularyCount.ShouldBe(2);
        using var complete = await owner.PostAsJsonAsync($"/api/vocabulary/reviews/{mine.ReviewId}/complete", new { isCorrect = true });
        complete.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var removed = await DeleteAsync(owner, mine.Id);
        removed.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var ownAfter = await owner.GetFromJsonAsync<DashboardReviewsResponse>("/api/dashboard/reviews", JsonSerialization.Options);
        ownAfter!.Reviews.Data!.DueVocabularyCount.ShouldBe(1);
        ownAfter.Reviews.Data.ReviewedThisWeek.ShouldBe(1);
        (await other.GetFromJsonAsync<DashboardReviewsResponse>("/api/dashboard/reviews", JsonSerialization.Options))!
            .Reviews.Data!.PreviewItems.Single().ReviewId.ShouldBe(theirs.ReviewId);
    }
}
