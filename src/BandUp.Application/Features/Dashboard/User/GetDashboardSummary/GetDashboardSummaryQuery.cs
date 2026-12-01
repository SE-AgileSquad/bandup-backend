using BandUp.Application.Abstractions;

namespace BandUp.Application.Features.Dashboard.User.GetDashboardSummary;

public sealed record GetDashboardSummaryQuery(DashboardCalendar Calendar) : IQuery<DashboardSummaryDto>;
