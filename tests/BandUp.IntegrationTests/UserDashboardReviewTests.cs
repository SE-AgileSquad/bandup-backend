using System.Net;
using BandUp.Application.Features.Dashboard.User;
using BandUp.Application.Features.Vocabulary;
using BandUp.Domain.Vocabulary;
using BandUp.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NSubstitute;

namespace BandUp.IntegrationTests;

public sealed partial class UserDashboardTests
{
    private const string ReviewsUrl = "/api/dashboard/reviews";

    [Fact]
    public async Task Reviews_Without_Vocabulary_Projection_Are_Unavailable_And_Require_Authentication()
    {
        var owner = await SeedUserAsync();
        await using var factory = Factory(configure: services => services.RemoveAll<IVocabularyDashboardQueries>());
        using HttpClient client = Client(factory, owner);
        using HttpClient anonymous = factory.CreateClient();

        using HttpResponseMessage unauthorized = await anonymous.GetAsync(ReviewsUrl, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        Assert.True(unauthorized.Headers.CacheControl!.NoStore);

        DashboardReviewsResponse response = await ReviewsAsync(client, example: "reviews-unavailable");
        Assert.Equal("UTC", response.Context.TimeZone);
        Assert.Equal(DashboardWidgetState.Unavailable, response.Reviews.State);
        Assert.Equal("TRACKING_NOT_IMPLEMENTED", response.Reviews.ReasonCode);
        Assert.Null(response.Reviews.Data);
        Assert.False((await SummaryAsync(client)).Capabilities.ReviewHistory);
    }

    [Fact]
    public async Task Reviews_Respect_Local_Monday_And_Use_Only_The_Signed_In_Learners_Data()
    {
        var owner = await SeedUserAsync();
        var other = await SeedUserAsync();
        var empty = await SeedUserAsync();
        DateTimeOffset monday = new(2026, 11, 29, 20, 30, 0, TimeSpan.Zero);
        DateTimeOffset beforeMonday = monday.AddSeconds(-1);
        DateOnly sundayLocal = new(2026, 11, 29);
        DateOnly mondayLocal = sundayLocal.AddDays(1);
        TestClock clock = new();
        clock.Advance(beforeMonday - clock.GetUtcNow());

        await using var db = Db();
        VocabCard card = VocabCard.Create(owner.Id, "laid off", "Some staff were laid off.", monday.AddDays(-4));
        ReviewItem item = ReviewItem.ScheduleVocabulary(card, sundayLocal.AddDays(-2));
        db.AddRange(card, item);
        await db.SaveChangesAsync(Ct);

        IVocabularyDashboardQueries vocabulary = Substitute.For<IVocabularyDashboardQueries>();
        vocabulary.HasReviewHistory.Returns(true);
        vocabulary.GetReviewsAsync(owner.Id, Arg.Any<DateOnly>(), Arg.Any<DateTimeOffset>(),
                Arg.Any<DateTimeOffset>(), 4, Arg.Any<CancellationToken>())
            .Returns(new VocabularyDashboardReviewsDto(1, 0, [new(item.Id, card.Word, null, item.DueDate)]));
        vocabulary.GetReviewsAsync(other.Id, mondayLocal, monday, monday, 4, Arg.Any<CancellationToken>())
            .Returns(new VocabularyDashboardReviewsDto(0, 5, []));
        vocabulary.GetReviewsAsync(empty.Id, mondayLocal, monday, monday, 4, Arg.Any<CancellationToken>())
            .Returns(new VocabularyDashboardReviewsDto(0, 0, []));
        await using var factory = Factory(configure: services =>
        {
            services.AddSingleton<TimeProvider>(clock);
            services.AddSingleton(vocabulary);
        });
        using HttpClient client = Client(factory, owner);
        using HttpClient otherClient = Client(factory, other);
        using HttpClient emptyClient = Client(factory, empty);

        DashboardReviewsResponse before = await ReviewsAsync(client, TehranQuery);
        Assert.Equal(new DashboardDateRangeDto(mondayLocal.AddDays(-7), mondayLocal), before.Period);
        await vocabulary.Received(1).GetReviewsAsync(owner.Id, sundayLocal, monday.AddDays(-7), beforeMonday,
            4, Arg.Any<CancellationToken>());
        clock.Advance(TimeSpan.FromSeconds(1));

        DashboardReviewsResponse ready = await ReviewsAsync(client, TehranQuery, "reviews-ready");
        Assert.Equal(monday, ready.Context.GeneratedAt);
        Assert.Equal(mondayLocal, ready.Context.Today);
        Assert.Equal(new DashboardDateRangeDto(mondayLocal, mondayLocal.AddDays(7)), ready.Period);
        await vocabulary.Received(1).GetReviewsAsync(owner.Id, mondayLocal, monday, monday,
            4, Arg.Any<CancellationToken>());
        Assert.Equal(DashboardWidgetState.Ready, ready.Reviews.State);
        Assert.Equal(item.Id, Assert.Single(ready.Reviews.Data!.PreviewItems).ReviewId);
        Assert.Equal((await DueAsync(client, TehranQuery)).TotalCount, ready.Reviews.Data.DueCount);
        DashboardSummaryDto summary = await SummaryAsync(client, Url + TehranQuery);
        Assert.True(summary.Capabilities.ReviewHistory);
        Assert.True(summary.Capabilities.ParaphraseReviews);
        Assert.Contains(summary.NextActions, action => action.Kind == DashboardActionKind.ReviewVocabulary);

        DashboardReviewsResponse historyOnly = await ReviewsAsync(otherClient, TehranQuery);
        Assert.Equal(DashboardWidgetState.Ready, historyOnly.Reviews.State);
        Assert.Equal(0, historyOnly.Reviews.Data!.DueCount);
        Assert.Equal(5, historyOnly.Reviews.Data.ReviewedThisWeek);
        Assert.Empty(historyOnly.Reviews.Data.PreviewItems);
        Assert.DoesNotContain((await SummaryAsync(otherClient, Url + TehranQuery)).NextActions,
            action => action.Kind == DashboardActionKind.ReviewVocabulary);

        DashboardReviewsResponse noActivity = await ReviewsAsync(emptyClient, TehranQuery, "reviews-empty");
        Assert.Equal(DashboardWidgetState.Empty, noActivity.Reviews.State);
        Assert.Null(noActivity.Reviews.Data);
    }

    [Fact]
    public async Task Reviews_Validate_Inputs_Before_Querying_And_Fail_Independently_Of_Summary()
    {
        var owner = await SeedUserAsync();
        IVocabularyDashboardQueries vocabulary = Substitute.For<IVocabularyDashboardQueries>();
        vocabulary.HasReviewHistory.Returns(true);
        vocabulary.GetReviewsAsync(owner.Id, Arg.Any<DateOnly>(), Arg.Any<DateTimeOffset>(),
                Arg.Any<DateTimeOffset>(), 4, Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromException<VocabularyDashboardReviewsDto>(new InvalidOperationException()));
        await using var factory = Factory(configure: services => services.AddSingleton(vocabulary));
        using HttpClient client = Client(factory, owner);

        foreach (string query in new[] { "?timeZone=Bad%2FZone", "?timeZone=", "?timeZone=UTC&timeZone=UTC", "?userId=" + Guid.NewGuid() })
        {
            using HttpResponseMessage badRequest = await client.GetAsync(ReviewsUrl + query, Ct);
            Assert.Equal(HttpStatusCode.BadRequest, badRequest.StatusCode);
            Assert.True(badRequest.Headers.CacheControl!.NoStore);
        }
        await vocabulary.DidNotReceiveWithAnyArgs().GetReviewsAsync(default, default, default, default, default, default);

        using HttpResponseMessage failed = await client.GetAsync(ReviewsUrl, Ct);
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        Assert.True(failed.Headers.CacheControl!.NoStore);
        Assert.True((await SummaryAsync(client)).Capabilities.ReviewHistory);
    }

    private static async Task<DashboardReviewsResponse> ReviewsAsync(
        HttpClient client, string query = "", string? example = null)
    {
        using HttpResponseMessage response = await client.GetAsync(ReviewsUrl + query, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl!.NoStore);
        return await ReadExampleAsync<DashboardReviewsResponse>(response, example);
    }
}
