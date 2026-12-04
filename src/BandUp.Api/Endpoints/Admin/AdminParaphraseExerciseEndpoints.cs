using BandUp.Api.Endpoints.Dashboard;
using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Vocabulary.Admin;
using BandUp.Domain.Vocabulary;

namespace BandUp.Api.Endpoints.Admin;

public sealed class AdminParaphraseExerciseEndpoints : IEndpointGroup
{
    private const string ResourcePath = "/api/admin/paraphrase-exercises";

    public string Prefix => "admin/paraphrase-exercises";
    public bool RequiresDiagnostics => false;

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        RouteGroupBuilder exercises = AdminContentHttp.RequireAdmin(endpoints).WithMetadata(new PrivateLearnerResponse());
        RouteGroupBuilder exercise = exercises.MapGroup("/{id:guid}");

        exercises.MapGet("", (int? page, int? pageSize, ParaphrasePairStatus? status, IDispatcher dispatcher,
                HttpContext http) => AdminContentHttp.ReadAsync<ListParaphraseExercisesQuery, PagedResult<ParaphraseExerciseDetails>>(
                    new(new PageRequest(page ?? 1, pageSize ?? PageRequest.DefaultPageSize), status), dispatcher, http))
            .WithName("Admin_ListParaphraseExercises").Produces<PagedResult<ParaphraseExerciseDetails>>()
            .ProducesProblem(StatusCodes.Status400BadRequest);

        exercise.MapGet("", (Guid id, IDispatcher dispatcher, HttpContext http) =>
                AdminContentHttp.ReadAsync<GetParaphraseExerciseQuery, ParaphraseExerciseDetails>(new(id), dispatcher, http))
            .WithName("Admin_GetParaphraseExercise").Produces<ParaphraseExerciseDetails>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        exercises.MapPost("", (ParaphraseExerciseInput input, IDispatcher dispatcher, HttpContext http) =>
                AdminContentHttp.CreatedAsync(new CreateParaphraseExerciseCommand(input), ResourcePath, dispatcher, http))
            .WithName("Admin_CreateParaphraseExercise")
            .Produces<AdminContentHttp.CreatedResource>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest);

        exercise.MapPut("", (Guid id, ParaphraseExerciseInput input, IDispatcher dispatcher, HttpContext http) =>
                AdminContentHttp.ChangeAsync(new EditParaphraseExerciseCommand(id, input), dispatcher, http))
            .WithName("Admin_EditParaphraseExercise").Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        exercise.MapPost("/approve", (Guid id, ApproveExerciseInput input, IDispatcher dispatcher, HttpContext http) =>
                AdminContentHttp.ChangeAsync(new ApproveParaphraseExerciseCommand(id, input.ReviewConfirmed), dispatcher, http))
            .WithName("Admin_ApproveParaphraseExercise").Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);

        exercise.MapPost("/withdraw", (Guid id, IDispatcher dispatcher, HttpContext http) =>
                AdminContentHttp.ChangeAsync(new WithdrawParaphraseExerciseCommand(id), dispatcher, http))
            .WithName("Admin_WithdrawParaphraseExercise").Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
    }

    public sealed record ApproveExerciseInput(bool ReviewConfirmed);
}
