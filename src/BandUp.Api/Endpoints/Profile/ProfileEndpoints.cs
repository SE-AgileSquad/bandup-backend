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
            ? TypedResults.Ok(new ProfileDto(result.Value.Id, result.Value.DisplayName, result.Value.Email, result.Value.CreditBalance))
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

    public sealed record ProfileDto(Guid Id, string FullName, string Email, int? CreditBalance);
    public sealed record UpdateProfileRequest(string FullName);
    public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);
}
