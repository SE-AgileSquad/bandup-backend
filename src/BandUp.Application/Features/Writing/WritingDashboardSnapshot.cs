using BandUp.Domain.Writing;

namespace BandUp.Application.Features.Writing;

public sealed record WritingDashboardSubmission(
    Guid Id, Guid PromptId, string Title, WritingEvaluationStatus Status,
    DateTimeOffset SubmittedAt, DateTimeOffset? CompletedAt);

public sealed record WritingDashboardScores(
    Guid SubmissionId, Guid PromptId, string Title, DateTimeOffset CompletedAt,
    decimal Overall, decimal Tr, decimal Cc, decimal Lr, decimal Gra);

public sealed record WritingDashboardSnapshot(
    WritingDashboardSubmission LatestSubmission, WritingDashboardScores? LatestSuccessfulFeedback);
