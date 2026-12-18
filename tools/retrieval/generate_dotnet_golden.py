"""Generate synthetic .NET parity fixtures from the existing offline ONNX reference."""

import argparse
import json
from pathlib import Path

from models import INPUTS, LOCAL, MODELS, OnnxModel, tokenize


def fixture(name, texts, pairs=None, *, case=None):
    spec = MODELS[name]
    reference = OnnxModel(LOCAL / "models" / name, spec, threads=1)
    batch = tokenize(reference.tokenizer, spec.limit, texts, pairs)
    output = reference.predict(texts, pairs=pairs)
    result = {
        "model": name,
        "revision": spec.revision,
        "texts": texts,
        "pairs": pairs,
        "tokens": {key: batch[key].tolist() for key in INPUTS},
        "output": output.tolist(),
        "cosines": (output @ output.T).tolist() if pairs is None else None,
    }
    if case is not None:
        result["case"] = case

    overlength = ["reading " * (spec.limit - 1)]
    try:
        reference.predict(overlength, pairs=[""] if pairs is not None else None)
    except ValueError as error:
        if "tokens including specials" not in str(error):
            raise
    else:
        raise AssertionError(f"{name}: reference silently accepted overlength input")
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", required=True, type=Path)
    args = parser.parse_args()
    fixtures = [
        fixture("minilm", ["", "Find the main idea.", "What’s the Café’s [MASK] clue?",
                           "A reworded clue: find the central idea!", "z" * 101, "reading " * 254]),
        fixture("reranker", ["What’s the main idea?", "What’s the main idea?", "", "reading " * 508],
                ["Find the central point of the paragraph.", "A trout swims in a river.", "", "reading"]),
    ]
    unicode_texts = [
        "cat\u0378dog",
        "cat\u0378dog " + "reading " * 253,
        "Zoë met Jose\u0301, Nguyễn, محمد, Μαρία, and 李𠀀.",
        "cat\u0000dog\u200d!\u2028[PAD]\u00a0read\u2007it\tquietly\u0085now.",
        "cat\ufffedog and cat\U0002b820dog and cat\U0002b920dog — “hello” 🧪.",
    ]
    fixtures.extend([
        fixture("minilm", unicode_texts, case="unicode"),
        fixture("reranker", unicode_texts, ["Café.", "", "Names?", "Whitespace.", "Symbols."], case="unicode"),
    ])
    # One independently reproducible batch per line keeps the generated numeric data compact.
    args.output.write_text("".join(json.dumps(item, separators=(",", ":"), allow_nan=False) + "\n"
                                   for item in fixtures), encoding="utf-8", newline="\n")


if __name__ == "__main__":
    main()
