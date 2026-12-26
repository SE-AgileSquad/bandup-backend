using BandUp.Application.Common;

namespace BandUp.Application.Features.Listening;

internal static class ListeningErrors
{
    internal static Error Unauthorized() => Error.Unauthorized("Sign in to access Listening.");

    internal static Error ContentUnavailable() => new(
        "LISTENING_CONTENT_UNAVAILABLE", "Listening content is temporarily unavailable.", ErrorType.Unavailable);

    internal static Error RecordingNotFound() => Error.NotFound("The recording does not exist or is not available.");

    internal static Error AttemptsUnavailable() => new(
        "LISTENING_ATTEMPTS_UNAVAILABLE", "Listening attempts are temporarily unavailable.", ErrorType.Unavailable);

    internal static Error AudioUnavailable() => new(
        "LISTENING_AUDIO_UNAVAILABLE", "The Listening audio could not be loaded. Try again.", ErrorType.Unavailable);

    internal static Error AttemptNotFound() => new(
        "LISTENING_ATTEMPT_NOT_FOUND", "The Listening attempt does not exist.", ErrorType.NotFound);

    internal static Error RecordingUnavailable() => new(
        "LISTENING_RECORDING_UNAVAILABLE", "This recording version is no longer available to start.", ErrorType.Conflict);

    internal static Error AttemptClosed() => new(
        "LISTENING_ATTEMPT_CLOSED", "The Listening attempt has already been submitted.", ErrorType.Conflict);

    internal static Error AttemptNotStarted() => new(
        "LISTENING_ATTEMPT_NOT_STARTED", "Start the Listening attempt to perform this action.", ErrorType.Conflict);

    internal static Error AttemptNotSubmitted() => new(
        "LISTENING_ATTEMPT_NOT_SUBMITTED", "Submit the Listening attempt before accessing its result or review.", ErrorType.Conflict);

    internal static Error AttemptExpired() => new(
        "LISTENING_ATTEMPT_EXPIRED", "The Listening attempt deadline has passed.", ErrorType.Conflict);

    internal static Error InvalidAnswer(string field, string message) =>
        Error.Validation(new Dictionary<string, string[]> { [field] = [message] });
}
