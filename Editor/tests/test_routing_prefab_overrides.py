"""Tests for the prefab override actions of asset_manager: which call reaches Unity, and what is refused before."""

from __future__ import annotations

import unittest
from typing import Any
from unittest.mock import call, patch

from nexus_bridge import routing


class PrefabOverrideRoutingTests(unittest.TestCase):
    def _route(self, answers: Any, action: str, **args: Any) -> tuple[dict[str, Any], list[Any]]:
        """Route one action of instance 42; returns the answer and the calls that reached Unity."""
        with patch("nexus_bridge._transport.call_unity", side_effect=answers) as mock_call_unity:
            response = routing.route_tool("asset_manager", {"action": action, "instance_id": 42, **args})
        return response, mock_call_unity.call_args_list

    def test_list_overrides_calls_get_prefab_overrides(self) -> None:
        answer = {"result": {"status": "Success", "default_overrides": 8}}
        response, calls = self._route([answer], "list_overrides")
        self.assertEqual(answer, response)
        self.assertEqual([call("get_prefab_overrides", {"instance_id": 42})], calls)

        invalid = routing.route_tool("asset_manager", {"action": "nope"})["error"]["message"]
        self.assertIn("apply_overrides, list_overrides, revert_overrides", invalid)

    def test_revert_one_override_forwards_path_and_component(self) -> None:
        reverted = {"result": {"status": "Success"}}
        for args in (
            {"property_path": "m_Size", "component_name": "BoxCollider"},
            {"property_name": "m_Size"},
            {"property_path": None},
            {"component_name": None},
            {"property_path": "m_Size", "property_name": None, "component_name": ""},
        ):
            for count in (8, 0):
                with self.subTest(args=args, count=count):
                    answers = [{"result": {"default_overrides": count}}, reverted]
                    response, calls = self._route(answers, "revert_overrides", **args)
                    self.assertEqual(reverted, response)
                    expected = [
                        call("get_prefab_overrides", {"instance_id": 42}),
                        call("revert_prefab_overrides", {"instance_id": 42, **args}),
                    ]
                    self.assertEqual(expected, calls)

    def test_revert_one_override_is_not_sent_to_an_old_package(self) -> None:
        message = (
            "This Unity package cannot revert a single override; it would revert the whole prefab instance. "
            "Update the package, or call revert_overrides without property_path to revert everything. "
            "Nothing was changed."
        )
        failure = {"error": {"code": -32000, "message": "GameObject 42 not found. Nothing was changed."}}
        for answer, expected in (
            ({"result": {"has_overrides": True}}, {"error": {"code": -32000, "message": message}}),
            (failure, failure),
        ):
            with self.subTest(answer=answer):
                response, calls = self._route([answer], "revert_overrides", property_path="m_Size")
                self.assertEqual(expected, response)
                self.assertEqual([call("get_prefab_overrides", {"instance_id": 42})], calls)

    def test_misspelt_argument_does_not_revert_everything(self) -> None:
        for args in ({"property": "m_Size"}, {"property": "m_Size", "property_path": "m_Size"}):
            with self.subTest(args=args):
                response, calls = self._route(None, "revert_overrides", **args)
                self.assertEqual(-32602, response["error"]["code"])
                self.assertIn("'property'", response["error"]["message"])
                self.assertEqual([], calls)

    def test_apply_with_a_property_path_applies_nothing(self) -> None:
        response, calls = self._route(None, "apply_overrides", property_path="m_Size")
        self.assertEqual(-32602, response["error"]["code"])
        self.assertIn("'property_path'", response["error"]["message"])
        self.assertEqual([], calls)

        answer = {"result": {"status": "Success"}}
        response, calls = self._route([answer], "apply_overrides")
        self.assertEqual(answer, response)
        self.assertEqual([call("apply_prefab_overrides", {"instance_id": 42})], calls)

    def test_revert_all_sends_only_the_instance_id(self) -> None:
        answer = {"result": {"status": "Success"}}
        for args in ({}, {"path": None}):
            with self.subTest(args=args):
                response, calls = self._route([answer], "revert_overrides", **args)
                self.assertEqual(answer, response)
                self.assertEqual([call("revert_prefab_overrides", {"instance_id": 42})], calls)


if __name__ == "__main__":
    unittest.main()
