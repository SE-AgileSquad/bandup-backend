using System.Security.Cryptography;
using System.Text.Json;
using BandUp.Application.Features.Search;

namespace BandUp.Infrastructure.AI.Retrieval;

internal sealed record ModelSpec(string Repository, string Revision, int TokenLimit, int Dimensions,
    string Pooling, string GraphSha256, string TokenizerSha256, string ConfigSha256,
    string TokenizerConfigSha256, string SpecialTokensSha256)
{
    internal static readonly ModelSpec MiniLm = new(
        "sentence-transformers/all-MiniLM-L6-v2", "1110a243fdf4706b3f48f1d95db1a4f5529b4d41", 256, 384, "mean",
        "bc5a524d36ac554252462aa890160ed048ac09a4040826ed442c44a5582830d6",
        "be50c3628f2bf5bb5e3a7f17b1f74611b2561a3a27eeab05e5aa30f411572037",
        "953f9c0d463486b10a6871cc2fd59f223b2c70184f49815e7efbcab5d8908b41",
        "acb92769e8195aabd29b7b2137a9e6d6e25c476a4f15aa4355c233426c61576b",
        "303df45a03609e4ead04bc3dc1536d0ab19b5358db685b6f3da123d05ec200e3");

    internal static readonly ModelSpec MiniLmReranker = new(
        "cross-encoder/ms-marco-MiniLM-L-6-v2", "c5ee24cb16019beea0893ab7796b1df96625c6b8", 512, 1, "logit",
        "29b03e47497e56f70b30a7404200761920dee4be9a5942ea3d3bb67803ce7991",
        "d241a60d5e8f04cc1b2b3e9ef7a4921b27bf526d9f6050ab90f9267a1f9e5c66",
        "380e02c93f431831be65d99a4e7e5f67c133985bf2e77d9d4eba46847190bacc",
        "a5c2e5a7b1a29a0702cd28c08a399b5ecc110c263009d17f7e3b415f25905fd8",
        "3c3507f36dff57bce437223db3b3081d1e2b52ec3e56ee55438193ecb2c94dd6");

    internal SearchIndexVersion WithChunkerVersion(string chunkerVersion) =>
        new(Repository, Revision, $"minilm-onnx-v1/{GraphSha256}/{TokenizerSha256}", chunkerVersion);
}

internal sealed record ModelBundle(byte[] Graph, byte[] Tokenizer)
{
    private const string VocabularySha256 = "07eced375cec144d27c900241f3e339478dec958f92fddbc551f295c992038a3";
    private const int SmallArtifactBytes = 1024 * 1024;
    private const int GraphBytes = 96 * 1024 * 1024;

    /// <summary>Checks the manifest against the release pins for all six bundle files.</summary>
    internal static ModelBundle Load(string path, ModelSpec spec)
    {
        try
        {
            using var manifest = JsonDocument.Parse(ReadBounded(path, "manifest.json", SmallArtifactBytes));
            var root = manifest.RootElement;
            var model = root.GetProperty("model");
            var checksums = root.GetProperty("artifacts_sha256");
            if (model.GetProperty("repo").GetString() != spec.Repository
                || model.GetProperty("revision").GetString() != spec.Revision
                || model.GetProperty("limit").GetInt32() != spec.TokenLimit
                || model.GetProperty("dimension").GetInt32() != spec.Dimensions
                || model.GetProperty("pooling").GetString() != spec.Pooling
                || model.GetProperty("query_prefix").GetString() != ""
                || root.GetProperty("opset").GetInt32() != 17
                || root.GetProperty("provider").GetString() != "CPUExecutionProvider"
                || root.GetProperty("parity").GetProperty("status").GetString() != "passed"
                || checksums.EnumerateObject().Count() != 6)
            {
                throw new InvalidDataException("Unexpected model identity, export signature or parity metadata.");
            }

            ReadVerified(path, "config.json", checksums, spec.ConfigSha256);
            ReadVerified(path, "tokenizer_config.json", checksums, spec.TokenizerConfigSha256);
            ReadVerified(path, "special_tokens_map.json", checksums, spec.SpecialTokensSha256);
            ReadVerified(path, "vocab.txt", checksums, VocabularySha256);

            // Pass the verified bytes to ONNX Runtime. Opening the path again would permit a file swap.
            byte[] tokenizer = ReadVerified(path, "tokenizer.json", checksums, spec.TokenizerSha256);
            byte[] graph = ReadVerified(path, "model.onnx", checksums, spec.GraphSha256, GraphBytes);
            return new(graph, tokenizer);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException
            or InvalidOperationException or KeyNotFoundException or FormatException or InvalidDataException)
        {
            throw new InvalidDataException($"Cannot verify {spec.Repository} bundle at '{path}': {exception.Message}", exception);
        }
    }

    // Counting tokens needs only the independently pinned tokenizer, without loading a graph or session.
    internal static byte[] LoadPinnedTokenizer(string path, ModelSpec spec) =>
        ReadWithChecksum(path, "tokenizer.json", spec.TokenizerSha256, SmallArtifactBytes);

    private static byte[] ReadVerified(string path, string file, JsonElement checksums, string pinned,
        int maxBytes = SmallArtifactBytes)
    {
        string? expected = checksums.GetProperty(file).GetString();
        if (!string.Equals(pinned, expected, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"Unrecognized pinned checksum for {file}.");
        }

        return ReadWithChecksum(path, file, pinned, maxBytes);
    }

    private static byte[] ReadWithChecksum(string path, string file, string expected, int maxBytes)
    {
        byte[] bytes = ReadBounded(path, file, maxBytes);
        if (!string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), expected, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"Artifact checksum mismatch for {file}.");
        }

        return bytes;
    }

    private static byte[] ReadBounded(string path, string file, int maxBytes)
    {
        using var stream = File.OpenRead(Path.Combine(path, file));
        long length = stream.Length;
        if (length <= 0 || length > maxBytes)
        {
            throw new InvalidDataException($"Artifact size outside expected limits for {file}.");
        }
        var bytes = new byte[(int)length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1)
        {
            throw new InvalidDataException($"Artifact changed size during read for {file}.");
        }
        return bytes;
    }
}
