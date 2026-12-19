# Card 4 local inference

API and Worker use the same Infrastructure registration for `IEmbeddingModel` and
`IReranker`. Each enabled model opens one CPU session per process during startup. The
session is reused by inference. A disabled model requires no bundle.

## Artifact provisioning

Copy the already verified directories from `tools/retrieval/.local/models/minilm` and
`tools/retrieval/.local/models/reranker` through the team's release channel. Each bundle
contains `manifest.json`, `model.onnx`, `config.json`, `tokenizer.json`,
`tokenizer_config.json`, `special_tokens_map.json` and `vocab.txt`. Keep release directories
immutable, mount them read-only, and point settings at paths **inside** the container. The
Linux runtime user (UID 5678 in the shipped images) needs directory traversal and file read
access. Use the existing .NET 10 Linux x64 runtime image with ONNX Runtime's CPU native
library and its OS dependencies. No GPU runtime or model download is needed.

The manifest must declare the pinned model revision, opset 17, CPU provider, token limit,
dimensions and passed Python parity. The six file hashes must match the release pins in
`ModelBundle.cs` and their manifest entries. The manifest supplies inventory and metadata.
Updating a manifest checksum alone cannot authorize different file bytes. Review a new
export, update the applicable pins, and regenerate parity evidence before distributing it.

For production Compose, supply a deployment override alongside
`infra/docker/docker-compose.prod.yml`. This example uses a release directory on the Linux host:

```yaml
services:
  api:
    environment:
      AI__Retrieval__Search__Enabled: "true"
      AI__Retrieval__Embedding__Enabled: "true"
      AI__Retrieval__Embedding__ArtifactPath: /models/minilm
      AI__Retrieval__Indexing__PublishNotifications: "true"
    volumes:
      - /srv/bandup/retrieval/current/minilm:/models/minilm:ro
  worker:
    environment:
      AI__Retrieval__Indexing__Enabled: "true"
      AI__Retrieval__Embedding__Enabled: "true"
      AI__Retrieval__Embedding__ArtifactPath: /models/minilm
    volumes:
      - /srv/bandup/retrieval/current/minilm:/models/minilm:ro
```

Mount `/models/reranker` and set `AI__Retrieval__Reranking__ArtifactPath` only for an API
deployment where reranking is explicitly enabled. The Worker does not load the reranker.
Keep the existing startup, Search schema migration, and processing identity activation
steps in [search-indexing.md](search-indexing.md).

| Purpose | Model and pinned revision | Output | Token limit |
|---|---|---|---:|
| Embedding | `sentence-transformers/all-MiniLM-L6-v2` at `1110a243fdf4706b3f48f1d95db1a4f5529b4d41` | 384 finite, unit-normalized values | 256 |
| Reranking | `cross-encoder/ms-marco-MiniLM-L-6-v2` at `c5ee24cb16019beea0893ab7796b1df96625c6b8` | One finite raw relevance logit per pair | 512 |

Both use uncased BERT WordPiece with right padding, attention masks and segment IDs. The encoder graph applies masked mean pooling and L2 normalization. The reranker uses the first sequence for the query and the second for the document. The token limits count special tokens. Empty text uses the reference tokenizer's special-token sequence. The Application-owned `InferenceInputLimitException.Kind` distinguishes token, per-text character, aggregate character, and batch-item rejections. An empty batch is a batch-item rejection. The reranker returns `InputTooLong` with `InputLimit` for character and token limits. Invalid candidate counts raise the typed exception.

## API and Worker settings

Both sections use `AI:Retrieval`. In Compose or shell environment variables, replace each colon with a double underscore. For example, the encoder directory is `AI__Retrieval__Embedding__ArtifactPath`.

| Setting | Embedding default | Reranking default |
|---|---:|---:|
| `Enabled` | `false` | `false` |
| `ArtifactPath` | Required when enabled | Required when enabled |
| `IntraOpThreads` | 1 | 1 |
| `BatchSize` | 8 | 8 |
| `MaxConcurrency` | 1 | 1 |
| `MaxPendingRequests` | 2 | 2 |
| `MaxTextCharacters` | 4096 | 4096 |
| `MaxBatchCharacters` | 32768 | 32768 |
| `MaxBatchItems` | 32 | 32 |
| `CandidateCount` | | 12 |
| `TimeoutMilliseconds` | | 1000 |

