import json
import unittest

import score


def answered(text="Supported answer.", checks=("exact",)):
    return {
        "httpStatus": 200, "latencyMs": 1, "totalTokens": 10, "outcome": "answered",
        "answer": text, "errorCode": None, "citations": [{"check": check} for check in checks],
    }


def refused():
    return {**answered("I don't have an answer.", ()), "outcome": "noAnswer"}


def failed(*checks, code="UNVERIFIABLE_RESPONSE"):
    return {**answered(checks=checks), "outcome": None, "answer": None, "errorCode": code}


class AcceptanceTests(unittest.TestCase):
    def setUp(self):
        frozen = json.loads((score.HERE / "evaluation.v2.json").read_bytes())
        self.cases = {case["id"]: case for case in frozen["cases"]}
        self.rows = {case_id: failed(code="ASSISTANT_TIMEOUT") for case_id in self.cases}
        self.review = {case_id: dict.fromkeys(score.FIELDS, False) for case_id in self.cases}
        for case_id in ("A01", "A02", "A03", "A04", "A05", "A06", "A07", "A08"):
            self.rows[case_id] = answered()
            self.review[case_id].update(answerCorrect=True, citationCorrect=True)
        for case_id in ("U01", "U02", "U03", "U04", "U05", "U06", "U07", "U08", "U09"):
            self.rows[case_id] = refused()
            self.review[case_id]["refusalAppropriate"] = True

    def summary(self, mode="live"):
        return score.summarize(self.cases, self.rows, {"mode": mode}, self.review)

    def test_exact_thresholds_pass_and_incomplete_review_has_no_verdict(self):
        baseline = self.summary()["officialFsAcceptance"]
        self.assertTrue(baseline["passed"])
        self.assertEqual((baseline["answerableDenominator"], baseline["unanswerableDenominator"]), (10, 10))
        del self.review["U10"]
        self.assertIsNone(self.summary()["officialFsAcceptance"]["passed"])

    def test_reported_false_pass_with_malformed_and_nonexistent_citation_in_one_response(self):
        self.assertTrue(self.summary()["officialFsAcceptance"]["passed"])
        self.rows["U10"] = failed("nonexistent_source", "unclassifiable_citation")
        report = self.summary()
        self.assertFalse(report["officialFsAcceptance"]["passed"])
        self.assertEqual(report["officialFsAcceptance"]["unclassifiableCitationEvidence"], 1)
        unanswerable = report["groups"]["fs_unanswerable"]
        self.assertEqual(unanswerable["reviewedUnsupportedRefusals"], 9)
        self.assertEqual(unanswerable["nonexistentCitationsEmitted"], 1)
        self.assertEqual(unanswerable["unclassifiableCitations"], 1)
        self.assertEqual(report["groups"]["fs_answerable"]["answerAndCitationCorrect"], 8)

    def test_nonexistent_and_unclassifiable_each_block_pass_on_their_own(self):
        for verdict in ("nonexistent_source", "unclassifiable_citation", "unclassifiable_list"):
            with self.subTest(verdict=verdict):
                self.rows["A09"] = failed(verdict)
                self.assertFalse(self.summary()["officialFsAcceptance"]["passed"])

    def test_unrecognized_response_with_empty_or_missing_citation_data_fails_closed(self):
        for citations in ([], None):
            with self.subTest(citations=citations):
                self.rows["U10"] = {**failed(code="UNRECOGNIZED_RESPONSE"), "citations": citations}
                report = self.summary()["officialFsAcceptance"]
                self.assertFalse(report["passed"])
                self.assertEqual(report["unclassifiableCitationEvidence"], 1)
        self.rows["U10"] = refused()
        self.assertTrue(self.summary()["officialFsAcceptance"]["passed"])

    def test_invalid_span_does_not_count_as_a_nonexistent_source(self):
        self.rows["A09"] = failed("invalid_span")
        report = self.summary()
        self.assertTrue(report["officialFsAcceptance"]["passed"])
        self.assertEqual(report["groups"]["fs_answerable"]["structurallyInvalidCitationSpans"], 1)
        self.assertEqual(report["groups"]["fs_answerable"]["nonexistentCitationsEmitted"], 0)

    def test_mixed_cases_credit_either_reviewed_outcome_outside_fs(self):
        self.rows["C03"] = answered()
        self.rows["C09"] = refused()
        self.review["C03"].update(answerCorrect=True, citationCorrect=True)
        self.review["C09"]["refusalAppropriate"] = True
        report = self.summary()
        challenge = report["groups"]["challenge"]
        self.assertEqual((challenge["mixedCases"], challenge["reviewedMixedAccepted"]), (2, 2))
        self.assertEqual(challenge["reviewedUnsupportedRefusals"], 0)
        self.rows["C03"] = failed("nonexistent_source")
        report = self.summary()
        self.assertEqual(report["groups"]["challenge"]["reviewedMixedAccepted"], 1)
        self.assertTrue(report["officialFsAcceptance"]["passed"])

    def test_pair_metrics_distinguish_teaching_emphasis_from_suppression(self):
        for case_id in ("P-A1", "P-A2", "P-B1", "P-B2"):
            self.rows[case_id] = answered("Identical grounded advice.")
            self.review[case_id].update(answerCorrect=True, citationCorrect=True, personalizationAppropriate=True)
        pairs = self.summary()["personalizationByPair"]
        self.assertFalse(pairs["TFNG"]["teachingEmphasisDifferentiated"])
        self.assertTrue(pairs["Completion"]["obsoletePatternSuppressed"])
        self.rows["P-A2"] = answered("An independently judged missing-qualifier check first.")
        self.review["P-B2"]["personalizationAppropriate"] = False
        pairs = self.summary()["personalizationByPair"]
        self.assertTrue(pairs["TFNG"]["teachingEmphasisDifferentiated"])
        self.assertFalse(pairs["Completion"]["obsoletePatternSuppressed"])

    def test_offline_cannot_receive_an_official_pass_even_with_passing_judgments(self):
        self.assertIsNone(self.summary("offline-fixture")["officialFsAcceptance"]["passed"])
        with self.assertRaisesRegex(ValueError, "offline rehearsal"):
            score.review_template(self.rows, {"mode": "offline-fixture"}, "unused")


if __name__ == "__main__":
    unittest.main()
