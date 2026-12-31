"""Tests for requests with a wrong shape: the bridge answers each one, and writes nothing."""

from __future__ import annotations

import io
import json
import unittest
from typing import Any
from unittest.mock import patch

from nexus_bridge import routing

from . import test_bridge_rpc

bridge = test_bridge_rpc.bridge


def _tool_call(name: Any, arguments: Any) -> dict[str, Any]:
    params = {"name": name, "arguments": arguments}
    return {"jsonrpc": "2.0", "id": 1, "method": "tools/call", "params": params}


class MalformedRequestTests(unittest.TestCase):
    """A request with an id always gets one answer with that id."""

    def _lines(self, request: Any) -> list[str]:
        stdout = io.StringIO()
        with patch("nexus_bridge._transport.call_unity") as call_unity:
            test_bridge_rpc.MainLoopTests()._run_main(json.dumps(request) + "\n", stdout)
        call_unity.assert_not_called()
        return stdout.getvalue().splitlines()

    def test_malformed_tool_call_gets_an_error_with_its_id(self) -> None:
        arguments = {"condition": "compilation"}
        refused = [
            (_tool_call(None, {}), 1, -32602),
            (_tool_call("unity_wait", json.dumps(arguments)), 1, -32602),
            ([_tool_call("unity_wait", arguments)], None, -32600),
        ]
        for request, req_id, code in refused:
            with self.subTest(request=request):
                lines = self._lines(request)
                self.assertEqual(1, len(lines))
                answer = json.loads(lines[0])
                self.assertEqual((req_id, code), (answer["id"], answer["error"]["code"]))

        refused_by_a_route = [
            (_tool_call("unity_wait", None), "Invalid action: None"),
            (_tool_call("unity_wait", {**arguments, "timeout_seconds": "5"}), "'timeout_seconds' must be a number"),
        ]
        for request, text in refused_by_a_route:
            with self.subTest(request=request):
                lines = self._lines(request)
                self.assertEqual(1, len(lines))
                self.assertEqual(1, json.loads(lines[0])["id"])
                self.assertIn(text, lines[0])

    def test_line_that_is_not_an_object_gets_one_error(self) -> None:
        cases = [([], "array"), ("x", "string"), (5, "number"), (True, "boolean"), (None, "null")]
        for value, type_name in cases:
            with self.subTest(value=value):
                lines = self._lines(value)
                self.assertEqual(1, len(lines))
                error = {"code": -32600, "message": f"Invalid Request: expected one object, got {type_name}."}
                self.assertEqual({"jsonrpc": "2.0", "id": None, "error": error}, json.loads(lines[0]))

    def test_wrong_shape_without_an_id_gets_no_answer(self) -> None:
        request = {"method": "tools/call", "params": []}
        for notification in (request, {**request, "id": None}):
            with self.subTest(request=notification), self.assertLogs("nexus_bridge", level="WARNING"):
                self.assertIsNone(bridge._handle_rpc_request(notification))

    def test_internal_error_gets_an_error_with_its_id(self) -> None:
        request = {key: value for key, value in test_bridge_rpc.TOOL_CALL.items() if key != "id"}
        with (
            patch.object(bridge, "route_tool", side_effect=KeyError("boom")),
            self.assertLogs("nexus_bridge", level="ERROR"),
        ):
            answer = bridge._handle_rpc_request(test_bridge_rpc.TOOL_CALL)
            self.assertIsNone(bridge._handle_rpc_request(request))

        self.assertEqual((7, -32603), (answer["id"], answer["error"]["code"]))
        self.assertTrue(answer["error"]["message"].startswith("KeyError: 'boom'"))
        self.assertIn("read the state back", answer["error"]["message"])

    def test_null_arguments_count_as_empty(self) -> None:
        with patch.object(bridge, "route_tool", return_value={"result": {}}) as route:
            bridge._handle_rpc_request(_tool_call("unity_dump_scene_graph", None))

        route.assert_called_once_with("dump_scene_graph", {})

    def test_empty_but_wrong_arguments_are_an_error(self) -> None:
        with patch.object(bridge, "route_tool", return_value={"result": {}}) as route:
            for arguments in ([], "", 0, False):
                with self.subTest(arguments=arguments):
                    answer = bridge._handle_rpc_request(_tool_call("unity_dump_scene_graph", arguments))
                    self.assertEqual(-32602, answer["error"]["code"])

        route.assert_not_called()

    def test_read_resource_rejects_a_uri_that_is_not_text(self) -> None:
        answer = bridge._handle_rpc_request({"method": "resources/read", "id": 1, "params": {"uri": ["a"]}})

        self.assertEqual(-32602, answer["error"]["code"])
        self.assertIn("'uri' must be a string, got array", answer["error"]["message"])

    def test_id_zero_is_answered(self) -> None:
        answer = bridge._handle_rpc_request({"method": "tools/call", "id": 0, "params": []})

        self.assertEqual((0, -32602), (answer["id"], answer["error"]["code"]))

    def test_look_with_a_very_long_number_is_answered(self) -> None:
        # Newer Python versions refuse to convert a text of more than 4300 digits; older ones ask Unity.
        request = _tool_call("unity_editor_controller", {"action": "look", "instance_id": "9" * 5000})
        failed = {"error": {"code": -32000, "message": "Object not found"}}
        with patch("nexus_bridge._transport.call_unity", return_value=failed):
            answer = bridge._handle_rpc_request(request)

        self.assertEqual(1, answer["id"])
        self.assertIn(answer["error"]["code"], (-32603, -32000))


class WriteFilesCheckTests(unittest.TestCase):
    def test_write_and_compile_checks_all_files_before_the_first_write(self) -> None:
        good = {"path": "Assets/A.cs", "content": ""}
        cases: list[tuple[Any, str]] = [
            (None, "'files' "),
            ("x", "'files' "),
            ([good, "x"], "files[1] "),
            ([good, {"path": "", "content": "b"}], "files[1].path "),
            ([good, {"path": "Assets/B.cs"}], "files[1].content "),
        ]
        for files, place in cases:
            with self.subTest(files=files), patch("nexus_bridge._transport.call_unity") as mock_call_unity:
                error = routing._route_write_and_compile({"files": files, "confirm": True})["error"]

                self.assertEqual(-32602, error["code"])
                self.assertIn(place, error["message"])
                self.assertIn("no file was written", error["message"])
                mock_call_unity.assert_not_called()


if __name__ == "__main__":
    unittest.main()
