# BandUp Card 4 offline retrieval benchmark

The corpus is **unapproved experimental content for local use only**. Build it from the pinned Reading Core v1 authoring manifest under the ignored `local-reference/` directory. The toolkit has no production import or publishing path. Keep the source package, generated corpus, and local reports private.

## Run from the repository root in Git Bash

Use Python 3.12. This laptop already has the pinned runtime dependencies and PyTorch 2.5.1 with CUDA support. The toolkit explicitly uses CPU tensors and ONNX Runtime's CPU provider. Install the two missing dependencies in the existing Python environment when ready. These are manual installation steps.

```bash
python -m pip install --only-binary=:all: -r tools/retrieval/requirements-export.txt -r tools/retrieval/requirements-postgres.txt
```

For a fresh, CPU-only Python environment, use this preparatory line in place of the previous line.

```bash
python -m venv tools/retrieval/.venv && { source tools/retrieval/.venv/Scripts/activate 2>/dev/null || source tools/retrieval/.venv/bin/activate; } && python -m pip install --index-url https://download.pytorch.org/whl/cpu 'torch==2.5.1+cpu' && python -m pip install --only-binary=:all: -r tools/retrieval/requirements-export.txt -r tools/retrieval/requirements-postgres.txt
```

Create the corpus, export CPU FP32 models, then run all seven retrieval configurations with temporary offline BM25 and in-process exact cosine.

```bash
python tools/retrieval/corpus.py && python tools/retrieval/export_onnx.py && python tools/retrieval/benchmark.py --backend bm25 --output tools/retrieval/.local/benchmark-bm25.json
```

Named snapshots are local-only. If your cache is elsewhere, pass `--hf-cache "/path/to/hub"` to both corpus preparation and export. The search path otherwise follows `HF_HUB_CACHE`, `HUGGINGFACE_HUB_CACHE`, `HF_HOME` and the usual user cache. Place complete snapshots at the pinned paths before running export. The exporter checks the graph, compares outputs to the original PyTorch checkpoints, then publishes each bundle with model revisions, parity errors and SHA-256 checksums. Existing bundles are checksum-verified and reused. Use a fresh `--output` directory and pass it to the benchmark as `--models` to re-export. Keep artifacts inside the ignored `.local/` directory.

Use the isolated PostgreSQL baseline once a local Docker engine is running. The first command pulls the pinned PostgreSQL 16/pgvector 0.8.0 image if absent. For a disconnected run, stage that image locally first. The port binds only to loopback. Provisioning commands target the disposable container and benchmark workers use only session-local tables.

```bash
docker run --rm -d --name bandup-retrieval-pg -p 127.0.0.1:55432:5432 -e POSTGRES_DB=bandup_retrieval_bench -e POSTGRES_USER=bandup_retrieval_bench -e POSTGRES_PASSWORD=retrieval-local-only pgvector/pgvector:0.8.0-pg16
for attempt in {1..30}; do docker exec bandup-retrieval-pg pg_isready -q -h 127.0.0.1 -U bandup_retrieval_bench -d bandup_retrieval_bench && break; sleep 1; done; docker exec bandup-retrieval-pg psql -v ON_ERROR_STOP=1 -U bandup_retrieval_bench -d bandup_retrieval_bench -c 'CREATE EXTENSION IF NOT EXISTS vector' -c "COMMENT ON DATABASE bandup_retrieval_bench IS 'bandup-retrieval-disposable-v1'"
python tools/retrieval/benchmark.py --backend postgres --output tools/retrieval/.local/benchmark-postgres.json
docker stop bandup-retrieval-pg
```

Focused checks and an inexpensive smoke run that uses the cached tokenizers and BM25.

```bash
python -m unittest discover -s tools/retrieval -p test_retrieval.py -v
python tools/retrieval/corpus.py && python tools/retrieval/benchmark.py --backend bm25 --keyword-only --output tools/retrieval/.local/keyword-smoke.json
```

## Data and search settings

- The corpus allowlist covers passage references, titles and body text, lesson references, titles and explicitly reviewed teaching paragraphs, and worked examples' order and paired sentences. The source checksum and lesson section boundaries gate extraction. Passage questions, self-checks with their solutions, trainer items, grading explanations and authoring metadata are omitted.
- The six passages, five lessons and 25 examples produce 42 chunks. Longer sources split at sentence boundaries, targeting 180 tokens with a 220-token maximum under both encoder tokenizers, including title and special tokens. Short lessons and examples are preserved as independent units. For this snapshot, passage chunks have 185–217 tokens, lesson chunks 158–186, and example chunks 15–25 under both encoders.
- There are 15 English queries and 21 proposed binary judgments across those queries. Search receives query text and chunks. Relevance data lives in `qrels.proposed.json` and only feeds scoring. Review candidate results at chunk level to confirm evidence, and review source-level judgments before using `--qrels` to supply a reviewed set.
- BGE uses 768-dimensional unit-normalized CLS pooling and prefixes queries with its retrieval instruction. MiniLM uses 384-dimensional unit-normalized masked mean pooling on raw text. The cross-encoder uses raw query/passage pairs and a single raw relevance logit. Sequence limits are 512, 256 and 512 respectively. Overlength inputs and incompatible output dimensions fail explicitly.
- PostgreSQL uses English FTS with the query's English lexemes ORed together, a GIN index and cover-density ranking. Cosine is exact via pgvector `<=>` and a scan. The temporary laptop backend uses BM25Okapi over lowercase alphanumeric tokens and exact cosine via NumPy. Its scores and timings are preliminary.
- Candidate lists default to 20 chunks per retriever. RRF uses `k=60`, and the reranker reorders the first 12 fused chunks. Ranking ties are deterministic. Hit@3 and Recall@3 use the first three distinct source documents. MRR uses the returned candidate list after collapsing duplicate source IDs. A source hit may include chunks that need further review for evidence alignment.

## Measurements and acceptance

- Each configuration runs in a fresh Python process. Warm latency includes query tokenization, CPU inference, backend calls and ranking where applicable. Percentiles use nearest rank over three repetitions of the 15 queries after warmup. Cold start includes model verification and loading, DB connection if used, indexing and the first result. It excludes Python process launch, database startup and disk-cache eviction.
- Indexing throughput divides the common chunk count by per-configuration index build time, including document embeddings and backend ingestion where applicable. Peak worker RSS is sampled every 10 ms. Warm process CPU usage uses a separate sustained loop and is expressed relative to one core. PostgreSQL's external CPU and RAM must be measured on the deployment host for an end-to-end resource comparison. These tests use serial queries.
- The report includes the actual backend, host, settings, per-query ranks, dataset hashes, artifact manifests, and separate comparisons for the 10-of-15 target, retrieval quality and warm latency against keyword. Reports default to preliminary local measurements. Use `--deployment-description` only after verifying a 4 vCPU, 8 GB, CPU-only setup covering Python and PostgreSQL. Record the deployment constraints and capture server resource measurements in the same run.
- Formal acceptance requires human review of judgments and evidence, successful ONNX parity on all three exports, and a deployment-equivalent run against PostgreSQL FTS. The small experimental set supports a preliminary comparison. Larger corpora and concurrent load require separate measurements.
