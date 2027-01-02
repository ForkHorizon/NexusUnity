"""Duplicate with ``names`` inside the batch action, and the oldest Python that the bridge must run on."""

from __future__ import annotations

import ast
import unittest
from pathlib import Path
from typing import Any

from nexus_bridge import routing

from .test_routing_batch import ADD, SKIPPED, _batch, _FakeUnity, _single, _summary

DUPLICATE = {"tool": "hierarchy_manager", "action": "duplicate", "instance_id": 42}
DUPLICATE_NAMED = {**DUPLICATE, "names": ["Row 2", "Row 3"]}
OLD_ENTRY = {"name": "Row 1", "instance_id": -1200}


class BatchDuplicateNamesTests(unittest.TestCase):
    """An older package knows ``batch`` but not ``names``: it makes one copy, answers a success and runs on."""

    def _result(self, operations: list[Any], answer: dict[str, Any]) -> dict[str, Any]:
        return _batch(_FakeUnity(lambda _request: {"result": answer}), operations)["result"]

    def test_names_with_a_package_that_knows_them_stay_ok(self) -> None:
        copies = [{"name": "Row 2", "instance_id": -1, "path": "S/Row 2"}, {"name": "Row 3", "instance_id": -2}]
        entry = {"status": "Success", "name": "Row 2", "instance_id": -1, "objects": copies}
        answer = _summary([entry])
        row = {"index": 0, "ok": True, "name": "Row 2", "instance_id": -1, "objects": copies}
        self.assertEqual({**answer, "results": [row]}, self._result([DUPLICATE_NAMED], answer))

    def test_ignored_names_are_a_failed_row(self) -> None:
        answer = _summary([{"status": "Success"}, OLD_ENTRY, {"status": "Success"}])
        result = self._result([ADD, DUPLICATE_NAMED, ADD], answer)

        single = _single(_FakeUnity(lambda _request: {"result": OLD_ENTRY}), DUPLICATE_NAMED)["error"]["message"]
        self.assertIn("It made ONE copy, 'Row 1' (instance_id -1200)", single)
        self.assertEqual(
            [
                {"index": 0, "ok": True},
                {"index": 1, "ok": False, "error": single, **OLD_ENTRY},
                {"index": 2, "ok": True},
            ],
            result["results"],
        )
        counts = {key: result[key] for key in ("status", "applied", "failed", "skipped", "failed_indexes")}
        self.assertEqual(
            {"status": "Partial", "applied": 2, "failed": 1, "skipped": 0, "failed_indexes": [1]},
            counts,
        )
        self.assertEqual(("partial", "partial", False), (result["code"], result["outcome"], result["retryable"]))
        self.assertIn("ignored 'names' in operation 1", result["message"])
        self.assertIn("one copy without the new names exists", result["message"])
        self.assertIn("Later operations ran all the same", result["message"])

        alone = self._result([DUPLICATE_NAMED], _summary([OLD_ENTRY]))
        self.assertEqual((0, 1), (alone["applied"], alone["failed"]))
        self.assertNotIn("Later operations", alone["message"])

    def test_ignored_names_are_added_to_other_failures(self) -> None:
        error = {"status": "Error", "message": "Object not found"}
        answer = _summary([OLD_ENTRY, error, SKIPPED], failed=(1,), skipped=1)
        result = self._result(
            [DUPLICATE_NAMED, ADD, ADD], {**answer, "code": "timeout", "message": "Operation 1 failed."}
        )

        self.assertEqual([False, False], [row["ok"] for row in result["results"]])
        self.assertEqual((0, 2, 1), (result["applied"], result["failed"], result["skipped"]))
        self.assertEqual(([0, 1], "timeout"), (result["failed_indexes"], result["code"]))
        self.assertTrue(result["message"].startswith("Operation 1 failed. "), result["message"])
        self.assertIn("ignored 'names' in operation 0", result["message"])

    def test_duplicate_without_names_stays_ok(self) -> None:
        for operation in (DUPLICATE, {**DUPLICATE, "names": None}):
            with self.subTest(operation=operation):
                answer = _summary([OLD_ENTRY])
                row = {"index": 0, "ok": True, **OLD_ENTRY}
                self.assertEqual({**answer, "results": [row]}, self._result([operation], answer))


class BridgePythonVersionTests(unittest.TestCase):
    def test_bridge_has_no_strict_zip(self) -> None:
        """macOS ships Python 3.9, where zip() does not know ``strict``."""
        for path in Path(routing.__file__).parent.glob("*.py"):
            calls = [node for node in ast.walk(ast.parse(path.read_text("utf-8"))) if isinstance(node, ast.Call)]
            strict = [
                c.lineno for c in calls if ast.unparse(c.func) == "zip" and any(k.arg == "strict" for k in c.keywords)
            ]
            self.assertEqual([], strict, path.name)


if __name__ == "__main__":
    unittest.main()
