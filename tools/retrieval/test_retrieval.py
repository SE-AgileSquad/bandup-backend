import tempfile
import unittest
from dataclasses import asdict
from pathlib import Path

import numpy as np
from tokenizers import Tokenizer
from tokenizers.models import WordPiece
from tokenizers.pre_tokenizers import Whitespace
from tokenizers.processors import TemplateProcessing
from transformers import PreTrainedTokenizerFast

from benchmark import QRELS, QUERIES, percentile, score
from corpus import INSTRUCTION_PARAGRAPHS, MAXIMUM, chunk_text, project
from models import MODELS, OPSET, TOKENIZER_FILES, checked_output, read_json, sha256, tokenize, verify_bundle, write_json
from search import LaptopSearch, fuse


def fixture_pack():
    passages = [{"ref": f"P{i:02}", "title": f"Passage {i}", "body": "Public text.",
                 "sourceNote": "PRIVATE", "questions": [{"correctAnswer": "PRIVATE"}]} for i in range(1, 7)]
    lessons = []
    for ref, count in INSTRUCTION_PARAGRAPHS.items():
        paragraphs = ["Teaching text."] * count + ["Self-check: PRIVATE", "Answers: PRIVATE"]
        lessons.append({"ref": ref, "title": "Lesson", "body": "\r\n\r\n".join(paragraphs),
                        "examples": [{"sortOrder": i, "evidenceSentence": "Example.", "paraphrase": "Rewording.",
                                      "explanation": "PRIVATE"} for i in range(1, 6)]})
    return {"packId": "bandup-reading-core-v1", "language": "en", "passages": passages, "lessons": lessons,
            "paraphraseExercises": [{"exerciseExplanation": "PRIVATE"}]}


def tiny_tokenizer():
    vocab = {"[PAD]": 0, "[UNK]": 1, "[CLS]": 2, "[SEP]": 3, "word": 4}
    backend = Tokenizer(WordPiece(vocab, unk_token="[UNK]"))
    backend.pre_tokenizer = Whitespace()
    backend.post_processor = TemplateProcessing(single="[CLS] $A [SEP]", pair="[CLS] $A [SEP] $B:1 [SEP]:1",
                                                special_tokens=[("[CLS]", 2), ("[SEP]", 3)])
    return PreTrainedTokenizerFast(tokenizer_object=backend, pad_token="[PAD]", model_max_length=8)


class CorpusTests(unittest.TestCase):
    def test_only_allowlisted_text_enters_the_corpus(self):
        documents = project(fixture_pack())
        self.assertEqual(len(documents), 36)
        self.assertIn(("L1-E01", "lesson_example", "", "Example.\nRewording."), documents)
        self.assertNotIn("PRIVATE", str(documents))
        qrels = read_json(QRELS)
        queries = read_json(QUERIES)
        self.assertEqual(len(queries), 15)
        self.assertEqual({query["id"] for query in queries}, set(qrels["relevant"]))
        self.assertTrue(all(set(ids) <= {doc[0] for doc in documents} for ids in qrels["relevant"].values()))
        self.assertEqual(qrels["status"], "proposed_pending_human_review")

    def test_lesson_boundary_change_fails_closed(self):
        pack = fixture_pack()
        pack["lessons"][0]["body"] = "Answers: PRIVATE\n\n" + pack["lessons"][0]["body"]
        with self.assertRaisesRegex(ValueError, "review boundary"):
            project(pack)

    def test_chunker_enforces_both_caps_including_titles(self):
        def count(text):
            return {"bge": len(text.split()) + 2, "minilm": 2 * len(text.split()) + 2}

        sentence = "word " * 44 + "word."
        chunks = chunk_text("Title", " ".join([sentence] * 4), count)
        self.assertEqual(len(chunks), 2)
        self.assertTrue(all(text.startswith("Title\n\n") for text, _ in chunks))
        self.assertTrue(all(max(counts.values()) <= MAXIMUM for _, counts in chunks))
        self.assertEqual(" ".join(text.split("\n\n")[1] for text, _ in chunks), " ".join([sentence] * 4))
        with self.assertRaisesRegex(ValueError, "sentence exceeds"):
            chunk_text("Title", "word " * MAXIMUM, count)


class ModelTests(unittest.TestCase):
    def test_no_truncation_for_padded_text_or_pairs(self):
        tokenizer = tiny_tokenizer()
        batch = tokenize(tokenizer, 8, ["word", "word word word"])
        self.assertEqual(batch["attention_mask"].sum(axis=1).tolist(), [3, 5])
        with self.assertRaisesRegex(ValueError, "9 tokens"):
            tokenize(tokenizer, 8, ["word word word"], ["word word word"])
        with self.assertRaisesRegex(ValueError, "9 tokens"):
            tokenize(tokenizer, 8, ["word " * 7])

    def test_invalid_dimension_and_normalization_are_rejected(self):
        with self.assertRaisesRegex(ValueError, "dimensions"):
            checked_output(np.zeros((1, 384), dtype=np.float32), 1, MODELS["bge"])
        with self.assertRaisesRegex(ValueError, "unit-normalized"):
            checked_output(np.zeros((1, 768), dtype=np.float32), 1, MODELS["bge"])

    def test_artifact_tampering_is_rejected(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            artifacts = {}
            for name in ("config.json", *TOKENIZER_FILES, "model.onnx"):
                (root / name).write_bytes(b"fixture")
                artifacts[name] = sha256(root / name)
            write_json(root / "manifest.json", {"model": asdict(MODELS["minilm"]), "opset": OPSET,
                       "parity": {"status": "passed"}, "artifacts_sha256": artifacts})
            verify_bundle(root, MODELS["minilm"])
            (root / "model.onnx").write_bytes(b"changed")
            with self.assertRaisesRegex(ValueError, "checksum mismatch"):
                verify_bundle(root, MODELS["minilm"])


class SearchTests(unittest.TestCase):
    def test_exact_cosine_and_ties(self):
        chunks = [{"id": name} for name in ("c", "a", "b")]
        search = LaptopSearch(chunks, lexical=False, dimension=2)
        search.embeddings(np.array([[0, 1], [1, 0], [1, 0]], dtype=np.float32))
        self.assertEqual(search.vector(np.array([[1, 0]], dtype=np.float32), 3), ["a", "b", "c"])
        with self.assertRaisesRegex(ValueError, "dimensional vectors"):
            search.vector(np.array([[1, 0, 0]], dtype=np.float32), 3)

    def test_rrf_and_document_level_scoring(self):
        self.assertEqual(fuse(["b", "c"], ["a", "c"]), ["c", "a", "b"])
        chunks = {"a1": "a", "a2": "a", "b1": "b", "c1": "c", "d1": "d"}
        metrics = score(["a1", "a2", "b1", "c1", "d1"], chunks, {"b", "d"})
        self.assertEqual(metrics, {"hit_at_3": 1, "recall_at_3": 0.5, "reciprocal_rank": 0.5,
                                   "ranked_documents": ["a", "b", "c", "d"]})
        self.assertEqual(score([], chunks, {"b"})["reciprocal_rank"], 0)
        self.assertEqual(percentile(list(range(1, 21)), 0.95), 19)


if __name__ == "__main__":
    unittest.main()
