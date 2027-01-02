"""A subtree read of read_fields inside a batch: the rows and counts with a new and with an older package."""

from __future__ import annotations

import unittest
from typing import Any

from .test_routing_batch import _batch, _FakeUnity, _summary
from .test_routing_read_subtree import ANSWER, PLAIN, SUBTREE

NO_SUBTREE = (
    "This version of the Nexus Unity package cannot read a subtree. Update the package, or call read_fields "
    "for one object at a time. Nothing was changed."
)


class ReadSubtreeInABatchTests(unittest.TestCase):
    def _batch(
        self, arguments: list[dict[str, Any]], entries: list[Any], failed: tuple[int, ...] = ()
    ) -> dict[str, Any]:
        """Read with each of the arguments; the server answers with these entries."""
        operations = [{"tool": "component_manager", "action": "read_fields", **args} for args in arguments]
        answer = _summary(entries, failed)
        if failed:
            answer.update(code="partial", outcome="partial", retryable=False, message="1 operation failed.")
        unity = _FakeUnity(lambda _request: {"result": answer})
        response = _batch(unity, operations)
        self.assertEqual(1, len(unity.requests))
        return response["result"]

    def test_old_package_fails_the_row_and_is_counted(self) -> None:
        plain = {"color": "#FFFFFFFF", "sprite.name": None}
        result = self._batch([PLAIN, SUBTREE, PLAIN], [plain, plain, plain])
        good = {"status": "Success", "values": plain}
        rows = [
            {"index": 0, "ok": True, "result": good},
            {"index": 1, "ok": False, "error": NO_SUBTREE},
            {"index": 2, "ok": True, "result": good},
        ]
        self.assertEqual(rows, result["results"])
        counts = {key: result[key] for key in ("status", "applied", "failed", "skipped", "failed_indexes")}
        expected = {"status": "Partial", "applied": 2, "failed": 1, "skipped": 0, "failed_indexes": [1]}
        self.assertEqual(expected, counts)
        outcome = {key: result[key] for key in ("code", "outcome", "retryable")}
        self.assertEqual({"code": "partial", "outcome": "partial", "retryable": False}, outcome)
        self.assertIn("operation 1", result["message"])

    def test_old_package_without_the_component_gets_the_same_text(self) -> None:
        missing = {"status": "Error", "message": "Component not found"}
        result = self._batch([SUBTREE, PLAIN], [missing, missing], failed=(0, 1))
        self.assertEqual({"index": 0, "ok": False, "error": NO_SUBTREE}, result["results"][0])
        self.assertEqual({"index": 1, "ok": False, "error": "Component not found"}, result["results"][1])
        self.assertEqual([0, 1], result["failed_indexes"])
        self.assertEqual("1 operation failed.", result["message"])

        result = self._batch([SUBTREE, SUBTREE], [missing, {"color": None}], failed=(0,))
        self.assertEqual((0, 2, [0, 1]), (result["applied"], result["failed"], result["failed_indexes"]))
        self.assertTrue(result["message"].startswith("1 operation failed. "), result["message"])

    def test_new_package_keeps_the_table_and_its_errors(self) -> None:
        result = self._batch([SUBTREE, {**SUBTREE, "max_results": 5}], [dict(ANSWER), dict(ANSWER)])
        self.assertEqual([{"index": index, "ok": True, "result": ANSWER} for index in range(2)], result["results"])
        self.assertEqual(("Success", []), (result["status"], result["failed_indexes"]))
        self.assertNotIn("message", result)

        text = "GameObject 7 not found. Nothing was read."
        result = self._batch([SUBTREE], [{"status": "Error", "message": text}], failed=(0,))
        self.assertEqual([{"index": 0, "ok": False, "error": text}], result["results"])


if __name__ == "__main__":
    unittest.main()
