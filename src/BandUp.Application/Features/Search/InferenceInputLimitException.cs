namespace BandUp.Application.Features.Search;

public enum InferenceInputLimit
{
    Tokens,
    TextCharacters,
    BatchCharacters,
    BatchItems
}

/// <summary>Identifies which input limit a caller can satisfy by splitting or reducing its input.</summary>
public sealed class InferenceInputLimitException(InferenceInputLimit kind, int limit, string message)
    : ArgumentException(message)
{
    public InferenceInputLimit Kind { get; } = kind;
    public int Limit { get; } = limit;
}

/// <summary>The model has no free capacity for another running or waiting request.</summary>
public sealed class InferenceCapacityExceededException()
    : InvalidOperationException("The local inference queue is full.");