Enable the relevant section in the process that uses the service. Startup fails with the
feature and bundle path if verification, native loading, or ONNX signature checks fail.
API Search and Worker indexing each require embedding to be enabled. Each session has one
inter-op thread and sequential graph execution. Intra-op thread spinning is disabled.
API and Worker each own a MiniLM session when both are enabled. Budget for those sessions
plus PostgreSQL, Redis, RabbitMQ and whichever other services share the host. Confirm peak
memory and latency under concurrent API and Worker load on the 4-vCPU, 8-GB VPS.

Character limits count UTF-16 code units. The per-text limit applies to each query or document, and the batch total counts both sides of each pair. The defaults leave room for normal queries and 220-token English educational chunks while bounding work spent before token counting. Split larger indexing batches. `BatchSize` sets the number of items per native call. `MaxBatchItems` bounds one request across native calls, and `CandidateCount` must fit within that limit. The defaults allow one active request and up to two pending requests per model per process. At capacity, embedding raises `InferenceCapacityExceededException` and reranking returns `Busy`. A later caller can retry an embedding request or keep the original ranking when reranking is busy.

The reranking timeout covers queueing, tokenization and execution. Cancellation requests ONNX termination on that call's run options. During shutdown the model closes admission and cancels queued and running requests. A started inference retains its permit until native execution returns. ONNX observes termination cooperatively and a running kernel may extend shutdown past the host's deadline. The session is released once admitted calls exit. Caller cancellation and bundle or output validation failures propagate.

## Focused verification

The local Linux smoke used the cached BandUp .NET 10.0.15 Linux x64 runtime as UID 5678,
with read-only model mounts and networking disabled. One test process opened both model
sessions through the startup check and ran inference. A second process ran the MiniLM
golden cases. The two processes shared a 4-vCPU, 8-GiB container limit. The group peaked
at 707 MiB and used 4.75 CPU-seconds. The startup check took 4.64 seconds in that run.
Both MiniLM and cross-encoder Python parity cases also passed on Linux.

The local PostgreSQL, Redis and RabbitMQ containers were outside the smoke limit. A
separate low-activity sample showed about 60, 12 and 156 MiB respectively. Those figures
do not include realistic database load or the full API, Worker and frontend process
overhead. Measure peak usage and latency on the actual VPS during concurrent retrieval
and indexing before production enablement.

Run each command from the repository root in Git Bash.

```bash
dotnet tests/BandUp.UnitTests/bin/Release/net10.0/BandUp.UnitTests.dll -namespace BandUp.UnitTests.Features.Search
BANDUP_ONNX_TEST_MODELS="$(pwd -W)/tools/retrieval/.local/models" dotnet tests/BandUp.UnitTests/bin/Release/net10.0/BandUp.UnitTests.dll -class '*LocalOnnxParityTests' -showLiveOutput
python -B tools/retrieval/generate_dotnet_golden.py --output tests/BandUp.UnitTests/Features/Search/onnx-golden.jsonl
```

To repeat the Linux startup probe on a Linux host, use an audited build of the unit tests
and a cached BandUp Linux runtime image:

```bash
docker run --rm --pull never --network none --cpus=4 --memory=8g --user 5678:5678 --mount "type=bind,source=${TEST_BUILD_DIR:?},target=/tests,readonly" --mount "type=bind,source=${MODEL_BUNDLE_ROOT:?},target=/models,readonly" -e BANDUP_ONNX_TEST_MODELS=/models --entrypoint dotnet bandup-api:local /tests/BandUp.UnitTests.dll -class '*LocalRetrievalStartupTests' -method '*EnabledCpuSessionsLoadAtStartupAndRunWithLocalBundles' -showLiveOutput
```

Ordinary CI skips the opt-in parity tests unless `BANDUP_ONNX_TEST_MODELS` is set. The fixture contains synthetic English text and reference output. Regenerate it with the benchmark toolkit's pinned Python environment and local artifacts. Token IDs, attention masks and segment IDs must match exactly. Maximum absolute differences are `3e-5` for embedding components, `5e-5` for cosine similarities and `3e-4` for reranker logits. The fixtures exercise variable-length batches, punctuation and accents, empty text, exact-limit inputs and query/document pairs. Both runtimes separately reject overlength input.
