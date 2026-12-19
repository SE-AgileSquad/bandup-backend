namespace BandUp.Contracts.Messages;

/// <summary>Signals that a source should be reconciled against its current publication.</summary>
public sealed record SearchSourceChangedV1(string Kind, Guid SourceId);
