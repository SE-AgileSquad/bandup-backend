using System.Text.Json.Serialization;
using BandUp.Application.Features.Media.Admin;
using BandUp.Api.Endpoints.Admin;
using BandUp.Api.Auth;
using BandUp.Api.Errors;
using BandUp.Application.Abstractions;
using BandUp.Application.Features.Identity.GetMe;
using BandUp.Application.Features.Identity.Profile;

namespace BandUp.Api.Endpoints.Profile;

public sealed class ProfileEndpoints(AuthCookieService cookies) : IEndpointGroup
{
    public string Prefix => "profile";
    public bool RequiresDiagnostics => false;

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var profile = endpoints.MapGroup("").RequireAuthorization().WithMetadata(new PrivateProfileResponse());
        profile.MapPost("/photo", UploadPhotoAsync).DisableAntiforgery().WithMetadata(new PhotoUploadMetadata())
            .WithName("Profile_UploadPhoto").Produces<PhotoDetails>().ProducesProblem(400).ProducesProblem(401).ProducesProblem(413).ProducesProblem(502);
        profile.MapGet("/photo", ReadPhotoAsync).WithName("Profile_GetPhoto").Produces(200).ProducesProblem(401).ProducesProblem(404).ProducesProblem(502);
        profile.MapDelete("/photo", DeletePhotoAsync).Accepts<DeletePhotoRequest>("application/json")
            .WithName("Profile_DeletePhoto").Produces(204).ProducesProblem(400).ProducesProblem(401);
        profile.MapGet("", GetAsync).WithName("Profile_Get").Produces<ProfileDto>().ProducesProblem(401)
            .WithSummary("Read your profile and current Writing credit balance.");
        profile.MapPatch("", UpdateAsync).WithName("Profile_Update").Accepts<UpdateProfileRequest>("application/json")
            .Produces(204).ProducesProblem(400).ProducesProblem(401)
            .WithSummary("Update your full name. Email, role and credits are read-only.");
        profile.MapPost("/change-password", ChangePasswordAsync).WithName("Profile_ChangePassword")
            .Accepts<ChangePasswordRequest>("application/json").RequireRateLimiting(ProfileRateLimiting.PolicyName)
            .Produces(204).ProducesProblem(400).ProducesProblem(401).ProducesProblem(429)
            .WithSummary("Change your password using the current password and sign out.")
            .WithDescription("On success both cookies are cleared, all refresh tokens and outstanding reset/login codes are invalidated, and the current access token is revoked. Other devices' existing access tokens retain their normal expiry. Sign in again. Password policy: 10–128 characters, at least one letter and digit.");
    }

    private static async Task<IResult> GetAsync(IDispatcher dispatcher, HttpContext http, CancellationToken ct)
    {
        var result = await dispatcher.QueryAsync<GetMeQuery, MeDto>(new(), ct);
        return result.IsSuccess
            ? TypedResults.Ok(new ProfileDto(result.Value.Id, result.Value.DisplayName, result.Value.Email, result.Value.CreditBalance) { Photo = result.Value.Photo })
            : result.ToProblem(http);
    }

    private static async Task<IResult> UpdateAsync(UpdateProfileRequest input, IDispatcher dispatcher, HttpContext http, CancellationToken ct)
    {
        var result = await dispatcher.SendAsync<UpdateProfileCommand, bool>(new(input.FullName), ct);
        return result.IsSuccess ? TypedResults.NoContent() : result.ToProblem(http);
    }

    private async Task<IResult> ChangePasswordAsync(ChangePasswordRequest input, IDispatcher dispatcher, HttpContext http, CancellationToken ct)
    {
        var result = await dispatcher.SendAsync<ChangePasswordCommand, bool>(new(input.CurrentPassword, input.NewPassword), ct);
        if (result.IsFailure) { return result.ToProblem(http); }
        cookies.ClearSessionCookies(http.Response.Cookies);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> UploadPhotoAsync(IFormFile file, IDispatcher dispatcher, HttpContext http, CancellationToken ct)
    {
        if (file.Length is <= 0 or > ImageFileInfo.MaxFileBytes)
        { return BandUp.Application.Common.Error.Validation(new Dictionary<string, string[]> { ["file"] = ["Upload an image between 1 byte and 5 MB."] }).ToProblem(http); }
        using var buffer = new MemoryStream();
        await file.CopyToAsync(buffer, ct);
        var result = await dispatcher.SendAsync<UploadProfilePhotoCommand, PhotoDetails>(new(buffer.ToArray()), ct);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : result.ToProblem(http);
    }
    private static async Task<IResult> ReadPhotoAsync(IDispatcher dispatcher, HttpContext http, CancellationToken ct)
    {
        http.Response.Headers.XContentTypeOptions = "nosniff";
        var result = await dispatcher.QueryAsync<GetProfilePhotoQuery, PhotoDownload>(new(), ct);
        return result.IsSuccess ? TypedResults.File(result.Value.Bytes, result.Value.ContentType) : result.ToProblem(http);
    }
    private static async Task<IResult> DeletePhotoAsync([Microsoft.AspNetCore.Mvc.FromBody] DeletePhotoRequest _, IDispatcher dispatcher, HttpContext http, CancellationToken ct)
    {
        var result = await dispatcher.SendAsync<DeleteProfilePhotoCommand, bool>(new(), ct);
        return result.IsSuccess ? TypedResults.NoContent() : result.ToProblem(http);
    }
    public sealed record DeletePhotoRequest;
    public sealed record ProfileDto(Guid Id, string FullName, string Email, int? CreditBalance)
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public PhotoDetails? Photo { get; init; }
    }
    public sealed record UpdateProfileRequest(string FullName);
    public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);
}
