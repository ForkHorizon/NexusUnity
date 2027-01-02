"""Routing tests for read_fields: one row per component of a subtree, and the notes of single fields."""

from __future__ import annotations

import unittest
from typing import Any
from unittest.mock import Mock, patch

from nexus_bridge import routing

PLAIN: dict[str, Any] = {"instance_id": 7, "component_name": "Image", "fields": ["color", "sprite.name"]}
SUBTREE: dict[str, Any] = {**PLAIN, "include_children": True}
ANSWER: dict[str, Any] = {"status": "Success", "root": "Canvas", "fields": ["color"], "total": 0, "rows": []}
NOTE = {"code": "null_in_path", "message": "'sprite' is null, so 'sprite.name' has no value."}


def _read(args: dict[str, Any], answer: Any = None) -> tuple[Any, Mock]:
    with patch("nexus_bridge._transport.call_unity", return_value=answer) as unity:
        return routing.route_tool("component_manager", {"action": "read_fields", **args}), unity


class ReadSubtreeRoutingTests(unittest.TestCase):
    def _assert_error(self, code: int, message: str, response: Any) -> None:
        self.assertEqual({"error": {"code": code, "message": message}}, response)

    def test_read_fields_include_children_forwards_the_subtree_call(self) -> None:
        for extra in ({}, {"max_results": 1}, {"max_results": 500}):
            with self.subTest(extra=extra):
                response, unity = _read({**SUBTREE, **extra}, {"result": dict(ANSWER)})
                self.assertEqual({"result": ANSWER}, response)
                unity.assert_called_once_with("component_values", {**SUBTREE, **extra})
        _, unity = _read({**SUBTREE, "max_results": None}, {"result": dict(ANSWER)})
        unity.assert_called_once_with("component_values", SUBTREE)

    def test_read_fields_moves_notes_out_of_the_values(self) -> None:
        answer = {"result": {"color": "#FFFFFFFF", "sprite.name": None, "$notes": {"sprite.name": NOTE}}}
        response, _ = _read(PLAIN, answer)
        values = {"color": "#FFFFFFFF", "sprite.name": None}
        expected = {"status": "Success", "values": values, "field_notes": {"sprite.name": NOTE}}
        self.assertEqual({"result": expected}, response)
        self.assertIn("$notes", answer["result"])

        for flag in (False, None):
            with self.subTest(include_children=flag):
                response, unity = _read({**PLAIN, "include_children": flag, "max_results": 0}, {"result": dict(values)})
                self.assertEqual({"result": {"status": "Success", "values": values}}, response)
                unity.assert_called_once_with("component_values", PLAIN)

        response, _ = _read({**PLAIN, "fields": ["$notes"]}, {"result": {"$notes": {"$notes": NOTE}}})
        self.assertEqual({"$notes": NOTE}, response["result"]["field_notes"])
        self.assertEqual(["$notes"], response["result"]["unreadable_fields"])

    def test_read_fields_checks_the_new_arguments(self) -> None:
        for flag in ("yes", 1, 0):
            with self.subTest(include_children=flag):
                response, unity = _read({**PLAIN, "include_children": flag})
                self._assert_error(-32602, "include_children must be true or false. Nothing was read.", response)
                unity.assert_not_called()
        for number in (0, 501, True, "5", 2.5):
            with self.subTest(max_results=number):
                response, unity = _read({**SUBTREE, "max_results": number})
                message = "max_results must be a whole number from 1 to 500. Nothing was read."
                self._assert_error(-32602, message, response)
                unity.assert_not_called()

    def test_read_fields_subtree_needs_a_new_package(self) -> None:
        message = (
            "This version of the Nexus Unity package cannot read a subtree. Update the package, or call read_fields "
            "for one object at a time. Nothing was changed."
        )
        missing = {"error": {"code": -32000, "message": "Component not found"}}
        for answer in ({"result": {}}, {"result": {"rows": []}}, {"result": {"rows": 3, "root": "a"}}, missing):
            with self.subTest(answer=answer):
                response, _ = _read(SUBTREE, answer)
                self._assert_error(-32000, message, response)

        error = {"error": {"code": -32000, "message": "GameObject 7 not found. Nothing was read."}}
        response, _ = _read(SUBTREE, error)
        self.assertEqual(error, response)
        response, _ = _read(SUBTREE, {"result": None})
        self._assert_error(-32000, "Unexpected answer from component_values. Nothing was changed.", response)


if __name__ == "__main__":
    unittest.main()
