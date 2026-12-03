using BandUp.Api.Errors;
using BandUp.Api.Endpoints.Writing;
using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Dashboard.User;
using BandUp.Application.Features.Dashboard.User.GetDashboardSummary;
using BandUp.Application.Features.Exams.CloseDueAttempts;
using BandUp.Application.Features.Learning;
using Microsoft.AspNetCore.Mvc;

namespace BandUp.Api.Endpoints.Dashboard;

public sealed class DashboardEndpoints : IEndpointGroup
{
    public string Prefix => "dashboard";
    public bool RequiresDiagnostics => false;

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        Describe<DashboardSummaryDto>(endpoints.MapGet("/summary", SummaryAsync),
            "Dashboard_GetSummary", "Read the signed-in learner's overview and next actions.");
        Describe<DashboardReviewsResponse>(endpoints.MapGet("/reviews", ReviewsAsync),
            "Dashboard_GetReviews", "Read due Vocabulary cards and this week's completed reviews.");
        Describe<DashboardStudyTimeResponse>(endpoints.MapGet("/study-time", StudyTimeAsync),
            "Dashboard_GetStudyTime", "Read active study time for the learner's current week.");
        endpoints.MapPost("/study-activity", RecordStudyActivityAsync)
            .WithName("Dashboard_RecordStudyActivity")
            .WithTags("Dashboard")
            .WithSummary("Record a study activity heartbeat.")
            .WithMetadata(new PrivateLearnerResponse())
            .RequireAuthorization()
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status409Conflict);
        Describe<DashboardReadingTrendResponse>(endpoints.MapGet("/reading-trend", TrendAsync),
            "Dashboard_GetReadingTrend", "Read the latest estimated band and eight weekly Reading results.");
        Describe<DashboardReadingAccuracyResponse>(endpoints.MapGet("/reading-accuracy", AccuracyAsync),
            "Dashboard_GetReadingAccuracy", "Read question-weighted Reading accuracy over 30 learner-calendar days.");
        Describe<DashboardLatestReadingResponse>(endpoints.MapGet("/latest-reading", LatestReadingAsync),
            "Dashboard_GetLatestReading", "Read the latest submitted result with up to three mistakes.")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        Describe<DashboardLatestWritingResponse>(endpoints.MapGet("/latest-writing", LatestWritingAsync),
            "Dashboard_GetLatestWriting", "Read the latest Writing submission and latest successful scores.")
            .WithMetadata(new PrivateWritingResponse());
    }

    private static RouteHandlerBuilder Describe<T>(RouteHandlerBuilder endpoint, string name, string summary) =>
        endpoint.WithName(name).WithSummary(summary)
            .WithTags("Dashboard")
            .WithMetadata(new PrivateLearnerResponse())
            .WithDescription("Uses the existing cookie session. Optional IANA timeZone defaults to UTC. Responses are not cached.")
            .RequireAuthorization()
            .Produces<T>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

    private static Task<IResult> SummaryAsync(
        [FromQuery] string? timeZone, IDispatcher dispatcher, TimeProvider clock, HttpContext http, CancellationToken ct) =>
        ReadAsync<GetDashboardSummaryQuery, DashboardSummaryDto>(timeZone, dispatcher, clock, http,
            calendar => new(calendar), ct);

    private static Task<IResult> TrendAsync(
        [FromQuery] string? timeZone, IDispatcher dispatcher, TimeProvider clock, HttpContext http, CancellationToken ct) =>
        ReadAsync<GetDashboardReadingTrendQuery, DashboardReadingTrendResponse>(timeZone, dispatcher, clock, http,
            calendar => new(calendar), ct);

    private static Task<IResult> ReviewsAsync(
        [FromQuery] string? timeZone, IDispatcher dispatcher, TimeProvider clock, HttpContext http, CancellationToken ct) =>
        ReadAsync<GetDashboardReviewsQuery, DashboardReviewsResponse>(timeZone, dispatcher, clock, http,
            calendar => new(calendar), ct, closeDueAttempts: false);

    private static Task<IResult> StudyTimeAsync(
        [FromQuery] string? timeZone, IDispatcher dispatcher, TimeProvider clock, HttpContext http, CancellationToken ct) =>
        ReadAsync<GetDashboardStudyTimeQuery, DashboardStudyTimeResponse>(timeZone, dispatcher, clock, http,
            calendar => new(calendar), ct, closeDueAttempts: false);

    private static async Task<IResult> RecordStudyActivityAsync(
        RecordStudyActivityCommand command, IDispatcher dispatcher, HttpContext http, CancellationToken ct)
    {
        Result<bool> result = await dispatcher.SendAsync<RecordStudyActivityCommand, bool>(command, ct);
        return result.IsSuccess ? TypedResults.NoContent() : result.ToProblem(http);
    }

    private static Task<IResult> AccuracyAsync(
        [FromQuery] string? timeZone, IDispatcher dispatcher, TimeProvider clock, HttpContext http, CancellationToken ct) =>
        ReadAsync<GetDashboardReadingAccuracyQuery, DashboardReadingAccuracyResponse>(timeZone, dispatcher, clock, http,
            calendar => new(calendar), ct);

    private static Task<IResult> LatestReadingAsync(
        [FromQuery] string? timeZone, IDispatcher dispatcher, TimeProvider clock, HttpContext http, CancellationToken ct) =>
        ReadAsync<GetDashboardLatestReadingQuery, DashboardLatestReadingResponse>(timeZone, dispatcher, clock, http,
            calendar => new(calendar), ct);

    private static Task<IResult> LatestWritingAsync(
        [FromQuery] string? timeZone, IDispatcher dispatcher, TimeProvider clock, HttpContext http, CancellationToken ct) =>
        ReadAsync<GetDashboardLatestWritingQuery, DashboardLatestWritingResponse>(timeZone, dispatcher, clock, http,
            calendar => new(calendar), ct, closeDueAttempts: false);

    private static async Task<IResult> ReadAsync<TQuery, TResponse>(
        [FromQuery] string? timeZone,
        IDispatcher dispatcher,
        TimeProvider clock,
        HttpContext http,
        Func<DashboardCalendar, TQuery> query,
        CancellationToken cancellationToken,
        bool closeDueAttempts = true) where TQuery : IQuery<TResponse>
    {
        string? unknown = http.Request.Query.Keys.FirstOrDefault(
            key => !string.Equals(key, "timeZone", StringComparison.OrdinalIgnoreCase));
        if (unknown is not null)
        {
            return Invalid(unknown, "Only the optional timeZone parameter is supported.", http);
        }
        Result<string?> zone = TimeZoneQueryParameter.Read(http.Request, timeZone);
        if (zone.IsFailure)
        {
            return zone.ToProblem(http);
        }
        Result<DashboardCalendar> calendar = DashboardCalendar.Create(zone.Value, clock.GetUtcNow());
        if (calendar.IsFailure)
        {
            return calendar.ToProblem(http);
        }

        if (closeDueAttempts)
        {
            Result<int> closing = await dispatcher.SendAsync<CloseDueAttemptsCommand, int>(new(), cancellationToken);
            if (closing.IsFailure)
            {
                return closing.ToProblem(http);
            }
        }

        Result<TResponse> result = await dispatcher.QueryAsync<TQuery, TResponse>(query(calendar.Value), cancellationToken);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : result.ToProblem(http);
    }

    private static IResult Invalid(string key, string message, HttpContext http) =>
        Error.Validation(new Dictionary<string, string[]>(StringComparer.Ordinal) { [key] = [message] }).ToProblem(http);
}
