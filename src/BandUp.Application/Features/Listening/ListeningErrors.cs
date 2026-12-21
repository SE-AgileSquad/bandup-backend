using BandUp.Application.Common;

namespace BandUp.Application.Features.Listening;

internal static class ListeningErrors
{
    internal static Error Unauthorized() => Error.Unauthorized("Sign in to access Listening.");

    internal static Error ContentUnavailable() => new(
        "LISTENING_CONTENT_UNAVAILABLE", "Listening content is temporarily unavailable.", ErrorType.Unavailable);

    internal static Error RecordingNotFound() => Error.NotFound("The recording does not exist or is not available.");
}
