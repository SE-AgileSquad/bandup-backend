using BandUp.Application.Abstractions;
using BandUp.Domain.Identity;

namespace BandUp.Application.Features.Identity.Registration;

internal static class RegistrationEmail
{
    internal static void Enqueue(IPostCommitEmailQueue queue, PendingRegistration pending, string code) =>
        queue.Enqueue(new EmailMessage(pending.Email, "Verify your BandUp registration",
            $"Your registration code is {code}.\n\nThis code expires at {pending.CodeExpiresAt:O}.\n" +
            "Never share this code. If you did not request this registration, ignore this email."), pending.CodeExpiresAt);
}
