using BandUp.Application.Features.Search;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace BandUp.Infrastructure.AI.Retrieval;

/// <summary>Owns one process-local CPU session and drains admitted calls before releasing it.</summary>
internal sealed class LocalOnnxModel : IDisposable
{
    private readonly ModelSpec spec;
    private readonly int batchSize;
    private readonly MiniLmTokenizer tokenizer;
    private readonly InferenceSession session;
    private readonly InferenceAdmission admission;
    private readonly int maxTextCharacters;
    private readonly int maxBatchCharacters;
    private readonly int maxBatchItems;

    internal LocalOnnxModel(ModelSpec spec, EmbeddingOptions options)
    {
        this.spec = spec;
        batchSize = options.BatchSize;
        maxTextCharacters = options.MaxTextCharacters;
        maxBatchCharacters = options.MaxBatchCharacters;
        maxBatchItems = options.MaxBatchItems;
        string path = options.ArtifactPath!;
        ModelBundle bundle = ModelBundle.Load(path, spec);
        tokenizer = MiniLmTokenizer.FromVerifiedJson(bundle.Tokenizer);
        using var configuration = new SessionOptions
        {
            IntraOpNumThreads = options.IntraOpThreads,
            InterOpNumThreads = 1,
            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL
        };
        configuration.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");

        try
        {
            // The CPU package and default provider run these graphs without GPU libraries.
            session = new InferenceSession(bundle.Graph, configuration);
        }
        catch (OnnxRuntimeException exception)
        {
            throw new InvalidDataException($"Unable to load {spec.Repository} from '{path}' on ONNX Runtime CPU.",
                exception);
        }

        if (!HasExpectedSignature(session, spec))
        {
            session.Dispose();
            throw new InvalidDataException($"Unexpected ONNX input/output signature for {spec.Repository} at '{path}'.");
        }

        admission = new InferenceAdmission(options.MaxConcurrency, options.MaxPendingRequests, session.Dispose);
    }

    internal Task<float[][]> PredictAsync(int count, Func<int, ModelInput> readInput, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateBatchCount(count, maxBatchItems);
        return admission.RunAsync(token => Predict(ReadBatch(count, readInput, token), token), cancellationToken);
    }

    internal static void ValidateBatchCount(int count, int maxItems)
    {
        if (count < 1 || count > maxItems)
        {
            throw new InferenceInputLimitException(InferenceInputLimit.BatchItems, maxItems,
                $"Inference requires between 1 and {maxItems} items.");
        }
    }

    // Validate the bounded batch before normalizing any of its text.
    private ModelInput[] ReadBatch(int count, Func<int, ModelInput> readInput, CancellationToken cancellationToken)
    {
        var inputs = new ModelInput[count];
        int remaining = maxBatchCharacters;
        for (int i = 0; i < inputs.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ModelInput input = readInput(i);
            ArgumentNullException.ThrowIfNull(input.Text);
            int pairLength = input.Pair?.Length ?? 0;
            if (input.Text.Length > maxTextCharacters || pairLength > maxTextCharacters)
            {
                throw new InferenceInputLimitException(InferenceInputLimit.TextCharacters, maxTextCharacters,
                    $"Each text must have at most {maxTextCharacters} UTF-16 code units.");
            }

            remaining -= input.Text.Length + pairLength;
            if (remaining < 0)
            {
                throw new InferenceInputLimitException(InferenceInputLimit.BatchCharacters, maxBatchCharacters,
                    $"The batch must have at most {maxBatchCharacters} UTF-16 code units in total.");
            }

            inputs[i] = input;
        }

        return inputs;
    }

    private float[][] Predict(IReadOnlyList<ModelInput> inputs, CancellationToken cancellationToken)
    {
        using var runOptions = new RunOptions();
        using var cancellation = cancellationToken.UnsafeRegister(
            static state => ((RunOptions)state!).Terminate = true, runOptions);
        var rows = new float[inputs.Count][];

        for (int offset = 0; offset < inputs.Count; offset += batchSize)
        {
            int count = Math.Min(batchSize, inputs.Count - offset);
            var tokens = tokenizer.Encode(inputs, offset, count, spec.TokenLimit, cancellationToken);
            Run(tokens, runOptions, rows, offset, cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return rows;
    }

    private void Run(TokenBatch batch, RunOptions options, float[][] rows, int offset,
        CancellationToken cancellationToken)
    {
        long[] shape = [batch.Rows, batch.Columns];
        using var ids = OrtValue.CreateTensorValueFromMemory(batch.InputIds, shape);
        using var mask = OrtValue.CreateTensorValueFromMemory(batch.AttentionMask, shape);
        using var types = OrtValue.CreateTensorValueFromMemory(batch.TokenTypeIds, shape);
        var inputs = new Dictionary<string, OrtValue>(StringComparer.Ordinal)
        {
            ["input_ids"] = ids,
            ["attention_mask"] = mask,
            ["token_type_ids"] = types
        };

        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            using var outputs = session.Run(options, inputs, session.OutputNames);
            var output = outputs.Single();
            var info = output.GetTensorTypeAndShape();
            if (info.ElementDataType != TensorElementType.Float
                || !info.Shape.SequenceEqual(new long[] { batch.Rows, spec.Dimensions }))
            {
                throw new InvalidDataException($"Unexpected output shape or element type from {spec.Repository}.");
            }

            var data = output.GetTensorDataAsSpan<float>();
            for (int row = 0; row < batch.Rows; row++)
            {
                var values = data.Slice(row * spec.Dimensions, spec.Dimensions);
                double normSquared = 0;
                foreach (float value in values)
                {
                    if (!float.IsFinite(value))
                    {
                        throw new InvalidDataException($"Non-finite output from {spec.Repository}.");
                    }

                    normSquared += (double)value * value;
                }

                // The encoder graph already performs masked mean pooling and L2 normalization.
                if (spec.Pooling == "mean" && Math.Abs(Math.Sqrt(normSquared) - 1) > 1e-5)
                {
                    throw new InvalidDataException($"Expected a unit-normalized vector from {spec.Repository}.");
                }

                rows[offset + row] = values.ToArray();
            }
        }
        catch (OnnxRuntimeException exception) when (IsNativeTermination(exception.Message, cancellationToken))
        {
            throw new OperationCanceledException("ONNX Runtime inference terminated.", exception, cancellationToken);
        }
    }

    // The pinned managed API exposes no structured termination status. Require its exact CPU
    // executor diagnostic, including the native Fail code, and a requested cancellation.
    internal static bool IsNativeTermination(string message, CancellationToken token) =>
        token.IsCancellationRequested
        && message == "[ErrorCode:Fail] Exiting due to terminate flag being set to true.";

    private static bool HasExpectedSignature(InferenceSession inference, ModelSpec spec)
    {
        string[] names = ["input_ids", "attention_mask", "token_type_ids"];
        return inference.InputMetadata.Count == names.Length
            && names.All(name => inference.InputMetadata.TryGetValue(name, out var input)
                && input.IsTensor && input.ElementDataType == TensorElementType.Int64
                && input.Dimensions is [< 0, < 0])
            && inference.OutputMetadata.Count == 1
            && inference.OutputMetadata.TryGetValue("result", out var output)
            && output.IsTensor && output.ElementDataType == TensorElementType.Float
            && output.Dimensions is [< 0, int dimensions] && dimensions == spec.Dimensions;
    }

    public void Dispose() => admission.Dispose();
}
