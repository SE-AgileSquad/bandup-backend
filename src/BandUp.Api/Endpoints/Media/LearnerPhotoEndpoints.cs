using BandUp.Api.Errors;
using BandUp.Application.Abstractions;
using BandUp.Application.Features.Media.Admin;
using BandUp.Application.Features.Media.Learner;

namespace BandUp.Api.Endpoints.Media;

internal sealed class PrivateLearnerPhotoResponse;

internal static class LearnerPhotoEndpoints
{
    internal static void MapLearnerPhoto(this IEndpointRouteBuilder endpoints, string path, PhotoOwner owner, string name)
    {
        Delegate get = owner switch
        {
            PhotoOwner.Passage => (Guid passageId, IDispatcher dispatcher, HttpContext http) => GetAsync(owner, passageId, dispatcher, http),
            PhotoOwner.Lesson => (Guid lessonId, IDispatcher dispatcher, HttpContext http) => GetAsync(owner, lessonId, dispatcher, http),
            PhotoOwner.WritingPrompt => (Guid promptId, IDispatcher dispatcher, HttpContext http) => GetAsync(owner, promptId, dispatcher, http),
            _ => throw new ArgumentOutOfRangeException(nameof(owner)),
        };
        endpoints.MapGet(path, get).RequireAuthorization().WithMetadata(new PrivateLearnerPhotoResponse())
            .WithName(name).WithSummary("Read the photo of available Published content.")
            .Produces(200, contentType: "image/jpeg").Produces(200, contentType: "image/png").Produces(200, contentType: "image/webp")
            .ProducesProblem(401).ProducesProblem(404).ProducesProblem(502);
    }

    private static async Task<IResult> GetAsync(PhotoOwner owner, Guid id, IDispatcher dispatcher, HttpContext http)
    {
        var result = await dispatcher.QueryAsync<GetLearnerPhotoQuery, PhotoDownload>(new(owner, id), http.RequestAborted);
        return result.IsSuccess ? TypedResults.File(result.Value.Bytes, result.Value.ContentType) : result.ToProblem(http);
    }
}
