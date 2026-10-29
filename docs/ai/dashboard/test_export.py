import importlib.util
import json
import datetime as dt
import io
import os
from unittest.mock import Mock, patch
from pathlib import Path
import tempfile
import unittest

spec = importlib.util.spec_from_file_location("dashboard", Path(__file__).with_name("serve.py"))
module = importlib.util.module_from_spec(spec)
spec.loader.exec_module(module)


class ExportTests(unittest.TestCase):
    def test_cached_tokens_are_not_double_counted(self):
        tokens = {"input_tokens": 1000, "cached_input_tokens": 750, "output_tokens": 100}
        config = {"priceDate": "2026-10-28", "pricing": {"fixture": {
            "inputPerMillion": 10, "cachedInputPerMillion": 1, "outputPerMillion": 20}}}
        self.assertAlmostEqual(module.estimate(tokens, "fixture", config), .00525)
        self.assertIsNone(module.estimate(tokens, "missing", config))
        self.assertIsNone(module.estimate(None, "fixture", config))

    def test_usage_only_counts_completed_turns(self):
        with tempfile.TemporaryDirectory() as temp:
            path = Path(temp) / "events.jsonl"
            events = [{"type": "turn.completed", "usage": {
                "input_tokens": 100, "cached_input_tokens": 50, "output_tokens": 20,
                "reasoning_output_tokens": 10}}] * 2
            path.write_text("\n".join(map(json.dumps, events)) + '\n{"partial":', encoding="utf-8")
            self.assertEqual(module.usage(path), {
                "input_tokens": 200, "cached_input_tokens": 100, "output_tokens": 40})

    def test_unknown_and_inconsistent_prices_remain_unknown(self):
        self.assertIsNone(module.estimate({"input_tokens": 1, "cached_input_tokens": 2,
            "output_tokens": 1}, "x", {"priceDate": "2026-10-28", "pricing": {"x": {
                "inputPerMillion": 1, "cachedInputPerMillion": 1, "outputPerMillion": 1}}}))
        with tempfile.TemporaryDirectory() as temp:
            self.assertIsNone(module.usage(Path(temp) / "absent"))


