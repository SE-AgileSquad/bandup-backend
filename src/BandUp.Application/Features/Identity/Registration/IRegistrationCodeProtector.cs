namespace BandUp.Application.Features.Identity.Registration;

public interface IRegistrationCodeProtector
{
    string GenerateCode();

    /// <summary>Produces a purpose-, ticket- and version-bound MAC; plaintext codes must never be persisted.</summary>
    string Protect(Guid verificationId, Guid codeVersion, string code);

    bool Verify(Guid verificationId, Guid codeVersion, string? code, string? codeMac);
}
