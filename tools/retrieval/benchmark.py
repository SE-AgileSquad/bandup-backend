"""Compare keyword, exact cosine, RRF, and reranking in isolated local workers."""

import argparse
import json
import math
import os
import platform
import subprocess
import sys
import threading
from collections import Counter
from importlib.metadata import version
from pathlib import Path
from statistics import mean
from time import perf_counter

from corpus import EXPECTED, MAXIMUM, SOURCE_SHA256, STATUS
from models import ENCODERS, HERE, LOCAL, MODELS, OnnxModel, read_json, sha256, tokenize, write_json
from search import RRF_K, LaptopSearch, PostgresSearch, fuse

QUERIES = HERE / "queries.json"
QRELS = HERE / "qrels.proposed.json"
VARIANTS = {"keyword": (None, True, False)}
CPU_SAMPLE_SECONDS = 1.0
for encoder in ENCODERS:
    VARIANTS[f"vector_{encoder}"] = (encoder, False, False)
    VARIANTS[f"hybrid_{encoder}"] = (encoder, True, False)
    VARIANTS[f"rerank_{encoder}"] = (encoder, True, True)


def load_inputs(corpus_path, queries_path, qrels_path):
    corpus = read_json(corpus_path)
    queries = read_json(queries_path)
    qrels = read_json(qrels_path)
    if corpus["status"] != STATUS or corpus["source_sha256"] != SOURCE_SHA256 or corpus["inventory"] != EXPECTED:
        raise ValueError("Expected the pinned experimental Reading Core corpus")
    chunks = corpus["chunks"]
    docs = {chunk["document_id"]: chunk["kind"] for chunk in chunks}
    if (Counter(docs.values()) != EXPECTED or len(chunks) != len({chunk["id"] for chunk in chunks})
            or any(not chunk["text"].strip() or set(chunk["tokens"]) != set(ENCODERS)
                   or any(not 0 < count <= MAXIMUM for count in chunk["tokens"].values()) for chunk in chunks)):
        raise ValueError("Invalid benchmark corpus inventory or chunk token counts")
    labels = qrels["relevant"]
    if (qrels["unit"] != "source_document" or qrels["status"] not in
            {"proposed_pending_human_review", "human_reviewed"} or len(queries) != 15
            or len(labels) != 15 or {row["id"] for row in queries} != set(labels)
            or any(not row["text"].strip() for row in queries)
            or any(not ids or len(ids) != len(set(ids)) or not set(ids) <= docs.keys() for ids in labels.values())):
        raise ValueError("Expected 15 unique queries with valid source-level relevance judgments")
    return corpus, queries, qrels


def score(ranked_chunks, chunk_docs, relevant):
    # Collapse chunks of the same source; evaluate the first three distinct results.
    ranked_docs = list(dict.fromkeys(chunk_docs[chunk_id] for chunk_id in ranked_chunks))
    count = sum(doc in relevant for doc in ranked_docs[:3])
    first = next((rank for rank, doc in enumerate(ranked_docs, 1) if doc in relevant), None)
    return {"hit_at_3": int(count > 0), "recall_at_3": count / len(relevant),
            "reciprocal_rank": 1 / first if first else 0, "ranked_documents": ranked_docs}


def percentile(samples, quantile):
    return sorted(samples)[math.ceil(len(samples) * quantile) - 1]


def cpu_seconds(process):
    times = process.cpu_times()
    return times.user + times.system


