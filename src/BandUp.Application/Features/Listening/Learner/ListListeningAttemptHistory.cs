using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Domain.Listening;
using FluentValidation;

namespace BandUp.Application.Features.Listening.Learner;

public sealed record ListeningAttemptHistoryItemDto(
    Guid AttemptId, Guid RecordingId, Guid RecordingVersionId, string Title, int Part, int DurationMs,
    ListeningAttemptStatus Status, DateTimeOffset PreparedAt, DateTimeOffset? StartedAt, DateTimeOffset? DeadlineAt,
    DateTimeOffset? SubmittedAt, bool IsExpired, int? RawScore, int TotalQuestions, ListeningSubmissionReason? SubmissionReason,
    int AnsweredCount);

public sealed record ListListeningAttemptHistoryQuery(
    int Page = 1, int PageSize = PageRequest.DefaultPageSize, Guid? RecordingVersionId = null)
    : IQuery<PagedResult<ListeningAttemptHistoryItemDto>>;

public sealed class ListListeningAttemptHistoryValidator : AbstractValidator<ListListeningAttemptHistoryQuery>
{
    public ListListeningAttemptHistoryValidator() => RuleFor(query => query.RecordingVersionId)
        .Must(id => id != Guid.Empty).WithMessage("The recording version ID must be a non-empty UUID.")
        .OverridePropertyName("recordingVersionId");
}

public sealed class ListListeningAttemptHistoryHandler(
    ICurrentUser currentUser, TimeProvider clock, IListeningAttemptStore? attempts = null)
    : IQueryHandler<ListListeningAttemptHistoryQuery, PagedResult<ListeningAttemptHistoryItemDto>>
{
    public async Task<Result<PagedResult<ListeningAttemptHistoryItemDto>>> HandleAsync(
        ListListeningAttemptHistoryQuery query, CancellationToken cancellationToken)
    {
        if (!currentUser.IsAuthenticated || currentUser.UserId is not { } userId || userId == Guid.Empty)
        {
            return Result<PagedResult<ListeningAttemptHistoryItemDto>>.Failure(ListeningErrors.Unauthorized());
        }
        if (attempts is null)
        {
            return Result<PagedResult<ListeningAttemptHistoryItemDto>>.Failure(ListeningErrors.AttemptsUnavailable());
        }

        var page = await attempts.ListOwnedAsync(userId, new(query.Page, query.PageSize), query.RecordingVersionId,
            clock.GetUtcNow(), cancellationToken);
        return Result<PagedResult<ListeningAttemptHistoryItemDto>>.Success(page);
    }
}