class RegressionTests(unittest.TestCase):
    def fixture(self, root):
        ai = root / "docs" / "ai"
        (ai / "dashboard").mkdir(parents=True)
        (ai / "work").mkdir()
        (ai / "handoff").mkdir()
        (ai / "PLAN.md").write_text("| WP-000 | Fixture | review | static |")
        (ai / "STATE.md").write_text("Fixture")
        (ai / "work/WP-000.md").write_text("- [x] Done")
        (ai / "dashboard/config.json").write_text('{"pricing": {}}')
        return ai

    def test_forbidden_get_and_head_never_reach_file_or_directory(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            (root / "private").mkdir()
            (root / "private/secret.txt").write_text("fixture")
            for method in ("GET", "HEAD"):
                for path in ("/private/secret.txt", "/private/", "/dashboard/../private/secret.txt",
                             "/dashboard/%2e%2e/private/secret.txt", "/dashboard/config.json"):
                    with self.subTest(method=method, path=path):
                        h = module.Handler.__new__(module.Handler)
                        h.directory, h.path, h.command = str(root), path, method
                        h.headers, h.wfile = {}, io.BytesIO()
                        h.send_error, h.send_response, h.send_header, h.end_headers = Mock(), Mock(), Mock(), Mock()
                        getattr(h, "do_" + method)()
                        h.send_error.assert_called_once_with(404)
                        h.send_response.assert_not_called()
                        h.send_header.assert_not_called()
                        self.assertEqual(h.wfile.getvalue(), b"")
            for method in ("GET", "HEAD"):
                h.path = "/status.json"
                with patch.object(module, "publish") as publish, patch.object(module.SimpleHTTPRequestHandler, "do_" + method) as parent:
                    getattr(h, "do_" + method)()
                    publish.assert_called_once_with(root)
                    parent.assert_called_once()
            for method in ("GET", "HEAD"):
                h.path = "/dashboard/app.js"
                with patch.object(module.SimpleHTTPRequestHandler, "do_" + method) as parent:
                    getattr(h, "do_" + method)()
                    parent.assert_called_once()

    def test_verdict_uses_exact_current_receipt_handoff_only(self):
        with tempfile.TemporaryDirectory() as temp:
            ai = self.fixture(Path(temp))
            report = ai / "handoff/WP-000-review-workflow-r02.md"
            receipt = {"workId": "WP-000", "role": "reviewer", "phase": "workflow-r02",
                       "handoff": str(report), "status": "handoff_ready", "exitCode": 0,
                       "startedUtc": "2026-10-28T00:00:00Z", "finishedUtc": "2026-10-28T00:02:00Z"}
            def save(text):
                report.write_text(text, encoding="utf-8")
                instant = dt.datetime(2026, 10, 28, 0, 1, tzinfo=dt.timezone.utc).timestamp()
                os.utime(report, (instant, instant))
            (report.parent / "last-message.txt").write_text("done, see handoff")
            for verdict in module.VERDICTS:
                for label in ("Status", "Verdict"):
                    for suffix in ("", " - Private explanation stays local"):
                        with self.subTest(label=label, verdict=verdict, suffix=suffix):
                            save("# Review\n" + label + ": " + verdict + suffix + "\nPrivate narrative must stay local")
                            self.assertEqual(module.outcome(ai, receipt), verdict)
            for text in ("APPROVED_WORKFLOW_SOURCE", "Status: INVENTED", "Status: BLOCKED\nStatus: CHANGES_REQUIRED",
                         "Status: APPROVED_WORKFLOW_SOURCE extra", "Status: BLOCKED\n" * 41,
                         "Verdict: INVENTED", "Verdict: BLOCKED trailing", "Verdict:"):
                save(text)
                self.assertIsNone(module.outcome(ai, receipt))
            # One field only, even if two labels/values agree. Malformed fields
            # cannot be hidden alongside an otherwise valid approval.
            for first in ("Status", "Verdict"):
                for second in ("Status", "Verdict"):
                    for value in ("APPROVED_WORKFLOW_SOURCE", "CHANGES_REQUIRED"):
                        with self.subTest(first=first, second=second, value=value):
                            save(first + ": APPROVED_WORKFLOW_SOURCE\n" + second + ": " + value)
                            self.assertIsNone(module.outcome(ai, receipt))
                for malformed in ("Status:", "Verdict:", "Status: UNKNOWN", "Verdict: UNKNOWN",
                                  "Status : BLOCKED", "Verdict : BLOCKED", "status: BLOCKED",
                                  "verdict: BLOCKED", " Status: BLOCKED", "\tVerdict: BLOCKED",
                                  "Status: BLOCKED trailing", "Verdict: BLOCKED trailing",
                                  "Status=BLOCKED", "Verdict=BLOCKED"):
                    with self.subTest(first=first, malformed=malformed):
                        save(first + ": APPROVED_WORKFLOW_SOURCE\n" + malformed)
                        self.assertIsNone(module.outcome(ai, receipt))
            save("Status: APPROVED_WORKFLOW_SOURCE")
            for value in (None, "0", "", False, True, 0.0, -0.0, 0.5, 1.0, -1, 1, [], {}):
                with self.subTest(exitCode=value):
                    # Round-trip through JSON to exercise actual receipt types.
                    changed = json.loads(json.dumps(dict(receipt, exitCode=value)))
                    self.assertIsNone(module.outcome(ai, changed))
            self.assertEqual(module.outcome(ai, json.loads(json.dumps(receipt))), "APPROVED_WORKFLOW_SOURCE")
            missing_exit = dict(receipt)
            del missing_exit["exitCode"]
            self.assertIsNone(module.outcome(ai, missing_exit))
            for change in ({"handoff": str(report.parent / "other.md")}, {"phase": "../escape"},
                           {"status": "running"}, {"exitCode": 1}, {"role": "other"},
                           {"startedUtc": "2026-10-29T00:00:00Z"}, {"finishedUtc": None},
                           {"startedUtc": "2026-10-28T00:00:00"}):
                self.assertIsNone(module.outcome(ai, dict(receipt, **change)))
            report.write_bytes(b"Status: BLOCKED\n\xff")
            self.assertIsNone(module.outcome(ai, receipt))
            report.unlink()
            self.assertIsNone(module.outcome(ai, receipt))

    def test_wrong_shape_events_and_nonfinite_prices(self):
        with tempfile.TemporaryDirectory() as temp:
            log = Path(temp) / "events.jsonl"
            log.write_text('[]\nnull\n12\n"text"\n{broken\n{"type":"turn.completed","usage":[]}\n')
            self.assertIsNone(module.usage(log))
            log.write_text('{"type":"turn.completed","usage":{"input_tokens":NaN}}')
            self.assertIsNone(module.usage(log))
            log.write_text(json.dumps({"type": "turn.completed", "usage": {
                "input_tokens": 10**400, "cached_input_tokens": 0, "output_tokens": 0}}))
            self.assertIsNone(module.usage(log))
        tokens = {"input_tokens": 1000, "cached_input_tokens": 750, "output_tokens": 100}
        for value in (float("nan"), float("inf"), -float("inf"), -1, True, "1", 10**400):
            config = {"priceDate": "fixture", "pricing": {"x": dict.fromkeys(
                ("inputPerMillion", "cachedInputPerMillion", "outputPerMillion"), value)}}
            self.assertIsNone(module.estimate(tokens, "x", config))
        config["pricing"]["x"] = dict.fromkeys(config["pricing"]["x"], 1e308)
        self.assertIsNone(module.estimate(tokens, "x", config))
        self.assertIsNone(module.finite_sum([1e308, 1e308]))
        for pricing in (None, [], "bad"):
            self.assertIsNone(module.estimate(tokens, "x", {"pricing": pricing}))

    def test_snapshot_is_strict_and_preserved_on_invalid_data(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            ai = self.fixture(root)
            job = root / "artifacts/ai/fixture"
            job.mkdir(parents=True)
            (job / "dispatch.json").write_text("[]")
            for value in (float("nan"), float("inf"), -1, True, "1", 10**400):
                (ai / "dashboard/config.json").write_text(json.dumps({"budgetAmount": value}))
                result = module.publish(ai)
                self.assertIsNone(result["budget"]["amount"])
                json.loads((ai / "status.json").read_text(), parse_constant=lambda v: self.fail(v))
            previous = (ai / "status.json").read_bytes()
            for value in (float("nan"), float("inf"), -float("inf")):
                with patch.object(module, "export_status", return_value={"bad": value}):
                    with self.assertRaises(ValueError):
                        module.publish(ai)
                self.assertEqual((ai / "status.json").read_bytes(), previous)
                self.assertFalse((ai / ".status.json.tmp").exists())
            with patch.object(module.os, "replace", side_effect=OSError("fixture replace failure")):
                with self.assertRaises(OSError):
                    module.publish(ai)
            self.assertEqual((ai / "status.json").read_bytes(), previous)
            (ai / "dashboard/config.json").write_text("[]")
            with self.assertRaises(ValueError):
                module.publish(ai)
            self.assertEqual((ai / "status.json").read_bytes(), previous)

    def test_export_preserves_handoff_verdict_without_narrative(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            ai = self.fixture(root)
            job = root / "artifacts/ai/fixture"
            job.mkdir(parents=True)
            report = ai / "handoff/WP-000-review-fixture.md"
            report.write_text("Verdict: APPROVED_WORKFLOW_PUBLICATION_SCOPE - Private explanation\nPrivate fixture narrative")
            instant = dt.datetime.now(dt.timezone.utc)
            receipt = {"workId": "WP-000", "role": "reviewer", "phase": "fixture",
                       "status": "handoff_ready", "exitCode": 0, "handoff": str(report),
                       "startedUtc": (instant - dt.timedelta(minutes=1)).isoformat(),
                       "finishedUtc": (instant + dt.timedelta(minutes=1)).isoformat()}
            (job / "dispatch.json").write_text(json.dumps(receipt))
            (job / "last-message.txt").write_text("done, see handoff")
            (job / "events.jsonl").write_text('[]\nnull\n')
            data = module.publish(ai)
            self.assertEqual(data["jobs"][0]["outcome"], "APPROVED_WORKFLOW_PUBLICATION_SCOPE")
            self.assertNotIn("Private fixture narrative", json.dumps(data))
            self.assertNotIn("Private explanation", json.dumps(data))
            self.assertIsNone(data["jobs"][0]["tokens"])


if __name__ == "__main__":
    unittest.main()
