using BandUp.Application.Features.Media.Admin;
using BandUp.Api.Errors;
using BandUp.Api.Endpoints.Dashboard;
using BandUp.Application.Abstractions;
using BandUp.Application.Features.Listening;
using BandUp.Application.Features.Listening.Admin;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Http.Features;
namespace BandUp.Api.Endpoints.Admin;

internal sealed class ListeningAudioUploadMetadata;
public sealed class AdminListeningEndpoints : IEndpointGroup
{
    public string Prefix => "admin/listening/recordings";
    public bool RequiresDiagnostics => false;
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var admin = AdminContentHttp.RequireAdmin(endpoints).WithMetadata(new PrivateLearnerResponse());
        admin.MapGet("", (int? page, int? pageSize, string? search, string? status, int? part, IDispatcher dispatcher, HttpContext http) =>
            AdminContentHttp.ReadAsync<ListAdminListeningQuery, BandUp.Application.Common.PagedResult<AdminListeningSummary>>(new(page ?? 1, pageSize ?? 20, search, status, part), dispatcher, http))
            .WithName("Admin_Listening_Get_Collection_").Produces<BandUp.Application.Common.PagedResult<AdminListeningSummary>>().ProducesProblem(400).ProducesProblem(404).ProducesProblem(409).ProducesProblem(502);
        admin.MapPost("", (ListeningDetailsInput input, IDispatcher dispatcher, HttpContext http) =>
            AdminContentHttp.CreatedAsync(new CreateListeningRecordingCommand(input), "/api/admin/listening/recordings", dispatcher, http))
            .WithName("Admin_Listening_Post_Collection_").Produces<AdminContentHttp.CreatedResource>(201).ProducesProblem(400).ProducesProblem(404).ProducesProblem(409).ProducesProblem(502);
        var version = admin.MapGroup("/{versionId:guid}");
        version.MapGet("", (Guid versionId, IDispatcher dispatcher, HttpContext http) => AdminContentHttp.ReadAsync<GetAdminListeningQuery, AdminListeningDetails>(new(versionId), dispatcher, http))
            .WithName("Admin_Listening_Get_Version_").Produces<AdminListeningDetails>().ProducesProblem(400).ProducesProblem(404).ProducesProblem(409).ProducesProblem(502);
        version.MapPut("", (Guid versionId, ListeningDetailsInput input, IDispatcher dispatcher, HttpContext http) => AdminContentHttp.ChangeAsync(new EditListeningRecordingCommand(versionId, input), dispatcher, http))
            .WithName("Admin_Listening_Put_Version_").Produces(204).ProducesProblem(400).ProducesProblem(404).ProducesProblem(409).ProducesProblem(502);
        version.MapDelete("", (Guid versionId, [FromBody] EmptyRequest input, IDispatcher dispatcher, HttpContext http) => Change(versionId, ListeningRecordingAction.Delete, dispatcher, http))
            .WithName("Admin_Listening_Delete_Version_").Produces(204).ProducesProblem(400).ProducesProblem(404).ProducesProblem(409).ProducesProblem(502);
        version.MapGet("/readiness", async (Guid versionId, IDispatcher dispatcher, HttpContext http) =>
        {
            var result = await dispatcher.QueryAsync<GetAdminListeningQuery, AdminListeningDetails>(new(versionId), http.RequestAborted);
            return result.IsSuccess ? Results.Ok(result.Value.Readiness) : result.ToProblem(http);
        })
            .WithName("Admin_Listening_Get_Version_readiness").Produces<ListeningReadiness>().ProducesProblem(400).ProducesProblem(404).ProducesProblem(409).ProducesProblem(502);
        version.MapPost("/publish", (Guid versionId, EmptyRequest input, IDispatcher dispatcher, HttpContext http) => Change(versionId, ListeningRecordingAction.Publish, dispatcher, http))
            .WithName("Admin_Listening_Post_Version_publish").Produces(204).ProducesProblem(400).ProducesProblem(404).ProducesProblem(409).ProducesProblem(502);
        version.MapPost("/archive", (Guid versionId, EmptyRequest input, IDispatcher dispatcher, HttpContext http) => Change(versionId, ListeningRecordingAction.Archive, dispatcher, http))
            .WithName("Admin_Listening_Post_Version_archive").Produces(204).ProducesProblem(400).ProducesProblem(404).ProducesProblem(409).ProducesProblem(502);
        version.MapPost("/revisions", (Guid versionId, EmptyRequest input, IDispatcher dispatcher, HttpContext http) =>
            AdminContentHttp.CreatedAsync(new ChangeListeningRecordingCommand(versionId, ListeningRecordingAction.Revise), "/api/admin/listening/recordings", dispatcher, http))
            .WithName("Admin_Listening_Post_Version_revisions").Produces<AdminContentHttp.CreatedResource>(201).ProducesProblem(400).ProducesProblem(404).ProducesProblem(409).ProducesProblem(502);
        version.MapPut("/review-confirmation", (Guid versionId, ConfirmationRequest input, IDispatcher dispatcher, HttpContext http) => Change(versionId, input.Confirmed ? ListeningRecordingAction.ConfirmReview : ListeningRecordingAction.RevokeReview, dispatcher, http))
            .WithName("Admin_Listening_Put_Version_review_confirmation").Produces(204).ProducesProblem(400).ProducesProblem(404).ProducesProblem(409).ProducesProblem(502);
        version.MapPut("/transcript", (Guid versionId, TranscriptRequest input, IDispatcher dispatcher, HttpContext http) => AdminContentHttp.ChangeAsync(new SetListeningTranscriptCommand(versionId, input.Segments), dispatcher, http))
            .WithName("Admin_Listening_Put_Version_transcript").Produces(204).ProducesProblem(400).ProducesProblem(404).ProducesProblem(409).ProducesProblem(502);
        version.MapPost("/questions", async (Guid versionId, ListeningQuestionInput input, IDispatcher dispatcher, HttpContext http) =>
        {
            var result = await dispatcher.SendAsync<UpsertListeningQuestionCommand, Guid>(new(versionId, null, input), http.RequestAborted);
            return result.IsSuccess ? Results.Created($"/api/admin/listening/recordings/{versionId}/questions/{result.Value}", new { answerSlotId = result.Value }) : result.ToProblem(http);
        })
            .WithName("Admin_Listening_Post_Version_questions").Produces<CreatedSlot>(201).ProducesProblem(400).ProducesProblem(404).ProducesProblem(409).ProducesProblem(502);
        version.MapGet("/questions/{answerSlotId:guid}", async (Guid versionId, Guid answerSlotId, IDispatcher dispatcher, HttpContext http) =>
        {
            var result = await dispatcher.QueryAsync<GetAdminListeningQuery, AdminListeningDetails>(new(versionId), http.RequestAborted);
            if (result.IsFailure)
            {
                return result.ToProblem(http);
            }

            var question = result.Value.Questions.SingleOrDefault(q => q.AnswerSlotId == answerSlotId);
            return question is null ? BandUp.Application.Common.Error.NotFound("Question not found.").ToProblem(http) : Results.Ok(question);
        })
            .WithName("Admin_Listening_Get_Version_questions_answerSlotId_guid").Produces<ListeningQuestionDefinition>().ProducesProblem(400).ProducesProblem(404).ProducesProblem(409).ProducesProblem(502);
        version.MapPut("/questions/{answerSlotId:guid}", async (Guid versionId, Guid answerSlotId, ListeningQuestionInput input, IDispatcher dispatcher, HttpContext http) =>
        {
            var result = await dispatcher.SendAsync<UpsertListeningQuestionCommand, Guid>(new(versionId, answerSlotId, input), http.RequestAborted);
            return result.IsSuccess ? Results.NoContent() : result.ToProblem(http);
        })
            .WithName("Admin_Listening_Put_Version_questions_answerSlotId_guid").Produces(204).ProducesProblem(400).ProducesProblem(404).ProducesProblem(409).ProducesProblem(502);
        version.MapDelete("/questions/{answerSlotId:guid}", (Guid versionId, Guid answerSlotId, [FromBody] EmptyRequest input, IDispatcher dispatcher, HttpContext http) => AdminContentHttp.ChangeAsync(new DeleteListeningQuestionCommand(versionId, answerSlotId), dispatcher, http))
            .WithName("Admin_Listening_Delete_Version_questions_answerSlotId_guid").Produces(204).ProducesProblem(400).ProducesProblem(404).ProducesProblem(409).ProducesProblem(502);
        version.MapPut("/questions/{answerSlotId:guid}/verification", (Guid versionId, Guid answerSlotId, VerificationRequest input, IDispatcher dispatcher, HttpContext http) => AdminContentHttp.ChangeAsync(new VerifyListeningQuestionCommand(versionId, answerSlotId, input.IsVerified), dispatcher, http))
            .WithName("Admin_Listening_Put_Version_questions_answerSlotId_guid_verification").Produces(204).ProducesProblem(400).ProducesProblem(404).ProducesProblem(409).ProducesProblem(502);
        version.MapPost("/photo", async (Guid versionId, IFormFile file, IDispatcher dispatcher, HttpContext http) =>
        {
            if (file.Length is <= 0 or > ImageFileInfo.MaxFileBytes)
            {
                return Results.Problem(statusCode: 400, detail: "Upload a photo up to 5 MB.");
            }

            using var buffer = new MemoryStream(); await file.CopyToAsync(buffer, http.RequestAborted);
            var result = await dispatcher.SendAsync<UploadContentPhotoCommand, PhotoDetails>(new(PhotoOwner.Listening, versionId, buffer.ToArray()), http.RequestAborted);
            return result.IsSuccess ? Results.Ok(result.Value) : result.ToProblem(http);
        }).DisableAntiforgery().WithMetadata(new PhotoUploadMetadata())
            .WithName("Admin_Listening_Post_Version_photo").Produces<PhotoDetails>().ProducesProblem(400).ProducesProblem(404).ProducesProblem(409).ProducesProblem(502);
        version.MapDelete("/photo", (Guid versionId, [FromBody] EmptyRequest input, IDispatcher dispatcher, HttpContext http) => AdminContentHttp.ChangeAsync(new DeleteContentPhotoCommand(PhotoOwner.Listening, versionId), dispatcher, http))
            .WithName("Admin_Listening_Delete_Version_photo").Produces(204).ProducesProblem(400).ProducesProblem(404).ProducesProblem(409).ProducesProblem(502);
        version.MapGet("/photo", async (Guid versionId, IDispatcher dispatcher, HttpContext http) =>
        {
            var result = await dispatcher.QueryAsync<GetContentPhotoQuery, PhotoDownload>(new(PhotoOwner.Listening, versionId), http.RequestAborted);
            http.Response.Headers.XContentTypeOptions = "nosniff";
            return result.IsSuccess ? Results.File(result.Value.Bytes, result.Value.ContentType) : result.ToProblem(http);
        })
            .WithName("Admin_Listening_Get_Version_photo").Produces(200, contentType: "image/png").ProducesProblem(400).ProducesProblem(404).ProducesProblem(409).ProducesProblem(502);
        version.MapPost("/audio", UploadAudio).DisableAntiforgery().WithMetadata(new ListeningAudioUploadMetadata())
            .WithName("Admin_Listening_Post_Version_audio").Produces<ListeningAudioMetadata>().ProducesProblem(400).ProducesProblem(404).ProducesProblem(409).ProducesProblem(502);
        version.MapGet("/audio/metadata", (Guid versionId, IDispatcher dispatcher, HttpContext http) => AdminContentHttp.ReadAsync<GetAdminListeningAudioQuery, ListeningAudioMetadata>(new(versionId), dispatcher, http))
            .WithName("Admin_Listening_Get_Version_audio_metadata").Produces<ListeningAudioMetadata>().ProducesProblem(400).ProducesProblem(404).ProducesProblem(409).ProducesProblem(502);
        version.MapPost("/audio/{audioAssetId:guid}/retry", async (Guid versionId, Guid audioAssetId, EmptyRequest input, IDispatcher dispatcher, HttpContext http) =>
        {
            var result = await dispatcher.SendAsync<RetryListeningAudioCommand, ListeningAudioMetadata>(new(versionId, audioAssetId), http.RequestAborted);
            return result.IsSuccess ? Results.Ok(result.Value) : result.ToProblem(http);
        })
            .WithName("Admin_Listening_Post_Version_audio_audioAssetId_guid_retry").Produces<ListeningAudioMetadata>().ProducesProblem(400).ProducesProblem(404).ProducesProblem(409).ProducesProblem(502);
        version.MapDelete("/audio", (Guid versionId, [FromBody] EmptyRequest input, IDispatcher dispatcher, HttpContext http) => Change(versionId, ListeningRecordingAction.DeleteAudio, dispatcher, http))
            .WithName("Admin_Listening_Delete_Version_audio").Produces(204).ProducesProblem(400).ProducesProblem(404).ProducesProblem(409).ProducesProblem(502);
        version.MapGet("/audio", async (Guid versionId, IDispatcher dispatcher, IListeningAudioReader reader, HttpContext http) =>
        {
            var result = await dispatcher.QueryAsync<GetAdminListeningAudioQuery, ListeningAudioMetadata>(new(versionId), http.RequestAborted);
            if (result.IsFailure)
            {
                return result.ToProblem(http);
            }

            var a = result.Value;
            if (a.Status != ListeningAudioStatus.Ready)
            {
                return BandUp.Application.Common.Error.Conflict("Audio is not Ready.").ToProblem(http);
            }

            try
            {
                var stream = await reader.OpenReadAsync(a.AudioAssetId, 0, a.SizeBytes, http.RequestAborted);
                http.Response.Headers.XContentTypeOptions = "nosniff";
                return Results.Stream(stream, a.ContentType, enableRangeProcessing: true);
            }
            catch (IOException) { return new BandUp.Application.Common.Error("LISTENING_AUDIO_UNAVAILABLE", "Audio could not be loaded.", BandUp.Application.Common.ErrorType.Unavailable).ToProblem(http); }
        })
            .WithName("Admin_Listening_Get_Version_audio").Produces(200, contentType: "audio/mpeg").Produces(206).Produces(416).ProducesProblem(400).ProducesProblem(404).ProducesProblem(409).ProducesProblem(502);
    }
    private static async Task<IResult> Change(Guid id, ListeningRecordingAction action, IDispatcher dispatcher, HttpContext http)
    {
        var result = await dispatcher.SendAsync<ChangeListeningRecordingCommand, Guid>(new(id, action), http.RequestAborted);
        return result.IsSuccess ? Results.NoContent() : result.ToProblem(http);
    }
    private static async Task<IResult> UploadAudio(Guid versionId, IFormFile file, IDispatcher dispatcher, HttpContext http)
    {
        if (file.Length is <= 0 or > BandUp.Domain.Listening.ListeningAttempt.MaxAudioSizeBytes)
        {
            return BandUp.Application.Common.Error.Validation(new Dictionary<string, string[]> { ["file"] = ["Upload an audio file up to 30,000,000 bytes."] }).ToProblem(http);
        }

        using var buffer = new MemoryStream();
        await using var source = file.OpenReadStream();
        byte[] chunk = new byte[65536]; int read;
        while ((read = await source.ReadAsync(chunk, http.RequestAborted)) > 0)
        {
            if (buffer.Length + read > BandUp.Domain.Listening.ListeningAttempt.MaxAudioSizeBytes)
            {
                return Results.Problem(statusCode: 413, detail: "The audio file exceeds 30,000,000 bytes.");
            }

            buffer.Write(chunk, 0, read);
        }
        var result = await dispatcher.SendAsync<UploadListeningAudioCommand, ListeningAudioMetadata>(new(versionId, buffer.ToArray()), http.RequestAborted);
        return result.IsSuccess ? Results.Ok(result.Value) : result.ToProblem(http);
    }
    public sealed record CreatedSlot(Guid AnswerSlotId);
    public sealed record EmptyRequest;
    public sealed record ConfirmationRequest(bool Confirmed);
    public sealed record VerificationRequest(bool IsVerified);
    public sealed record TranscriptRequest(IReadOnlyList<ListeningTranscriptInput> Segments);
}
