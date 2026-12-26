using BandUp.Api.Endpoints.Dashboard;
using BandUp.Api.Errors;
using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Listening;
using BandUp.Application.Features.Listening.Learner;

namespace BandUp.Api.Endpoints.Listening;

public sealed class ListeningCatalogEndpoints : IEndpointGroup
{
    public string Prefix => "listening";
    public bool RequiresDiagnostics => false;

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var catalog = endpoints.MapGroup("/recordings").RequireAuthorization()
            .WithMetadata(new PrivateLearnerResponse());

        catalog.MapGet("/{versionId:guid}/photo", async (Guid versionId, IDispatcher dispatcher, HttpContext http) =>
        {
            var result = await dispatcher.QueryAsync<GetListeningCoverQuery, BandUp.Application.Features.Media.Admin.PhotoDownload>(new(versionId), http.RequestAborted);
            http.Response.Headers.XContentTypeOptions = "nosniff";
            return result.IsSuccess ? Results.File(result.Value.Bytes, result.Value.ContentType) : result.ToProblem(http);
        });

        catalog.MapGet("", ListAsync)
            .WithName("Listening_ListRecordings")
            .Produces<PagedResult<ListeningRecordingSummary>>()
            .ProducesProblem(400).ProducesProblem(401).ProducesProblem(502);

        catalog.MapGet("/{versionId:guid}", GetAsync)
            .WithName("Listening_GetRecording")
            .Produces<ListeningRecordingDto>()
            .ProducesProblem(401).ProducesProblem(404).ProducesProblem(502);
    }

    private static async Task<IResult> ListAsync(
        IDispatcher dispatcher, HttpContext http, CancellationToken cancellationToken,
        int page = 1, int pageSize = PageRequest.DefaultPageSize, int? part = null)
    {
        var result = await dispatcher.QueryAsync<ListListeningRecordingsQuery, PagedResult<ListeningRecordingSummary>>(
            new(page, pageSize, part), cancellationToken);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : result.ToProblem(http);
    }

    private static async Task<IResult> GetAsync(
        Guid versionId, IDispatcher dispatcher, HttpContext http, CancellationToken cancellationToken)
    {
        var result = await dispatcher.QueryAsync<GetListeningRecordingQuery, ListeningRecordingDto>(
            new(versionId), cancellationToken);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : result.ToProblem(http);
    }
}
