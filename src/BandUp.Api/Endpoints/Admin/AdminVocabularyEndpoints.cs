using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Vocabulary.Admin;

namespace BandUp.Api.Endpoints.Admin;

public sealed class AdminVocabularyEndpoints : IEndpointGroup
{
    private const string ResourcePath = "/api/admin/vocabulary";
    public string Prefix => "admin/vocabulary";
    public bool RequiresDiagnostics => false;

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        RouteGroupBuilder words = AdminContentHttp.RequireAdmin(endpoints);
        words.MapGet("", (int? page, int? pageSize, string? search, bool? includeInactive,
                IDispatcher dispatcher, HttpContext http) =>
                AdminContentHttp.ReadAsync<ListAdminVocabularyQuery, PagedResult<AdminVocabularyDto>>(
                    new(new PageRequest(page ?? 1, pageSize ?? PageRequest.DefaultPageSize), search, includeInactive ?? false),
                    dispatcher, http))
            .WithName("Admin_ListVocabulary").Produces<PagedResult<AdminVocabularyDto>>();
        words.MapPost("", (VocabularyInput input, IDispatcher dispatcher, HttpContext http) =>
                AdminContentHttp.CreatedAsync(new CreateVocabularyCommand(input), ResourcePath, dispatcher, http))
            .WithName("Admin_CreateVocabulary").Produces<AdminContentHttp.CreatedResource>(201)
            .ProducesProblem(400).ProducesProblem(409);
        words.MapGet("/{vocabularyId:guid}", (Guid vocabularyId, IDispatcher dispatcher, HttpContext http) =>
                AdminContentHttp.ReadAsync<GetAdminVocabularyQuery, AdminVocabularyDto>(new(vocabularyId), dispatcher, http))
            .WithName("Admin_GetVocabulary").Produces<AdminVocabularyDto>().ProducesProblem(404);
        words.MapPut("/{vocabularyId:guid}", (Guid vocabularyId, VocabularyInput input, IDispatcher dispatcher, HttpContext http) =>
                AdminContentHttp.ChangeAsync(new EditVocabularyCommand(vocabularyId, input), dispatcher, http))
            .WithName("Admin_EditVocabulary").Produces(204).ProducesProblem(400).ProducesProblem(404).ProducesProblem(409);
        words.MapDelete("/{vocabularyId:guid}", (Guid vocabularyId, IDispatcher dispatcher, HttpContext http) =>
                AdminContentHttp.ChangeAsync(new DeleteVocabularyCommand(vocabularyId), dispatcher, http))
            .WithName("Admin_DeleteVocabulary").Produces(204).ProducesProblem(404);
    }
}
