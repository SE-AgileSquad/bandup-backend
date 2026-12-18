using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using BandUp.Application.Features.Search;
using BandUp.Infrastructure.AI.Retrieval;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace BandUp.UnitTests.Features.Search;

public sealed class LocalRetrievalStartupTests(ITestOutputHelper output)
{
    public static bool ModelsAvailable => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BANDUP_ONNX_TEST_MODELS"));

    [Fact]
    public async Task DisabledModelsDoNotRequireArtifactsAtHostStartup()
    {
        using var services = Build(registration =>
        {
            registration.Configure<EmbeddingOptions>(options => options.ArtifactPath = "missing-embedding");
            registration.Configure<RerankingOptions>(options => options.ArtifactPath = "missing-reranker");
        });
        await services.GetServices<IHostedService>().Single().StartAsync(TestContext.Current.CancellationToken);
        await services.GetServices<IHostedService>().Single().StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task EnabledSearchRequiresEmbeddingAtHostStartup()
    {
        using var services = Build(registration => registration.Configure<SearchRetrievalOptions>(options => options.Enabled = true));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => services.GetServices<IHostedService>().Single().StartAsync(TestContext.Current.CancellationToken));
        Assert.Contains("AI:Retrieval:Embedding:Enabled", error.Message);
    }

    [Theory]
    [InlineData(false, "Embedding")]
    [InlineData(true, "Reranking")]
    public async Task AnEnabledModelWithMissingFilesPreventsHostStartup(bool reranking, string feature)
    {
        string missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        using var services = Build(registration =>
        {
            if (reranking)
            {
                registration.Configure<RerankingOptions>(options => Enable(options, missing));
            }
            else
            {
                registration.Configure<EmbeddingOptions>(options => Enable(options, missing));
            }
        });
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => services.GetServices<IHostedService>().Single().StartAsync(TestContext.Current.CancellationToken));
        Assert.Contains($"AI:Retrieval:{feature}", error.Message);
        Assert.Contains(missing, error.Message);
        Assert.IsType<InvalidDataException>(error.InnerException);
    }

    [Theory]
    [InlineData(false, "Artifact checksum mismatch for config.json")]
    [InlineData(true, "Unrecognized pinned checksum for config.json")]
    public async Task ACorruptAuxiliaryFilePreventsStartupEvenIfItsManifestIsRewritten(bool rewriteManifest, string diagnostic)
    {
        var spec = ModelSpec.MiniLm;
        var folder = Directory.CreateTempSubdirectory("bandup-startup-");
        try
        {
            byte[] corrupt = "{}"u8.ToArray();
            await File.WriteAllBytesAsync(Path.Combine(folder.FullName, "config.json"), corrupt, TestContext.Current.CancellationToken);
            var manifest = new
            {
                model = new { repo = spec.Repository, revision = spec.Revision, limit = spec.TokenLimit,
                    dimension = spec.Dimensions, pooling = spec.Pooling, query_prefix = "" },
                opset = 17, provider = "CPUExecutionProvider", parity = new { status = "passed" },
                artifacts_sha256 = new Dictionary<string, string>
                {
                    ["config.json"] = rewriteManifest ? Convert.ToHexStringLower(SHA256.HashData(corrupt)) : spec.ConfigSha256,
                    ["tokenizer_config.json"] = spec.TokenizerConfigSha256, ["special_tokens_map.json"] = spec.SpecialTokensSha256,
                    ["tokenizer.json"] = spec.TokenizerSha256, ["model.onnx"] = spec.GraphSha256, ["vocab.txt"] = "",
                },
            };
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, "manifest.json"), JsonSerializer.Serialize(manifest),
                TestContext.Current.CancellationToken);
            using var services = Build(registration => registration.Configure<EmbeddingOptions>(options => Enable(options, folder.FullName)));
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => services.GetServices<IHostedService>().Single().StartAsync(TestContext.Current.CancellationToken));
            Assert.Contains(diagnostic, Assert.IsType<InvalidDataException>(error.InnerException).Message);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact(SkipUnless = nameof(ModelsAvailable), Skip = "Set BANDUP_ONNX_TEST_MODELS to opt in.")]
    public async Task EnabledCpuSessionsLoadAtStartupAndRunWithLocalBundles()
    {
        var ct = TestContext.Current.CancellationToken;
        string models = Environment.GetEnvironmentVariable("BANDUP_ONNX_TEST_MODELS")!;
        using var services = Build(registration =>
        {
            registration.Configure<EmbeddingOptions>(options => Enable(options, Path.Combine(models, "minilm")));
            registration.Configure<RerankingOptions>(options => Enable(options, Path.Combine(models, "reranker")));
            registration.Configure<SearchRetrievalOptions>(options => options.Enabled = true);
        });

        using var process = Process.GetCurrentProcess();
        var start = Stopwatch.GetTimestamp();
        var cpu = process.TotalProcessorTime;
        await services.GetServices<IHostedService>().Single().StartAsync(ct);
        var startup = Stopwatch.GetElapsedTime(start);
        var vectors = await services.GetRequiredService<IEmbeddingModel>()
            .EmbedBatchAsync(Enumerable.Repeat("How does the passage support the claim?", 8).ToArray(), ct);
        Assert.Equal(8, vectors.Length);
        Assert.All(vectors, row =>
        {
            Assert.Equal(384, row.Length);
            Assert.All(row, value => Assert.True(float.IsFinite(value)));
        });
        var result = await services.GetRequiredService<IReranker>().ScoreAsync(
            [new("What is the main idea?", "The passage describes a controlled trial.")], ct);
        Assert.Equal(RerankingStatus.Scored, result.Status);
        Assert.True(float.IsFinite(Assert.Single(result.Scores)));
        process.Refresh();
        output.WriteLine($"Startup {startup.TotalMilliseconds:F0} ms, startup and inference CPU {(process.TotalProcessorTime - cpu).TotalMilliseconds:F0} ms, process peak {process.PeakWorkingSet64 / (1024d * 1024):F1} MiB.");
        await services.GetServices<IHostedService>().Single().StopAsync(ct);
    }

    private static ServiceProvider Build(Action<IServiceCollection> configure)
    {
        var services = new ServiceCollection().AddSingleton<IConfiguration>(new ConfigurationManager());
        services.AddLocalRetrievalInference();
        configure(services);
        return services.BuildServiceProvider();
    }

    private static void Enable(EmbeddingOptions options, string path)
    {
        options.Enabled = true;
        options.ArtifactPath = path;
    }
}

