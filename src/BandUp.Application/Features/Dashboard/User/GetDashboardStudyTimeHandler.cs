using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Identity;
using BandUp.Application.Features.Learning;

namespace BandUp.Application.Features.Dashboard.User;

public sealed record GetDashboardStudyTimeQuery(DashboardCalendar Calendar) : IQuery<DashboardStudyTimeResponse>;

public sealed record DashboardStudyTimeResponse(
    DashboardContextDto Context,
    DashboardDateRangeDto Period,
    DashboardWidgetDto<DashboardStudyTimeDto> StudyTime);

public sealed record DashboardStudyTimeDto(int TotalSeconds, IReadOnlyList<DashboardStudyDayDto> Days);

public sealed record DashboardStudyDayDto(DateOnly Date, int Seconds);

public sealed class GetDashboardStudyTimeHandler(ICurrentUser currentUser, IUserRepository users, IStudyActivityStore store)
    : IQueryHandler<GetDashboardStudyTimeQuery, DashboardStudyTimeResponse>
{
    public async Task<Result<DashboardStudyTimeResponse>> HandleAsync(
        GetDashboardStudyTimeQuery query, CancellationToken cancellationToken)
    {
        if (!currentUser.IsAuthenticated || currentUser.UserId is not { } userId || userId == Guid.Empty
            || await users.GetByIdAsync(userId, cancellationToken) is not { IsActive: true })
        {
            return Result<DashboardStudyTimeResponse>.Failure(Error.Unauthorized("Sign in to access this resource."));
        }

        DashboardCalendar calendar = query.Calendar;
        DashboardDateRangeDto week = calendar.CurrentWeek;
        DateTimeOffset weekStart = calendar.UtcDayStart(week.StartDate);
        IReadOnlyList<StudyActivitySpan> spans = await store.ReadSpansAsync(
            userId, weekStart, calendar.Context.GeneratedAt, cancellationToken);

        List<DashboardStudyDayDto> days = [];
        for (DateOnly date = week.StartDate; date < week.EndDateExclusive; date = date.AddDays(1))
        {
            DateTimeOffset start = calendar.UtcDayStart(date);
            DateTimeOffset end = calendar.UtcDayStart(date.AddDays(1));
            long ticks = spans.Sum(span =>
            {
                DateTimeOffset from = span.Start > start ? span.Start : start;
                DateTimeOffset until = span.End < end ? span.End : end;
                return Math.Max(0, (until - from).Ticks);
            });
            days.Add(new(date, (int)(ticks / TimeSpan.TicksPerSecond)));
        }

        int total = days.Sum(day => day.Seconds);
        DashboardWidgetDto<DashboardStudyTimeDto> widget = total == 0
            ? DashboardWidgetDto<DashboardStudyTimeDto>.Empty()
            : DashboardWidgetDto<DashboardStudyTimeDto>.Ready(new(total, days));
        return Result<DashboardStudyTimeResponse>.Success(new(calendar.Context, week, widget));
    }
}
