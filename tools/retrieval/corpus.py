"""Build the unapproved experimental Reading corpus from the local authoring pack."""

import argparse
import re
from pathlib import Path

from models import ENCODERS, HERE, LOCAL, MODELS, TOKENIZER_FILES, cache_home, read_json, sha256
from models import source_snapshot, tokenizer_from, write_json

SOURCE = (HERE.parents[1] / "local-reference" / "reading-content-v1"
          / "BandUp-Reading-Content-v1" / "content.json")
SOURCE_SHA256 = "b73ba07066058e88e2ec8cf6232da0cefa5c8fe7d1b7ed6378e25cb3c3d617d2"
STATUS = "unapproved_experimental_local_only"
TARGET = 180
MAXIMUM = 220
EXPECTED = {"passage": 6, "lesson": 5, "lesson_example": 25}

# Each explicitly reviewed lesson prefix ends immediately before its self-check.
INSTRUCTION_PARAGRAPHS = {"L1": 3, "L2": 4, "L3": 3, "L4": 3, "L5": 3}


def project(pack):
    """Allowlist passages' ref/title/body, lesson teaching prefixes, and worked pairs."""
    if (pack["packId"], pack["language"]) != ("bandup-reading-core-v1", "en"):
        raise ValueError("Expected the English Reading Core v1 pack")
    passages = pack["passages"]
    lessons = pack["lessons"]
    if {item["ref"] for item in passages} != {f"P{i:02}" for i in range(1, 7)}:
        raise ValueError("Unexpected passage inventory")
    if {item["ref"] for item in lessons} != set(INSTRUCTION_PARAGRAPHS):
        raise ValueError("Unexpected lesson inventory")
    documents = []
    for passage in passages:
        documents.append((passage["ref"], "passage", passage["title"], passage["body"]))
    for lesson in lessons:
        ref = lesson["ref"]
        paragraphs = re.split(r"\r?\n\s*\r?\n", lesson["body"])
        count = INSTRUCTION_PARAGRAPHS[ref]
        if (len(paragraphs) <= count or not paragraphs[count].startswith("Self-check")
                or any(re.search(r"self-check|answers\s*:", p, re.I) for p in paragraphs[:count])):
            raise ValueError(f"{ref} review boundary has changed")
        documents.append((ref, "lesson", lesson["title"], "\n\n".join(paragraphs[:count])))
        examples = lesson["examples"]
        if sorted(example["sortOrder"] for example in examples) != list(range(1, 6)):
            raise ValueError(f"Unexpected example inventory in {ref}")
        for example in examples:
            doc_id = f"{ref}-E{example['sortOrder']:02}"
            # These are paired teaching examples, separate from graded prompts and answer keys.
            body = example["evidenceSentence"] + "\n" + example["paraphrase"]
            documents.append((doc_id, "lesson_example", "", body))
    if len({doc[0] for doc in documents}) != sum(EXPECTED.values()) or len(documents) != sum(EXPECTED.values()):
        raise ValueError("Unexpected or duplicate document IDs")
    return sorted(documents)


def chunk_text(title, body, count_tokens):
    """Choose contiguous sentence spans closest to target across both tokenizers."""
    sentences = re.split(r"(?<=[.!?])\s+", " ".join(body.split()))
    if not body.strip():
        raise ValueError("Empty document body")
    best = {len(sentences): (0, [])}
    for start in range(len(sentences) - 1, -1, -1):
        for end in range(start + 1, len(sentences) + 1):
            text = (title + "\n\n" if title else "") + " ".join(sentences[start:end])
            counts = count_tokens(text)
            if max(counts.values()) > MAXIMUM:
                # WordPiece token counts grow when complete space-separated sentences are appended.
                break
            if end in best:
                tail_cost, tail = best[end]
                cost = tail_cost + sum((TARGET - length) ** 2 for length in counts.values())
                if start not in best or cost < best[start][0]:
                    best[start] = (cost, [(text, counts), *tail])
    if 0 not in best:
        raise ValueError("A full sentence exceeds the token cap; review the chunk boundaries")
    return best[0][1]


def prepare(source, cache, output):
    digest = sha256(source)
    if digest != SOURCE_SHA256:
        raise ValueError("Reading Core manifest hash changed; review the field allowlist and lesson boundaries")
    documents = project(read_json(source))
    paths = {key: source_snapshot(cache, MODELS[key]) for key in ENCODERS}
    tokenizers = {key: tokenizer_from(path) for key, path in paths.items()}

    def count_tokens(text):
        return {key: len(tokenizer.encode(text, add_special_tokens=True, truncation=False, verbose=False))
                for key, tokenizer in tokenizers.items()}

    chunks = []
    for doc_id, kind, title, body in documents:
        for ordinal, (text, counts) in enumerate(chunk_text(title, body, count_tokens), 1):
            chunks.append({"id": f"{doc_id}-{ordinal:02}", "document_id": doc_id,
                           "kind": kind, "text": text, "tokens": counts})
    data = {"status": STATUS, "source_sha256": digest, "inventory": EXPECTED,
            "token_target": TARGET, "token_maximum": MAXIMUM,
            "tokenizer_sha256": {key: {file: sha256(path / file) for file in ("config.json", *TOKENIZER_FILES)}
                                 for key, path in paths.items()}, "chunks": chunks}
    write_json(output, data)
    return data


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source", type=Path, default=SOURCE)
    parser.add_argument("--hf-cache", type=Path, default=cache_home())
    parser.add_argument("--output", type=Path, default=LOCAL / "corpus.json")
    args = parser.parse_args()
    data = prepare(args.source, args.hf_cache, args.output)
    print(f"{STATUS}: {sum(EXPECTED.values())} documents, {len(data['chunks'])} chunks -> {args.output}")


if __name__ == "__main__":
    main()
