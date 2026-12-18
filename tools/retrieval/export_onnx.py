"""Export and parity-check the three pinned local CPU models."""

import argparse
import shutil
import tempfile
from dataclasses import asdict
from importlib.metadata import version
from pathlib import Path

from models import INPUTS, LOCAL, MODELS, OPSET, TOKENIZER_FILES, OnnxModel, cache_home, checked_output
from models import read_json, sha256, source_snapshot, tokenize, tokenizer_from, verify_bundle, write_json


def check_source_contract(source, model):
    config = read_json(source / "config.json")
    if config["max_position_embeddings"] < model.limit or config["model_type"] != "bert":
        raise ValueError(f"Unexpected model architecture at {source}")
    if model.pooling == "logit":
        if (config["num_hidden_layers"] != 6 or len(config["id2label"]) != 1
                or config["sbert_ce_default_activation_function"] != "torch.nn.modules.linear.Identity"):
            raise ValueError("Expected the six-layer MS MARCO model with one raw score")
    else:
        pooling = read_json(source / "1_Pooling" / "config.json")
        if (read_json(source / "sentence_bert_config.json")["max_seq_length"] != model.limit
                or config["hidden_size"] != model.dimension
                or pooling["word_embedding_dimension"] != model.dimension
                or {key for key, value in pooling.items() if key.startswith("pooling_mode_") and value}
                != {f"pooling_mode_{'cls_token' if model.pooling == 'cls' else 'mean_tokens'}"}):
            raise ValueError(f"Unexpected pooling or sequence length at {source}")


def export(source, output, model, threads):
    import numpy as np
    import onnx
    import onnxruntime as ort
    import torch
    from torch import nn
    from transformers import AutoModel, AutoModelForSequenceClassification

    check_source_contract(source, model)
    torch.set_num_threads(threads)
    classifier = model.pooling == "logit"
    loader = AutoModelForSequenceClassification if classifier else AutoModel
    original = loader.from_pretrained(source, local_files_only=True, trust_remote_code=False,
                                      use_safetensors=True, attn_implementation="eager").to("cpu").eval()
    tokenizer = tokenizer_from(source)

    class Graph(nn.Module):
        def __init__(self):
            super().__init__()
            self.original = original

        def forward(self, input_ids, attention_mask, token_type_ids):
            state = self.original(input_ids=input_ids, attention_mask=attention_mask, token_type_ids=token_type_ids)
            if classifier:
                return state.logits
            tokens = state.last_hidden_state
            if model.pooling == "cls":
                pooled = tokens[:, 0]
            else:
                mask = attention_mask.unsqueeze(-1).to(tokens.dtype)
                pooled = (tokens * mask).sum(1) / mask.sum(1).clamp(min=1e-9)
            return nn.functional.normalize(pooled, p=2, dim=1)

    query = "Why did the researchers move the work to sunnier hours?"
    # Mixed lengths exercise masking; the long case reaches near the corpus token cap.
    passage = "The workshop stored surplus electricity. " * 27
    if classifier:
        cases = [([query, "What did the group study?"], [passage, "The group studied pairs of words."]),
                 ([query], ["A navigation activity used landmarks."])]
    else:
        cases = [([model.query_prefix + query, passage, "A navigation activity used landmarks."], None),
                 (["The group studied pairs of words."], None)]
    graph_path = output / "model.onnx"
    first = tokenize(tokenizer, model.limit, *cases[0])
    with torch.inference_mode():
        torch.onnx.export(
            Graph().eval(), tuple(torch.from_numpy(first[name]) for name in INPUTS), str(graph_path),
            input_names=list(INPUTS), output_names=["result"], opset_version=OPSET, dynamo=False,
            dynamic_axes={**{name: {0: "batch", 1: "sequence"} for name in INPUTS}, "result": {0: "batch"}},
        )
    onnx.checker.check_model(str(graph_path))
    options = ort.SessionOptions()
    options.intra_op_num_threads = threads
    options.inter_op_num_threads = 1
    session = ort.InferenceSession(str(graph_path), options, providers=["CPUExecutionProvider"])
    tolerance = 3e-4 if classifier else 3e-5
    errors = []
    for texts, pairs in cases:
        batch = tokenize(tokenizer, model.limit, texts, pairs)
        feed = {name: batch[name] for name in INPUTS}
        with torch.inference_mode():
            native = original(**{name: torch.from_numpy(value) for name, value in feed.items()})
        # Derive the reference independently of the exported pooling graph.
        if classifier:
            expected = native.logits.numpy()
        else:
            tokens = native.last_hidden_state.numpy()
            if model.pooling == "cls":
                pooled = tokens[:, 0]
            else:
                pooled = np.stack([row[mask.astype(bool)].mean(0)
                                   for row, mask in zip(tokens, batch["attention_mask"], strict=True)])
            expected = pooled / np.linalg.norm(pooled, axis=1, keepdims=True)
        actual = checked_output(session.run(None, feed)[0], len(texts), model)
        errors.append(float(np.max(np.abs(actual - expected))))
        np.testing.assert_allclose(actual, expected, rtol=0, atol=tolerance)
    tokenizer_files = ("config.json", *TOKENIZER_FILES)
    for file in tokenizer_files:
        shutil.copyfile(source / file, output / file)
    sources = [*tokenizer_files, "model.safetensors"]
    if not classifier:
        sources.extend(("sentence_bert_config.json", "1_Pooling/config.json"))
    write_json(output / "manifest.json", {
        "model": asdict(model), "opset": OPSET, "provider": "CPUExecutionProvider",
        "source_sha256": {file: sha256(source / file) for file in sources},
        "artifacts_sha256": {file: sha256(output / file) for file in ("model.onnx", *tokenizer_files)},
        "versions": {package: version(package) for package in
                     ("torch", "transformers", "tokenizers", "numpy", "onnx", "onnxruntime", "safetensors")},
        "parity": {"status": "passed", "test_batches": len(cases), "absolute_tolerance": tolerance,
                   "max_absolute_error": max(errors)},
    })
    # Also validate the published input contract and copied tokenizer via the runtime entry point.
    runtime = OnnxModel(output, model, threads)
    if classifier:
        runtime.predict([query], pairs=[passage])
    else:
        runtime.predict([query], query=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--hf-cache", type=Path, default=cache_home())
    parser.add_argument("--output", type=Path, default=LOCAL / "models")
    parser.add_argument("--threads", type=int, default=4, choices=range(1, 5))
    args = parser.parse_args()
    args.output.mkdir(parents=True, exist_ok=True)
    for key, model in MODELS.items():
        destination = args.output / key
        if destination.exists():
            verify_bundle(destination, model)
            print(f"{key}: verified existing bundle {destination}")
            continue
        source = source_snapshot(args.hf_cache, model, weights=True)
        with tempfile.TemporaryDirectory(dir=args.output) as scratch:
            pending = Path(scratch) / key
            pending.mkdir()
            export(source, pending, model, args.threads)
            pending.rename(destination)
        print(f"{key}: CPU parity passed, bundle at {destination}")


if __name__ == "__main__":
    main()
