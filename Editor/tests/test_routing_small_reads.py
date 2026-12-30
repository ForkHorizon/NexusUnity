"""Routing tests for the small reads: component read_fields and hierarchy get."""

from __future__ import annotations

import unittest
from typing import Any
from unittest.mock import Mock, call, patch

from nexus_bridge import routing
from nexus_bridge.schemas import STATIC_TOOLS

GAME_OBJECT: dict[str, Any] = {"name": "Shop", "instance_id": 120, "transform": {}, "components": []}
FIELDS_MESSAGE = (
    'read_fields needs fields: a list with at least one field name, for example ["m_Text"]. Nothing was read.'
)


def _route(tool: str, args: dict[str, Any], *answers: Any) -> tuple[Any, Mock]:
    """Route one call; Unity gives the answers in this order."""
    with patch("nexus_bridge._transport.call_unity", side_effect=list(answers)) as unity:
        return routing.route_tool(tool, args), unity


def _read_fields(fields: Any, *answers: Any) -> tuple[Any, Mock]:
    args = {"action": "read_fields", "instance_id": 7, "component_name": "Text", "fields": fields}
    return _route("component_manager", args, *answers)


def _get(*answers: Any) -> tuple[Any, Mock]:
    return _route("hierarchy_manager", {"action": "get", "instance_id": 120}, *answers)


def _object_answer() -> dict[str, Any]:
    return {"result": {"status": "Success", "data": dict(GAME_OBJECT)}}


class SmallReadsRoutingTests(unittest.TestCase):
    def _assert_unexpected(self, method: str, response: Any) -> None:
        message = f"Unexpected answer from {method}. Nothing was changed."
        self.assertEqual({"error": {"code": -32000, "message": message}}, response)

    def test_read_fields_and_get_route_to_the_small_readers(self) -> None:
        values = {"m_Text": "Buy", "m_Color": "#FFFFFFFF"}
        response, unity = _read_fields(["m_Text", "m_Color"], {"result": values})
        self.assertEqual({"result": {"status": "Success", "values": values}}, response)
        params = {"instance_id": 7, "component_name": "Text", "fields": ["m_Text", "m_Color"]}
        self.assertEqual([call("component_values", params)], unity.call_args_list)

        response, unity = _get(_object_answer(), {"result": {"children": []}})
        self.assertEqual({"result": {"status": "Success", "data": {**GAME_OBJECT, "children": []}}}, response)
        self.assertEqual(
            [call("get_game_object", {"instance_id": 120}), call("get_children", {"instance_id": 120})],
            unity.call_args_list,
        )

    def test_read_fields_needs_fields(self) -> None:
        expected = {"error": {"code": -32602, "message": FIELDS_MESSAGE}}
        response, unity = _route(
            "component_manager", {"action": "read_fields", "instance_id": 7, "component_name": "Text"}
        )
        self.assertEqual(expected, response)
        unity.assert_not_called()
        for fields in (None, [], "m_Text", [""], [1], ["m_Text", None]):
            with self.subTest(fields=fields):
                response, unity = _read_fields(fields)
                self.assertEqual(expected, response)
                unity.assert_not_called()

    def test_read_fields_keeps_a_field_named_content_out_of_the_top_level(self) -> None:
        values = {"content": None, "status": 3}
        response, _ = _read_fields(["content", "status"], {"result": values})
        self.assertEqual({"result": {"status": "Success", "values": values}}, response)

    def test_read_fields_names_the_fields_the_server_left_out(self) -> None:
        response, unity = _read_fields(["a", "b", "b"], {"result": {"a": 1}})
        self.assertEqual({"status": "Success", "values": {"a": 1}, "unreadable_fields": ["b"]}, response["result"])
        self.assertEqual(["a", "b", "b"], unity.call_args.args[1]["fields"])
        response, _ = _read_fields(["c", "a", "b"], {"result": {"a": 1}})
        self.assertEqual(["c", "b"], response["result"]["unreadable_fields"])
        response, _ = _read_fields(["a", "b"], {"result": {"a": 1, "b": None}})
        self.assertNotIn("unreadable_fields", response["result"])

    def test_get_includes_the_children(self) -> None:
        for children in ([{"name": "Buy", "instance_id": 122, "active": True}], []):
            with self.subTest(children=children):
                response, _ = _get(_object_answer(), {"result": {"children": children}})
                self.assertEqual(
                    {"status": "Success", "data": {**GAME_OBJECT, "children": children}}, response["result"]
                )

    def test_get_stops_at_the_first_error(self) -> None:
        error = {"error": {"code": -32000, "message": "GameObject 120 not found"}}
        response, unity = _get(error)
        self.assertEqual(error, response)
        self.assertEqual(1, unity.call_count)
        response, unity = _get(_object_answer(), error)
        self.assertEqual(error, response)
        self.assertEqual(2, unity.call_count)

    def test_read_fields_returns_the_error_of_the_server_unchanged(self) -> None:
        error = {"error": {"code": -32000, "message": "Component not found"}}
        response, _ = _read_fields(["m_Text"], error)
        self.assertEqual(error, response)

    def test_an_unexpected_answer_is_an_error(self) -> None:
        for answer in ({"result": None}, {"result": []}, [], None):
            with self.subTest(answer=answer):
                response, _ = _read_fields(["m_Text"], answer)
                self._assert_unexpected("component_values", response)
                response, unity = _get(answer)
                self._assert_unexpected("get_game_object", response)
                self.assertEqual(1, unity.call_count)
                response, _ = _get(_object_answer(), answer)
                self._assert_unexpected("get_children", response)

    def test_get_needs_data_and_a_list_of_children(self) -> None:
        response, unity = _get({"result": {"status": "Success", "data": None}})
        self._assert_unexpected("get_game_object", response)
        self.assertEqual(1, unity.call_count)
        response, _ = _get(_object_answer(), {"result": {"children": None}})
        self._assert_unexpected("get_children", response)

    def test_the_small_reads_have_their_own_variants(self) -> None:
        read_fields = self._variant("unity_component_manager", "read_fields")
        self.assertEqual(["action", "instance_id", "component_name", "fields"], read_fields["required"])
        self.assertEqual({"type": "array", "items": {"type": "string"}}, read_fields["properties"]["fields"])
        self.assertEqual(["action", "instance_id"], self._variant("unity_hierarchy_manager", "get")["required"])

    def _variant(self, name: str, action: str) -> dict[str, Any]:
        variants = next(tool for tool in STATIC_TOOLS if tool["name"] == name)["inputSchema"]["oneOf"]
        found = [variant for variant in variants if variant["properties"]["action"].get("const") == action]
        self.assertEqual(1, len(found), action)
        return found[0]

    def test_get_is_named_in_the_valid_actions(self) -> None:
        response, _ = _route("hierarchy_manager", {"action": "no_such_action"})
        actions = response["error"]["message"].split("Valid actions: ")[1].split(", ")
        self.assertEqual("get", actions[actions.index("create_hierarchy") + 1])


if __name__ == "__main__":
    unittest.main()
