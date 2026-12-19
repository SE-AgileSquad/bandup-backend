"""Pinned local snapshots and the shared CPU tokenizer/inference contract."""

import hashlib
import json
import os
from dataclasses import asdict, dataclass
from pathlib import Path

os.environ.update(HF_HUB_OFFLINE="1", TRANSFORMERS_OFFLINE="1", TOKENIZERS_PARALLELISM="false")

HERE = Path(__file__).resolve().parent
LOCAL = HERE / ".local"
TOKENIZER_FILES = ("tokenizer.json", "tokenizer_config.json", "special_tokens_map.json", "vocab.txt")
INPUTS = ("input_ids", "attention_mask", "token_type_ids")
OPSET = 17


@dataclass(frozen=True)
class Model:
    repo: str
    revision: str
    limit: int
    dimension: int
    pooling: str
    query_prefix: str = ""


MODELS = {
    "bge": Model("BAAI/bge-base-en-v1.5", "a5beb1e3e68b9ab74eb54cfd186867f64f240e1a",
                 512, 768, "cls", "Represent this sentence for searching relevant passages: "),
    "minilm": Model("sentence-transformers/all-MiniLM-L6-v2", "1110a243fdf4706b3f48f1d95db1a4f5529b4d41",
                    256, 384, "mean"),
    # This is the canonical cache ID (MiniLM-L-6), with six layers and one logit.
    "reranker": Model("cross-encoder/ms-marco-MiniLM-L-6-v2", "c5ee24cb16019beea0893ab7796b1df96625c6b8",
                      512, 1, "logit"),
}
ENCODERS = ("bge", "minilm")


def cache_home():
    if "HF_HUB_CACHE" in os.environ:
        return Path(os.environ["HF_HUB_CACHE"])
    if "HUGGINGFACE_HUB_CACHE" in os.environ:
        return Path(os.environ["HUGGINGFACE_HUB_CACHE"])
    base = Path(os.environ.get("XDG_CACHE_HOME", Path.home() / ".cache")) / "huggingface"
    return Path(os.environ.get("HF_HOME", base)) / "hub"


def source_snapshot(cache, model, *, weights=False):
    root = cache / ("models--" + model.repo.replace("/", "--")) / "snapshots" / model.revision
    required = ["config.json", *TOKENIZER_FILES]
    if weights:
        required.append("model.safetensors")
        if model.pooling != "logit":
            required.extend(("sentence_bert_config.json", "1_Pooling/config.json"))
    missing = [file for file in required if not (root / file).is_file()]
    if missing:
        raise ValueError(f"{root} is missing {', '.join(missing)}; no download was attempted")
    return root


def sha256(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def read_json(path):
    return json.loads(path.read_bytes())


def write_json(path, data):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(data, ensure_ascii=False, indent=2) + "\n", encoding="utf-8", newline="\n")


def tokenizer_from(path):
    from transformers import AutoTokenizer

    tokenizer = AutoTokenizer.from_pretrained(path, local_files_only=True, trust_remote_code=False, use_fast=True)
    if not tokenizer.is_fast or tokenizer.padding_side != "right":
        raise ValueError(f"Expected a fast right-padding tokenizer at {path}")
    return tokenizer


def tokenize(tokenizer, limit, texts, pairs=None):
    if not texts or (pairs is not None and len(texts) != len(pairs)):
        raise ValueError("Expected a nonempty batch with aligned text pairs")
    batch = tokenizer(texts, text_pair=pairs, truncation=False, padding=True, return_tensors="np", verbose=False)
    for row, length in enumerate(batch["attention_mask"].sum(axis=1)):
        if length > limit:
            raise ValueError(f"Tokenizer batch row {row} has {length} tokens including specials; limit {limit}")
    return batch


def checked_output(output, rows, model):
    import numpy as np

    if output.dtype != np.float32 or output.shape != (rows, model.dimension) or not np.isfinite(output).all():
        raise ValueError(f"{model.repo}: invalid output dtype, dimensions or values: {output.shape}, {output.dtype}")
    if model.pooling != "logit" and not np.allclose(np.linalg.norm(output, axis=1), 1, atol=1e-5, rtol=0):
        raise ValueError(f"{model.repo}: expected unit-normalized embeddings")
    return output


def verify_bundle(root, model):
    manifest = read_json(root / "manifest.json")
    expected = {"model.onnx", "config.json", *TOKENIZER_FILES}
    if (manifest["model"] != asdict(model) or manifest["opset"] != OPSET
            or manifest["parity"]["status"] != "passed" or set(manifest["artifacts_sha256"]) != expected):
        raise ValueError(f"Incompatible or unverified bundle at {root}")
    for file, digest in manifest["artifacts_sha256"].items():
        if sha256(root / file) != digest:
            raise ValueError(f"Artifact checksum mismatch: {root / file}")
    return manifest


class OnnxModel:
    def __init__(self, path, model, threads):
        import onnxruntime as ort

        self.manifest = verify_bundle(path, model)
        self.model = model
        self.tokenizer = tokenizer_from(path)
        options = ort.SessionOptions()
        options.intra_op_num_threads = threads
        options.inter_op_num_threads = 1
        self.session = ort.InferenceSession(str(path / "model.onnx"), options, providers=["CPUExecutionProvider"])
        if (self.session.get_providers() != ["CPUExecutionProvider"]
                or {item.name for item in self.session.get_inputs()} != set(INPUTS)
                or len(self.session.get_outputs()) != 1
                or self.session.get_outputs()[0].shape[-1] != model.dimension):
            raise ValueError(f"Unexpected ONNX signature or provider for {model.repo}")

    def predict(self, texts, *, query=False, pairs=None):
        if (pairs is not None) != (self.model.pooling == "logit") or (query and pairs is not None):
            raise ValueError("Encoders take single texts and the reranker takes raw query/chunk pairs")
        if query:
            texts = [self.model.query_prefix + text for text in texts]
        batch = tokenize(self.tokenizer, self.model.limit, texts, pairs)
        output, = self.session.run(None, {name: batch[name] for name in INPUTS})
        return checked_output(output, len(texts), self.model)
