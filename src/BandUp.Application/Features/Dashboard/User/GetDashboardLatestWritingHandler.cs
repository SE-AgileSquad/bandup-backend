using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Identity;
using BandUp.Application.Features.Writing;

namespace BandUp.Application.Features.Dashboard.User;

public sealed record GetDashboardLatestWritingQuery(DashboardCalendar Calendar) : IQuery<DashboardLatestWritingResponse>;

internal sealed class GetDashboardLatestWritingHandler(
    ICurrentUser currentUser, IUserRepository users, IWritingSubmissionQueries writing)
    : IQueryHandler<GetDashboardLatestWritingQuery, DashboardLatestWritingResponse>
{
    public async Task<Result<DashboardLatestWritingResponse>> HandleAsync(
        GetDashboardLatestWritingQuery query, CancellationToken ct)
    {
        if (!currentUser.IsAuthenticated || currentUser.UserId is not { } owner || owner == Guid.Empty
            || !await users.IsActiveAsync(owner, ct))
        {
            return Result<DashboardLatestWritingResponse>.Failure(Error.Unauthorized("Sign in to access this resource."));
        }

        DashboardContextDto context = query.Calendar.Context;
        WritingDashboardSnapshot? snapshot = await writing.FindDashboardSnapshotAsync(owner, context.GeneratedAt, ct);
        if (snapshot is null)
        {
            return Result<DashboardLatestWritingResponse>.Success(new(context,
                DashboardWidgetDto<DashboardLatestWritingDto>.Empty()));
        }

        WritingDashboardSubmission latest = snapshot.LatestSubmission;
        var submission = new DashboardWritingSubmissionDto(
            latest.Id, latest.PromptId, latest.Title, latest.Status, latest.SubmittedAt, latest.CompletedAt);
        DashboardWritingFeedbackPreviewDto? feedback = snapshot.LatestSuccessfulFeedback is { } scores
            ? new(scores.SubmissionId, scores.PromptId, scores.Title, scores.CompletedAt, scores.Overall,
                new(scores.Tr, scores.Cc, scores.Lr, scores.Gra))
            : null;
        return Result<DashboardLatestWritingResponse>.Success(new(context,
            DashboardWidgetDto<DashboardLatestWritingDto>.Ready(new(submission, feedback))));
    }
}
