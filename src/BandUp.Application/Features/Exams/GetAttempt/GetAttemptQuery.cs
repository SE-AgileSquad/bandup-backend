using BandUp.Application.Abstractions;

namespace BandUp.Application.Features.Exams.GetAttempt;

public sealed record GetAttemptQuery(Guid AttemptId, bool IncludePassage = false) : IQuery<AttemptStateDto>;
