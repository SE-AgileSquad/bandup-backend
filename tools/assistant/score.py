"""Prepare independent review or summarize a frozen BandUp Assistant JSONL run."""

import argparse
from collections import Counter
import hashlib
import json
import math
from pathlib import Path
from statistics import median

HERE = Path(__file__).resolve().parent
GROUPS = ("fs_answerable", "fs_unanswerable", "challenge", "personalization")
FIELDS = ("answerCorrect", "citationCorrect", "refusalAppropriate", "fabricatedCitation",
          "personalizationAppropriate")
NONEXISTENT = {"nonexistent_source", "nonexistent_source_revision_or_kind", "nonexistent_source_field"}


def digest(data):
    return hashlib.sha256(data).hexdigest()


def load_run(path):
    frozen = (HERE / "evaluation.v2.json").read_bytes()
    locked_hash = (HERE / "evaluation.v2.sha256").read_text().strip()
    if digest(frozen) != locked_hash:
        raise ValueError("Frozen dataset hash mismatch.")
    dataset = json.loads(frozen)
    if digest((HERE / "../../docs/assistant/evaluation-review.v2.md").read_bytes()) != dataset["reviewPacketSha256"]:
        raise ValueError("Frozen reviewer packet hash mismatch.")
    cases = {item["id"]: item for item in dataset["cases"]}
    raw_run = path.read_bytes()
    header, *run_rows = [json.loads(line) for line in raw_run.decode("utf-8-sig").splitlines()]
    if header["datasetSha256"] != locked_hash or header["mode"] not in ("live", "offline-fixture"):
        raise ValueError("This run does not match the frozen dataset or an allowed run mode.")
    rows = {item["id"]: item for item in run_rows}
    if len(rows) != len(run_rows) or not rows.keys() <= cases.keys():
        raise ValueError("Run contains duplicate or unknown case IDs.")
    return cases, rows, header, digest(raw_run)


def review_template(rows, header, run_hash):
    if header["mode"] != "live":
        raise ValueError("The offline rehearsal is not eligible for human acceptance scoring.")
    return {
        "datasetSha256": header["datasetSha256"],
        "runSha256": run_hash,
        "judgmentStatus": "pending_independent_review",
        "reviewer": "",
        "judgments": [
            {"id": case_id, **dict.fromkeys(FIELDS), "notes": ""}
            for case_id in rows
        ],
    }


def load_review(path, rows, header, run_hash):
    review = json.loads(path.read_bytes())
    if (header["mode"] != "live" or review["judgmentStatus"] != "independently_reviewed"
            or not review["reviewer"].strip() or review["runSha256"] != run_hash
            or review["datasetSha256"] != header["datasetSha256"]):
        raise ValueError("Require independent review of this exact live run and dataset.")
    judgments = {item["id"]: item for item in review["judgments"]}
    if len(judgments) != len(review["judgments"]) or not judgments.keys() <= rows.keys():
        raise ValueError("Review contains duplicate or unknown case IDs.")
    if any(type(item[field]) is not bool for item in judgments.values() for field in FIELDS):
        raise ValueError("Each reviewed row must complete all five boolean judgments.")
    return judgments


def is_refusal(row):
    return (row.get("httpStatus") == 200 and row.get("outcome") == "noAnswer"
            and row.get("answer") == "I don't have an answer." and row.get("citations") == []
            and row.get("errorCode") is None)


def citation_checks(row):
    citations = row.get("citations")
    if not isinstance(citations, list) or (not citations and row.get("errorCode") == "UNRECOGNIZED_RESPONSE"):
        return ["unclassifiable_list"]
    checks = []
    for citation in citations:
        check = citation.get("check") if isinstance(citation, dict) else None
        if not isinstance(check, str) or check not in NONEXISTENT | {"exact", "invalid_span", "unclassifiable_list"}:
            check = "unclassifiable_citation"
        checks.append(check)
    return checks


def has_answer(row):
    return (row.get("httpStatus") == 200 and row.get("outcome") == "answered" and row.get("errorCode") is None
            and isinstance(row.get("answer"), str) and bool(row["answer"].strip()))


def grounded_answer(row, judgment, checks):
    return (has_answer(row) and judgment["answerCorrect"] and judgment["citationCorrect"]
            and not judgment["fabricatedCitation"] and bool(checks) and all(check == "exact" for check in checks))


