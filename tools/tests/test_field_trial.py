import json
import tempfile
import unittest
from pathlib import Path

from tools.test_unity import maintenance_cost, verify_field


class FieldTrialTests(unittest.TestCase):
    def setUp(self):
        labels = {"ready": ["clean", "unrelated", "late"], "review": ["stale"],
                  "invalid": ["partial", "anchor", "uv", "faces", "refusal", "throw"]}
        self.rows = [dict(arm=arm, case=case, decision=decision, ms=0.5,
                          applied=(case != "late") if decision == "ready" else None)
                     for arm in ("checked", "native")
                     for decision, cases in labels.items() for case in cases]

    def test_complete_pairs_required(self):
        totals = verify_field(self.rows)
        for arm in ("native", "checked"):
            self.assertEqual(totals[arm], {"review": 1, "invalid": 6, "applied": 2, "stale_at_apply": 1})
        for rows in (self.rows[:-1], self.rows[1:] + self.rows[1:2]):
            with self.assertRaises(ValueError):
                verify_field(rows)

    def test_late_refusal_is_distinct_from_review_and_success(self):
        for case, value in (("late", True), ("late", None), ("clean", False), ("stale", True),
                            ("partial", False), ("unrelated", 1)):
            with self.subTest(case=case), self.assertRaises(ValueError):
                verify_field([dict(c, applied=value) if c["case"] == case else c for c in self.rows])

    def test_errors_cannot_be_scored_as_human_review(self):
        for change in (dict(decision="review"), dict(error="failed undo"), dict(ms=float("nan")), dict(ms=True)):
            with self.assertRaises(ValueError):
                verify_field([dict(self.rows[0], **change)] + self.rows[1:])


class MaintenanceCostTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.p = Path(temp.name)
        for arm in ("native", "checked"):
            rows = [dict(arm=arm, step=i, retry=0, ok=True, source="private", sourceDigest="same",
                         candidate=str(i), staleRejections=int(i == 1), verified=3, totalMs=3,
                         beganUtc=f"2026-01-0{i+1}T01:00:00Z") for i in range(4)]
            self.write("history-" + arm, rows)
        self.rows = rows

    def write(self, name, rows):
        (self.p / (name + ".jsonl")).write_text("".join(json.dumps(r) + "\n" for r in rows))

    def test_failed_time_counts_without_inventing_labor(self):
        self.write("history-checked", [dict(self.rows[0], ok=False)] + [dict(r, retry=1) for r in self.rows])
        result = maintenance_cost(self.p)
        self.assertNotIn("private", str(result))
        self.assertEqual(4, result["activeUtcDays"])
        self.assertEqual(15, result["checked"]["totalMs"])
        self.assertEqual(3, result["checked"]["failedMs"])
        self.assertIsNone(result["native"]["humanMinutes"])

    def test_retry_execution_includes_successful_repeat_and_resets_on_the_next_step(self):
        rows = [dict(self.rows[0], ok=False, totalMs=7), dict(self.rows[0], retry=1, ok=False, totalMs=11)]
        rows += [dict(row, retry=2) for row in self.rows]
        self.write("history-checked", rows)
        result = maintenance_cost(self.p)
        arm = result["checked"]
        self.assertEqual((18, 14, 16, 30), (arm["failedMs"], arm["retryMs"], arm["firstAttemptMs"], arm["totalMs"]))
        self.assertEqual(0, result["native"]["retryMs"])
        self.assertIsNone(arm["reviewMinutes"])
        self.assertIsNone(arm["initialMinutes"])

    def test_failed_attempt_cannot_mix_a_different_identified_source_into_the_total(self):
        self.write("history-checked", [dict(self.rows[0], ok=False, sourceDigest="another")] +
                   [dict(row, retry=1) for row in self.rows])
        with self.assertRaises(ValueError):
            maintenance_cost(self.p)

    def test_incomplete_duplicate_or_changed_source_is_not_comparable(self):
        for rows in (self.rows[:-1], self.rows + self.rows[-1:],
                     self.rows[:-1] + [dict(self.rows[-1], sourceDigest="changed")]):
            self.write("history-checked", rows)
            with self.assertRaises(ValueError):
                maintenance_cost(self.p)

    def test_review_and_rework_count_once_and_need_matched_logs(self):
        rows = [dict(arm=arm, step=i, initialMinutes=5, reviewMinutes=1, reworkMinutes=i, reworks=int(i > 0))
                for arm in ("native", "checked") for i in range(4)]
        self.write("effort", rows)
        result = maintenance_cost(self.p)["checked"]
        self.assertEqual((20, 4), (result["initialMinutes"], result["reviewMinutes"]))
        self.assertEqual((30, 6, 3), (result["humanMinutes"], result["reworkMinutes"], result["reworks"]))
        for wrong in (rows[:-1], rows + rows[:1], rows[:-1]+[dict(rows[-1], initialMinutes=-1)]):
            self.write("effort", wrong)
            with self.assertRaises(ValueError):
                maintenance_cost(self.p)
