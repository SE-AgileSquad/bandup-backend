using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Exams;
using BandUp.Application.Features.Exams.GetAttemptResult;
using BandUp.Application.Features.Identity;
using BandUp.Domain.Content;

namespace BandUp.Application.Features.Dashboard.User;

public sealed record GetDashboardReadingTrendQuery(DashboardCalendar Calendar) : IQuery<DashboardReadingTrendResponse>;
public sealed record GetDashboardReadingAccuracyQuery(DashboardCalendar Calendar) : IQuery<DashboardReadingAccuracyResponse>;
public sealed record GetDashboardLatestReadingQuery(DashboardCalendar Calendar) : IQuery<DashboardLatestReadingResponse>;

internal sealed class ReadDashboardReadingHandler(
    ICurrentUser currentUser,
    IUserRepository users,
    IExamDashboardQueries exams,
    IDispatcher dispatcher) :
    IQueryHandler<GetDashboardReadingTrendQuery, DashboardReadingTrendResponse>,
    IQueryHandler<GetDashboardReadingAccuracyQuery, DashboardReadingAccuracyResponse>,
    IQueryHandler<GetDashboardLatestReadingQuery, DashboardLatestReadingResponse>
{
    public async Task<Result<DashboardReadingTrendResponse>> HandleAsync(
        GetDashboardReadingTrendQuery query, CancellationToken ct)
    {
        if (await OwnerAsync(ct) is not { } owner)
        {
            return Unauthorized<DashboardReadingTrendResponse>();
        }
        DashboardCalendar calendar = query.Calendar;
        DateTimeOffset cutoff = calendar.Context.GeneratedAt;
        ExamDashboardWeek[] weeks = [.. Enumerable.Range(0, DashboardMetricRules.TrendWeeks).Select(index =>
        {
            DateOnly start = calendar.TrendPeriod.StartDate.AddDays(index * 7);
            var bounds = calendar.UtcBounds(new(start, start.AddDays(7)));
            return new ExamDashboardWeek(start, bounds.StartInclusive, bounds.EndExclusive);
        })];
        ExamDashboardTrendDto source = await exams.GetTrendAsync(owner, weeks, cutoff, ct);
        if (source.Latest is not { } latest)
        {
            return Result<DashboardReadingTrendResponse>.Success(new(calendar.Context, calendar.TrendPeriod,
                DashboardWidgetDto<DashboardReadingTrendDto>.Empty()));
        }
        var byWeek = source.Weeks.ToDictionary(row => row.WeekStart);
        if (byWeek.Count != weeks.Length || weeks.Any(week => !byWeek.ContainsKey(week.WeekStart)))
        {
            throw new InvalidOperationException("The weekly Reading projection is incomplete.");
        }
        DashboardReadingBandPointDto[] points = [.. weeks.Select(week =>
        {
            ExamDashboardWeeklyBandDto row = byWeek[week.WeekStart];
            if ((row.AttemptId is null) != (row.EstimatedBand is null))
            {
                throw new InvalidOperationException("A Reading band point has incomplete result metadata.");
            }
            return new DashboardReadingBandPointDto(week.WeekStart, row.EstimatedBand, row.AttemptId);
        })];
        return Result<DashboardReadingTrendResponse>.Success(new(calendar.Context, calendar.TrendPeriod,
            DashboardWidgetDto<DashboardReadingTrendDto>.Ready(
                new(latest.AttemptId, latest.SubmittedAt, latest.EstimatedBand, points))));
    }

    public async Task<Result<DashboardReadingAccuracyResponse>> HandleAsync(
        GetDashboardReadingAccuracyQuery query, CancellationToken ct)
    {
        if (await OwnerAsync(ct) is not { } owner)
        {
            return Unauthorized<DashboardReadingAccuracyResponse>();
        }
        DashboardCalendar calendar = query.Calendar;
        var bounds = calendar.UtcBounds(calendar.AccuracyPeriod);
        ExamDashboardAccuracyDto counts = await exams.GetAccuracyAsync(
            owner, bounds.StartInclusive, bounds.EndExclusive, calendar.Context.GeneratedAt, ct);
        if (counts.ByQuestionType.Sum(row => row.CorrectAnswers) != counts.CorrectAnswers ||
            counts.ByQuestionType.Sum(row => row.TotalQuestions) != counts.TotalQuestions)
        {
            throw new InvalidOperationException("Reading question counts disagree with the stored result totals.");
        }
        decimal? overall = DashboardMetricRules.AccuracyPercent(counts.CorrectAnswers, counts.TotalQuestions);
        if (overall is null)
        {
            return Result<DashboardReadingAccuracyResponse>.Success(new(calendar.Context, calendar.AccuracyPeriod,
                DashboardWidgetDto<DashboardReadingAccuracyDto>.Empty()));
        }
        QuestionType[] supported = [.. Enum.GetValues<QuestionType>().Where(type =>
            type is QuestionType.TrueFalseNotGiven or QuestionType.SentenceCompletion
            || counts.ByQuestionType.Any(row => row.QuestionType == type && row.TotalQuestions > 0))];
        DashboardQuestionTypeAccuracyDto[] types = [.. supported.Select(type =>
        {
            ExamDashboardTypeCountsDto? row = counts.ByQuestionType.SingleOrDefault(row => row.QuestionType == type);
            long correct = row?.CorrectAnswers ?? 0;
            long total = row?.TotalQuestions ?? 0;
            return new DashboardQuestionTypeAccuracyDto(type, correct, total,
                DashboardMetricRules.AccuracyPercent(correct, total));
        })];
        return Result<DashboardReadingAccuracyResponse>.Success(new(calendar.Context, calendar.AccuracyPeriod,
            DashboardWidgetDto<DashboardReadingAccuracyDto>.Ready(
                new(counts.CorrectAnswers, counts.TotalQuestions, overall.Value, types))));
    }

    public async Task<Result<DashboardLatestReadingResponse>> HandleAsync(
        GetDashboardLatestReadingQuery query, CancellationToken ct)
    {
        if (await OwnerAsync(ct) is not { } owner)
        {
            return Unauthorized<DashboardLatestReadingResponse>();
        }
        DashboardContextDto context = query.Calendar.Context;
        Guid? id = await exams.FindLatestSubmittedIdAsync(owner, context.GeneratedAt, ct);
        if (id is null)
        {
            return Result<DashboardLatestReadingResponse>.Success(new(context,
                DashboardWidgetDto<DashboardLatestReadingDto>.Empty()));
        }
        Result<AttemptResultDto> result = await dispatcher.QueryAsync<GetAttemptResultQuery, AttemptResultDto>(new(id.Value), ct);
        if (result.IsFailure)
        {
            return Result<DashboardLatestReadingResponse>.Failure(result.Error!);
        }
        AttemptResultDto source = result.Value;
        QuestionResultDto[] mistakes = [.. source.Questions.Where(question => !question.IsCorrect)
            .OrderBy(question => question.SortOrder).ThenBy(question => question.QuestionId)
            .Take(DashboardMetricRules.MistakePreviewLimit)];
        return Result<DashboardLatestReadingResponse>.Success(new(context,
            DashboardWidgetDto<DashboardLatestReadingDto>.Ready(new(source.AttemptId, source.PassageId,
                source.PassageTitle, source.SubmittedAt, source.RawScore, source.TotalQuestions, source.ApproxBand, mistakes)
            {
                HeadingLayout = mistakes.Any(question => question.Type == QuestionType.MatchingHeadings) ? source.HeadingLayout : null,
            })));
    }

    private async Task<Guid?> OwnerAsync(CancellationToken ct) =>
        currentUser.IsAuthenticated && currentUser.UserId is { } owner && owner != Guid.Empty &&
        await users.IsActiveAsync(owner, ct) ? owner : null;

    private static Result<T> Unauthorized<T>() =>
        Result<T>.Failure(Error.Unauthorized("Sign in to access this resource."));
}