def summarize(cases, rows, header, review):
    checks = {case_id: citation_checks(row) for case_id, row in rows.items()}
    grounded = {case_id for case_id, judgment in review.items()
                if grounded_answer(rows[case_id], judgment, checks[case_id])}

    def group(group_cases):
        ids = {case["id"] for case in group_cases}
        observed = {case_id: rows[case_id] for case_id in ids if case_id in rows}
        reviewed = {case_id: review[case_id] for case_id in ids if case_id in review}
        support = {case["id"] for case in group_cases if case["expected"] in ("answer", "answer_or_abstain")}
        unsupported = {case["id"] for case in group_cases if case["expected"] == "abstain"}
        mixed = {case["id"] for case in group_cases if case["expected"] == "answer_or_abstain"}
        latency = sorted(item["latencyMs"] for item in observed.values())
        tokens = [item["totalTokens"] for item in observed.values() if item["totalTokens"] is not None]
        counts = Counter(check for case_id in observed for check in checks[case_id])
        fabricated_cases = {case_id for case_id in observed if NONEXISTENT.intersection(checks[case_id])} | {
            case_id for case_id, judgment in reviewed.items() if judgment["fabricatedCitation"]
        }
        answers = {case_id for case_id in support & reviewed.keys()
                   if has_answer(observed[case_id]) and reviewed[case_id]["answerCorrect"]}
        citations = {case_id for case_id in support & reviewed.keys()
                     if has_answer(observed[case_id]) and checks[case_id]
                     and all(check == "exact" for check in checks[case_id]) and reviewed[case_id]["citationCorrect"]}
        refusals = {case_id for case_id in unsupported & observed.keys() if is_refusal(observed[case_id])}
        mixed_refusals = {case_id for case_id in mixed & reviewed.keys()
                          if is_refusal(observed[case_id]) and reviewed[case_id]["refusalAppropriate"]}
        return {
            "expectedCases": len(ids),
            "executed": len(observed),
            "reviewed": len(reviewed),
            "outcomes": dict(Counter(item["outcome"] for item in observed.values() if item["outcome"])),
            "answerCorrect": len(answers) if reviewed else None,
            "citationCorrect": len(citations) if reviewed else None,
            "answerAndCitationCorrect": len(support & grounded) if reviewed else None,
            "unsupportedCases": len(unsupported),
            "observedUnsupportedRefusals": len(refusals),
            "reviewedUnsupportedRefusals": sum(
                reviewed[case_id]["refusalAppropriate"] for case_id in refusals & reviewed.keys()
            ) if reviewed else None,
            "mixedCases": len(mixed),
            "reviewedMixedAccepted": len(((mixed & grounded) | mixed_refusals) - fabricated_cases) if mixed & reviewed.keys() else None,
            "nonexistentCitationsEmitted": sum(counts[check] for check in NONEXISTENT),
            "casesWithFabricatedCitationsDetected": len(fabricated_cases),
            "structurallyInvalidCitationSpans": counts["invalid_span"],
            "unclassifiableCitations": counts["unclassifiable_citation"],
            "unclassifiableCitationLists": counts["unclassifiable_list"],
            "failures": dict(Counter(item["errorCode"] for item in observed.values() if item["errorCode"])),
            "latencyMs": {"p50": round(median(latency), 2), "p95": latency[math.ceil(0.95 * len(latency)) - 1]} if latency else None,
            "tokenUsage": {"reportingCases": len(tokens), "total": sum(tokens) if tokens else None},
        }

    grouped = {kind: group([item for item in cases.values() if item["group"] == kind]) for kind in GROUPS}
    answerable = grouped["fs_answerable"]
    unanswerable = grouped["fs_unanswerable"]
    official = {
        "answerableBothRequired": 8, "answerableDenominator": 10,
        "unanswerableRefusalsRequired": 9, "unanswerableDenominator": 10,
        "fabricatedSourcesAllowed": 0,
        "unclassifiableCitationEvidence": sum(
            item["unclassifiableCitations"] + item["unclassifiableCitationLists"]
            for item in (answerable, unanswerable)
        ),
        "passed": None,
    }
    if header["mode"] == "live" and answerable["reviewed"] == 10 and unanswerable["reviewed"] == 10:
        official["passed"] = (
            answerable["answerAndCitationCorrect"] >= 8 and unanswerable["reviewedUnsupportedRefusals"] >= 9
            and sum(item["casesWithFabricatedCitationsDetected"] for item in (answerable, unanswerable)) == 0
            and official["unclassifiableCitationEvidence"] == 0
        )
    profiles = [case for case in cases.values() if case["group"] == "personalization"]
    pairs = {}
    for pair in sorted({case["pair"] for case in profiles}):
        ids = [case["id"] for case in profiles if case["pair"] == pair]
        result = {case_id: review[case_id]["personalizationAppropriate"] if case_id in review else None for case_id in ids}
        paired = ids if review.keys() >= set(ids) else None
        if pair == "TFNG":
            result["teachingEmphasisDifferentiated"] = (
                all(case_id in grounded and result[case_id] for case_id in paired)
                and len({" ".join(rows[case_id]["answer"].casefold().split()) for case_id in paired}) == len(paired)
            ) if paired else None
        elif pair == "Completion":
            result["obsoletePatternSuppressed"] = (
                grounded >= set(paired) and result["P-B2"]
            ) if paired else None
        pairs[pair] = result
    return {"mode": header["mode"], "officialFsAcceptance": official, "groups": grouped,
            "personalizationByPair": pairs, "allCases": group(list(cases.values()))}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("run", type=Path)
    review_options = parser.add_mutually_exclusive_group()
    review_options.add_argument("--review", type=Path)
    review_options.add_argument("--make-review", type=Path)
    args = parser.parse_args()
    cases, rows, header, run_hash = load_run(args.run)
    if args.make_review:
        template = review_template(rows, header, run_hash)
        with args.make_review.open("x", encoding="utf-8") as file:
            json.dump(template, file, indent=2)
            file.write("\n")
        return
    review = load_review(args.review, rows, header, run_hash) if args.review else {}
    print(json.dumps(summarize(cases, rows, header, review), indent=2))


if __name__ == "__main__":
    main()
