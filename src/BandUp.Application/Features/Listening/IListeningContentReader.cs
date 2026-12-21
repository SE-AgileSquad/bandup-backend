using BandUp.Application.Common;

namespace BandUp.Application.Features.Listening;

public interface IListeningContentReader
{
    Task<PagedResult<ListeningRecordingSummary>> ListPublishedAsync(
        PageRequest page, int? part, CancellationToken cancellationToken);

    Task<ListeningRecordingDefinition?> GetPublishedAsync(
        Guid versionId, CancellationToken cancellationToken);

    /// <summary>Checks publication under the recording lock within the caller's transaction.</summary>
    Task<ListeningRecordingDefinition?> GetPublishedForStartAsync(
        Guid versionId, CancellationToken cancellationToken);

    /// <summary>Reads a published or archived immutable version for an authorized attempt.</summary>
    Task<ListeningRecordingDefinition?> GetVersionAsync(
        Guid versionId, CancellationToken cancellationToken);
}
