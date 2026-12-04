using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Identity;
using BandUp.Application.Features.Vocabulary;

namespace BandUp.Application.Features.Dashboard.User;

public sealed record GetDashboardReviewsQuery(DashboardCalendar Calendar) : IQuery<DashboardReviewsResponse>;

public sealed class GetDashboardReviewsHandler(
    ICurrentUser currentUser, IUserRepository users, IVocabularyDashboardQueries? vocabulary = null)
    : IQueryHandler<GetDashboardReviewsQuery, DashboardReviewsResponse>
{
    private const int PreviewLimit = 4;

    public async Task<Result<DashboardReviewsResponse>> HandleAsync(
        GetDashboardReviewsQuery query, CancellationToken cancellationToken)
    {
        if (!currentUser.IsAuthenticated || currentUser.UserId is not { } userId || userId == Guid.Empty
            || await users.GetByIdAsync(userId, cancellationToken) is not { IsActive: true })
        {
            return Result<DashboardReviewsResponse>.Failure(Error.Unauthorized("Sign in to access this resource."));
        }

        DashboardContextDto context = query.Calendar.Context;
        DashboardDateRangeDto period = query.Calendar.CurrentWeek;
        if (vocabulary is null)
        {
            return Result<DashboardReviewsResponse>.Success(new(context, period,
                DashboardWidgetDto<VocabularyDashboardReviewsDto>.Unavailable("TRACKING_NOT_IMPLEMENTED")));
        }

        (DateTimeOffset weekStartUtc, _) = query.Calendar.UtcBounds(period);
        VocabularyDashboardReviewsDto data = await vocabulary.GetReviewsAsync(
            userId, context.Today, weekStartUtc, context.GeneratedAt, PreviewLimit, cancellationToken);
        DashboardWidgetDto<VocabularyDashboardReviewsDto> widget = data.TotalDueCount == 0 && data.ReviewedThisWeek == 0
            ? DashboardWidgetDto<VocabularyDashboardReviewsDto>.Empty()
            : DashboardWidgetDto<VocabularyDashboardReviewsDto>.Ready(data);
        return Result<DashboardReviewsResponse>.Success(new(context, period, widget));
    }
}