def run_worker(args):
    # A fresh worker per configuration prevents sessions and indexes pooling across runs.
    started = perf_counter()
    import psutil

    process = psutil.Process()
    peak_rss = process.memory_info().rss
    done = threading.Event()

    def monitor():
        nonlocal peak_rss
        while not done.wait(0.01):
            peak_rss = max(peak_rss, process.memory_info().rss)

    sampler = threading.Thread(target=monitor, daemon=True)
    sampler.start()
    conn = None
    try:
        corpus, queries, qrels = load_inputs(args.corpus, args.queries, args.qrels)
        chunks = corpus["chunks"]
        chunk_docs = {chunk["id"]: chunk["document_id"] for chunk in chunks}
        texts = {chunk["id"]: chunk["text"] for chunk in chunks}
        encoder_key, lexical, rerank = VARIANTS[args.worker]
        if encoder_key or args.backend == "bm25":
            import numpy as np

        models = {}
        for key in filter(None, (encoder_key, "reranker" if rerank else None)):
            loaded = OnnxModel(args.models / key, MODELS[key], args.threads)
            if key in ENCODERS and any(loaded.manifest["artifacts_sha256"][file] != digest
                                       for file, digest in corpus["tokenizer_sha256"][key].items()):
                raise ValueError(f"{key} tokenizer changed after chunking")
            models[key] = loaded
        if rerank:
            model = models["reranker"]
            # Validate every possible query/chunk pair, even when it misses the rerank window.
            longest_query = max((row["text"] for row in queries),
                                key=lambda text: len(model.tokenizer.encode(text, add_special_tokens=False)))
            longest_chunk = max(texts.values(),
                                key=lambda text: len(model.tokenizer.encode(text, add_special_tokens=False)))
            tokenize(model.tokenizer, model.model.limit, [longest_query], [longest_chunk])
        dimension = MODELS[encoder_key].dimension if encoder_key else None
        server = None
        if args.backend == "postgres":
            conn, server = PostgresSearch.connect(args.postgres_port)
        index_started = perf_counter()
        if conn is None:
            search = LaptopSearch(chunks, lexical=lexical, dimension=dimension)
        else:
            search = PostgresSearch(conn, chunks, lexical=lexical, dimension=dimension)
        if encoder_key:
            encoder = models[encoder_key]
            all_text = list(texts.values())
            search.embeddings(np.concatenate([
                encoder.predict(all_text[start:start + args.batch_size])
                for start in range(0, len(all_text), args.batch_size)
            ]))
        indexing = perf_counter() - index_started

        def rank(query):
            keywords = search.keyword(query, args.candidate_depth) if lexical else []
            if not encoder_key:
                return keywords
            vectors = search.vector(encoder.predict([query], query=True), args.candidate_depth)
            if not lexical:
                return vectors
            fused = fuse(keywords, vectors)
            if not rerank:
                return fused
            head = fused[:args.rerank_depth]
            reranker = models["reranker"]
            scores = {}
            for start in range(0, len(head), args.batch_size):
                group = head[start:start + args.batch_size]
                logits = reranker.predict([query] * len(group), pairs=[texts[chunk_id] for chunk_id in group])
                scores.update(zip(group, logits[:, 0], strict=True))
            # Preserve RRF order for ties and for the tail outside the rerank window.
            return sorted(head, key=scores.__getitem__, reverse=True) + fused[len(head):]

        first_started = perf_counter()
        rank(queries[0]["text"])
        first_finished = perf_counter()
        for row in queries[1:]:
            rank(row["text"])
        timings = []
        rankings = {}
        for _ in range(args.repeats):
            for row in queries:
                request_started = perf_counter()
                result = rank(row["text"])
                timings.append(1000 * (perf_counter() - request_started))
                if rankings.setdefault(row["id"], result) != result:
                    raise ValueError(f"Unstable rankings across repetitions for {row['id']}")
        # A separate sustained loop avoids timer quantization on a tiny lexical corpus.
        cpu_started = cpu_seconds(process)
        warm_started = perf_counter()
        cpu_queries = 0
        while perf_counter() - warm_started < CPU_SAMPLE_SECONDS:
            rank(queries[cpu_queries % len(queries)]["text"])
            cpu_queries += 1
        warm_seconds = perf_counter() - warm_started
        warm_cpu_seconds = cpu_seconds(process) - cpu_started
        per_query = {key: {"ranked_chunks": result, **score(result, chunk_docs, set(qrels["relevant"][key]))}
                     for key, result in rankings.items()}
        outcomes = list(per_query.values())
        peak_rss = max(peak_rss, process.memory_info().rss)
        return {
            "quality": {"hits_at_3": sum(row["hit_at_3"] for row in outcomes),
                        "hit_at_3": mean(row["hit_at_3"] for row in outcomes),
                        "recall_at_3": mean(row["recall_at_3"] for row in outcomes),
                        "mrr": mean(row["reciprocal_rank"] for row in outcomes)},
            "performance": {"p50_ms": percentile(timings, 0.50), "p95_ms": percentile(timings, 0.95),
                            "latency_samples": len(timings), "cold_start_s": first_finished - started,
                            "first_query_ms": 1000 * (first_finished - first_started),
                            "peak_sampled_worker_rss_bytes": peak_rss, "warm_worker_cpu_s": warm_cpu_seconds,
                            "warm_cpu_sample_wall_s": warm_seconds, "warm_cpu_sample_queries": cpu_queries,
                            "warm_worker_cpu_percent_one_core": 100 * warm_cpu_seconds / warm_seconds,
                            "index_s": indexing, "indexed_chunks_per_s": len(chunks) / indexing},
            "server": server, "models": {key: loaded.manifest for key, loaded in models.items()},
            "per_query": per_query,
        }
    finally:
        done.set()
        sampler.join()
        if conn is not None:
            conn.close()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--backend", choices=("postgres", "bm25"), required=True)
    parser.add_argument("--corpus", type=Path, default=LOCAL / "corpus.json")
    parser.add_argument("--queries", type=Path, default=QUERIES)
    parser.add_argument("--qrels", type=Path, default=QRELS)
    parser.add_argument("--models", type=Path, default=LOCAL / "models")
    parser.add_argument("--output", type=Path, default=LOCAL / "benchmark.json")
    parser.add_argument("--threads", type=int, default=4, choices=range(1, 5))
    parser.add_argument("--postgres-port", type=int, default=55432)
    parser.add_argument("--candidate-depth", type=int, default=20)
    parser.add_argument("--rerank-depth", type=int, default=12)
    parser.add_argument("--batch-size", type=int, default=8)
    parser.add_argument("--repeats", type=int, default=3)
    parser.add_argument("--keyword-only", action="store_true")
    parser.add_argument("--deployment-description", help="Describe a verified 4 vCPU, 8 GB CPU-only environment")
    parser.add_argument("--worker", choices=VARIANTS, help=argparse.SUPPRESS)
    args = parser.parse_args()
    if (not 1 <= args.postgres_port <= 65535 or not 1 <= args.batch_size or not 1 <= args.repeats
            or not 3 <= args.rerank_depth <= args.candidate_depth):
        parser.error("Expected positive batch size and repetitions, valid port, and 3 <= rerank depth <= candidate depth")
    if args.deployment_description and (args.backend != "postgres" or args.keyword_only):
        parser.error("A deployment run requires all variants and the PostgreSQL backend")
    if args.worker:
        print(json.dumps(run_worker(args), allow_nan=False))
        return

    import psutil

    corpus, queries, qrels = load_inputs(args.corpus, args.queries, args.qrels)
    env = {**os.environ, "OPENBLAS_NUM_THREADS": str(args.threads), "OMP_NUM_THREADS": str(args.threads),
           "MKL_NUM_THREADS": str(args.threads)}
    runs = {}
    for variant in ["keyword"] if args.keyword_only else VARIANTS:
        child = subprocess.run([sys.executable, __file__, *sys.argv[1:], "--worker", variant],
                               env=env, text=True, encoding="utf-8", stdout=subprocess.PIPE, check=True)
        runs[variant] = json.loads(child.stdout)
        print(f"{variant}: {runs[variant]['quality']['hits_at_3']}/{len(queries)} Hit@3")
    baseline = runs["keyword"]
    comparisons = {}
    for variant, run in runs.items():
        if variant != "keyword":
            comparisons[variant] = {
                "at_least_10_query_hits": run["quality"]["hits_at_3"] >= 10,
                "quality_at_least_keyword": {metric: run["quality"][metric] >= baseline["quality"][metric]
                                             for metric in ("hit_at_3", "recall_at_3", "mrr")},
                "latency_at_least_keyword": {metric: run["performance"][metric] <= baseline["performance"][metric]
                                             for metric in ("p50_ms", "p95_ms")},
            }
    write_json(args.output, {
        "corpus_status": corpus["status"], "qrels_status": qrels["status"],
        "measurement_profile": "declared_deployment_equivalent" if args.deployment_description else "preliminary_local",
        "deployment_description": args.deployment_description,
        "keyword_baseline": "postgresql_english_fts" if args.backend == "postgres" else "temporary_offline_bm25",
        "vector_backend": "pgvector_exact_cosine" if args.backend == "postgres" else "numpy_exact_cosine",
        "input_sha256": {name: sha256(getattr(args, name)) for name in ("corpus", "queries", "qrels")},
        "host": {"os": platform.platform(), "architecture": platform.machine(), "python": platform.python_version(),
                 "logical_cpus": psutil.cpu_count(), "ram_bytes": psutil.virtual_memory().total,
                 "packages": {name: version(name) for name in
                              (("psutil", "psycopg") if args.backend == "postgres" else ("psutil", "rank-bm25", "numpy"))}},
        "settings": {"rrf_k": RRF_K, "candidate_depth_chunks": args.candidate_depth,
                     "rerank_depth_chunks": args.rerank_depth, "ort_threads": args.threads,
                     "batch_size": args.batch_size, "repeats": args.repeats, "chunks": len(corpus["chunks"]),
                     "onnxruntime": version("onnxruntime") if not args.keyword_only else None},
        "scope": "Process memory and CPU cover each Python worker, including ONNX Runtime. PostgreSQL server is external.",
        "acceptance_comparisons": comparisons, "runs": runs,
    })
    print(f"Report -> {args.output}")


if __name__ == "__main__":
    main()
