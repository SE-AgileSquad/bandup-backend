using BandUp.Api.Errors;
using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Dashboard.User;
using BandUp.Application.Features.Dashboard.User.GetDashboardSummary;
using BandUp.Application.Features.Exams.CloseDueAttempts;
using Microsoft.AspNetCore.Mvc;

namespace BandUp.Api.Endpoints.Dashboard;

public sealed class DashboardEndpoints : IEndpointGroup
{
    public string Prefix => "dashboard";
    public bool RequiresDiagnostics => false;

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/summary", SummaryAsync)
            .WithName("Dashboard_GetSummary")
            .WithSummary("Read the signed-in learner's overview and next actions.")
            .WithDescription("Uses the existing cookie session. Optional IANA timeZone defaults to UTC. Responses are not cached.")
            .RequireAuthorization()
            .Produces<DashboardSummaryDto>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status500InternalServerError);
    }

    private static async Task<IResult> SummaryAsync(
        [FromQuery] string? timeZone,
        IDispatcher dispatcher,
        TimeProvider clock,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        string? unknown = http.Request.Query.Keys.FirstOrDefault(
            key => !string.Equals(key, "timeZone", StringComparison.OrdinalIgnoreCase));
        if (unknown is not null)
        {
            return Invalid(unknown, "Only the optional timeZone parameter is supported.", http);
        }
        if (http.Request.Query.TryGetValue("timeZone", out var zones))
        {
            if (zones.Count != 1)
            {
                return Invalid("timeZone", "Send one IANA timezone value.", http);
            }
            // Preserve an explicitly empty value instead of treating it as an omitted parameter.
            timeZone = zones[0] ?? string.Empty;
        }
        Result<DashboardCalendar> calendar = DashboardCalendar.Create(timeZone, clock.GetUtcNow());
        if (calendar.IsFailure)
        {
            return calendar.ToProblem(http);
        }

        Result<int> closing = await dispatcher.SendAsync<CloseDueAttemptsCommand, int>(
            new(), cancellationToken);
        if (closing.IsFailure)
        {
            return closing.ToProblem(http);
        }

        Result<DashboardSummaryDto> result = await dispatcher.QueryAsync<GetDashboardSummaryQuery, DashboardSummaryDto>(
            new(calendar.Value), cancellationToken);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : result.ToProblem(http);
    }

    private static IResult Invalid(string key, string message, HttpContext http) =>
        Error.Validation(new Dictionary<string, string[]>(StringComparer.Ordinal) { [key] = [message] }).ToProblem(http);
}
