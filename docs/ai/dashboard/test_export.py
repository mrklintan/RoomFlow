import importlib.util
import json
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


if __name__ == "__main__":
    unittest.main()
