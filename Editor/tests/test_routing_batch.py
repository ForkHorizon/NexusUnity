"""The batch action of unity_hierarchy_manager: translation, refusals, rows and errors, against a fake Unity server."""

from __future__ import annotations

import json
import unittest
import urllib.error
from collections.abc import Callable
from contextlib import AbstractContextManager
from io import BytesIO
from typing import Any
from unittest.mock import patch

from nexus_bridge import _transport, routes_batch, routing

ADD = {"tool": "component_manager", "action": "add", "instance_id": 7, "component_name": "Light"}
CREATE = {"tool": "hierarchy_manager", "action": "create_empty", "name": "Lamp"}
SKIPPED = {"status": "Skipped", "message": "Not run."}
NOTHING = "Nothing was changed."
TRANSFORM_KEYS = ("position", "rotation", "scale", "eulerAngles", "localScale")


def _all_good(request: dict[str, Any]) -> dict[str, Any]:
    """The answer of a server that applies everything."""
    if request["method"] != "batch_execute":
        return {"result": {"status": "Success"}}
    entries = [{"status": "Success", "data": {"instance_id": -9}, "local": True} for _ in request["params"]["requests"]]
    return {"result": _summary(entries)}


def _summary(entries: list[Any], failed: tuple[int, ...] = (), skipped: int = 0) -> dict[str, Any]:
    return {
        "status": "Partial" if failed or skipped else "Success",
        "applied": len(entries) - len(failed) - skipped,
        "failed": len(failed),
        "skipped": skipped,
        "failed_indexes": list(failed),
        "results": entries,
    }


class _FakeUnity:
    """Replaces the HTTP call; keeps the requests and builds each answer from the request."""

    def __init__(self, answer: Callable[[dict[str, Any]], Any] = _all_good) -> None:
        self.answer = answer
        self.requests: list[dict[str, Any]] = []

    def __call__(self, request: Any, **_options: Any) -> BytesIO:
        self.requests.append(json.loads(request.data.decode("utf-8")))
        return BytesIO(json.dumps(self.answer(self.requests[-1])).encode("utf-8"))

    def connected(self) -> AbstractContextManager[Any]:
        return patch("nexus_bridge._transport.urllib.request.urlopen", self)


def _batch(unity: _FakeUnity, operations: Any, **more: Any) -> dict[str, Any]:
    with unity.connected():
        return routing.route_tool("hierarchy_manager", {"action": "batch", "operations": operations, **more})


def _single(unity: _FakeUnity, operation: dict[str, Any]) -> dict[str, Any]:
    args = {key: value for key, value in operation.items() if key != "tool"}
    with unity.connected():
        return routing.route_tool(operation["tool"].replace("unity_", ""), args)


class BatchRequestTests(unittest.TestCase):
    def _assert_refused(self, operations: Any, start: str, **more: Any) -> str:
        """The call is refused, nothing was sent, and the text ends as every refusal does. Returns the text."""
        unity = _FakeUnity()
        error = _batch(unity, operations, **more)["error"]
        self.assertEqual(-32602, error["code"])
        self.assertTrue(error["message"].startswith(start), error["message"])
        self.assertTrue(error["message"].endswith(NOTHING), error["message"])
        self.assertEqual(1, error["message"].count(NOTHING), error["message"])
        self.assertEqual([], unity.requests)
        return error["message"]

    def test_operations_are_translated_by_the_normal_routes(self) -> None:
        operations = [
            CREATE,
            {**CREATE, "action": "create", "parent_id": 3, "position": None},
            {"tool": "unity_hierarchy_manager", "action": "rename", "instance_id": 7, "new_name": "Lamp"},
            {"tool": "hierarchy_manager", "action": "transform", "instance_id": 7, "position": [1, 2, 3]},
            {
                "tool": "hierarchy_manager",
                "action": "create_primitive",
                "primitive_type": "Cube",
                "position": [1, 2, 3],
            },
            {"tool": "hierarchy_manager", "action": "set_parent", "instance_id": 7, "parent_id": None},
            ADD,
            {**ADD, "tool": "unity_component_manager", "action": "inspect"},
            {**ADD, "action": "read_fields", "fields": ["m_Color"]},
            {**ADD, "action": "set_property", "property_name": "m_Range", "value": None},
            {"tool": "invoke_method", "instance_id": 7, "method_name": "Hold", "arguments": [1, None]},
            {"tool": "search_manager", "strategy": "path", "query": "/Lamp"},
            {"tool": "unity_search_manager", "strategy": "regex", "query": "^Lamp$"},
        ]
        singles = _FakeUnity()
        for operation in operations:
            _single(singles, operation)
        self.assertEqual(len(operations), len(singles.requests))

        unity = _FakeUnity()
        response = _batch(unity, operations, on_error="continue")

        self.assertEqual("Success", response["result"]["status"])
        self.assertEqual(["batch_execute"], [request["method"] for request in unity.requests])
        expected = [{"method": request["method"], "params": request["params"]} for request in singles.requests]
        self.assertEqual({"requests": expected, "on_error": "continue"}, unity.requests[0]["params"])

    def test_disallowed_tool_is_refused_without_any_call(self) -> None:
        cases = {
            "scene_manager save": {"tool": "unity_scene_manager", "action": "save"},
            "wait": {"tool": "wait", "condition": "editor_idle"},
            "dump_scene_graph": {"tool": "dump_scene_graph"},
            "search_manager semantic": {"tool": "search_manager", "strategy": "semantic", "query": "x"},
            "search_manager nope": {"tool": "search_manager", "strategy": "nope"},
            "hierarchy_manager batch": {"tool": "hierarchy_manager", "action": "batch", "operations": [CREATE]},
            "hierarchy_manager get": {"tool": "hierarchy_manager", "action": "get", "instance_id": 7},
            "no_such_tool add": {"tool": "no_such_tool", "action": "add"},
        }
        for label, operation in cases.items():
            with self.subTest(label=label):
                self._assert_refused(
                    [CREATE, operation, {"tool": "wait"}], f"Operation 1 ({label}) cannot run in a batch. Allowed: "
                )

    def test_invalid_action_is_refused_without_any_call(self) -> None:
        for tool in ("hierarchy_manager", "component_manager"):
            start = f"Operation 1 ({tool}): "
            with self.subTest(tool=tool):
                self._assert_refused([CREATE, {"tool": tool, "action": "nope"}, ADD], start + "Invalid action: nope.")
                self._assert_refused([CREATE, {"tool": tool}, ADD], start + "'action' must be a string, got null.")
                self._assert_refused([CREATE, {"tool": tool, "action": ["add"]}, ADD], start + "'action' must be a")
        self._assert_refused([{"tool": "invoke_method"}], "Operation 0 (invoke_method): 'method_name' must be a")
        self._assert_refused([{"tool": "search_manager"}], "Operation 0 (search_manager): 'strategy' must be a")

    def test_text_of_the_route_is_kept(self) -> None:
        text = self._assert_refused([{**ADD, "action": "set_property", "property_name": "m_Range"}], "Operation 0 (")
        expected = "set_property needs value. Send null to clear a reference. Nothing was changed."
        self.assertEqual(f"Operation 0 (component_manager): {expected}", text)

    def test_create_with_transform_is_never_half_applied(self) -> None:
        for action in ("create_empty", "create"):
            for key in TRANSFORM_KEYS:
                with self.subTest(action=action, key=key):
                    unity = _FakeUnity()
                    response = _batch(unity, [{**CREATE, "action": action, key: [1, 2, 3]}])
                    if "error" in response:
                        start = "Operation 0 (hierarchy_manager create_empty)"
                        self.assertTrue(response["error"]["message"].startswith(start), response)
                        self.assertEqual([], unity.requests)
                    else:
                        self.assertEqual(1, len(unity.requests))
                        self.assertIn([1, 2, 3], unity.requests[0]["params"]["requests"][0]["params"].values())

        unity = _FakeUnity()
        self.assertIn("result", _batch(unity, [{**CREATE, "position": None}]))
        self.assertEqual({"name": "Lamp"}, unity.requests[0]["params"]["requests"][0]["params"])

    def test_bad_operations_are_refused(self) -> None:
        shape = "Invalid params: 'operations' must be an array of 1 to 50 objects, got "
        allowed = "Allowed: hierarchy_manager, component_manager, invoke_method, search_manager (path, regex). "
        cases: list[tuple[Any, str]] = [
            (None, f"{shape}null. {NOTHING}"),
            ("[]", f"{shape}string. {NOTHING}"),
            ({}, f"{shape}object. {NOTHING}"),
            ([], f"Invalid params: 'operations' is empty. {NOTHING}"),
            (
                [ADD] * 51,
                f"Invalid params: 'operations' takes at most 50 entries, got 51. Send them in several batches. {NOTHING}",
            ),
            ([ADD, "x"], f"Operation 1 must be an object, got string. {NOTHING}"),
            ([ADD, {"action": "add"}], f"Operation 1 has no 'tool'. {allowed}{NOTHING}"),
            ([ADD, {"tool": 3, "action": "add"}], f"Operation 1 has no 'tool'. {allowed}{NOTHING}"),
        ]
        for operations, text in cases:
            with self.subTest(text=text):
                self.assertEqual(text, self._assert_refused(operations, text))
        for on_error in ("maybe", "Stop", "", 3, ["stop"]):
            with self.subTest(on_error=on_error):
                start = "Invalid params: 'on_error' must be one of: stop, continue"
                self._assert_refused([ADD], start, on_error=on_error)

    def test_default_is_not_continue(self) -> None:
        for more in ({}, {"on_error": None}):
            unity = _FakeUnity()
            _batch(unity, [ADD], **more)
            self.assertNotIn(unity.requests[0]["params"]["on_error"], (None, "continue"))

    def test_recorder_is_reset_after_an_error(self) -> None:
        def broken(_args: dict[str, Any]) -> dict[str, Any]:
            raise RuntimeError("boom")

        unity = _FakeUnity()
        with patch.dict(routes_batch._BATCH_ROUTES, {"component_manager": broken}):
            self.assertRaises(RuntimeError, _batch, unity, [ADD])
        self.assertEqual([], unity.requests)
        _single(unity, ADD)
        self.assertEqual(1, len(unity.requests))
        _batch(unity, [{**ADD, "action": "nope"}])
        _single(unity, ADD)
        self.assertEqual(["add_component"] * 2, [request["method"] for request in unity.requests])


class BatchAnswerTests(unittest.TestCase):
    def _rows(self, operations: list[Any], answer: dict[str, Any]) -> dict[str, Any]:
        return _batch(_FakeUnity(lambda _request: {"result": answer}), operations)["result"]

    def test_rows_carry_reads_and_errors(self) -> None:
        find = {"tool": "search_manager", "strategy": "path", "query": "/Lamp"}
        invoke = {"tool": "invoke_method", "instance_id": 7, "method_name": "State"}
        found = {"status": "Success", "data": {"name": "Lamp", "instance_id": -5}}
        errors = [{"field": "x", "error": "no"}]
        entries = [
            {"status": "Partial", "updated_count": 1, "errors": errors},
            {"status": "Success", "message": "made", "data": {"name": "Lamp", "instance_id": -5}},
            found,
            {"status": "Skipped", "ok": False},
            {"status": "Error", "message": "Object not found"},
            SKIPPED,
        ]
        answer = {**_summary(entries, failed=(0, 4), skipped=1), "message": "m", "later_key": 1}
        operations = [{**ADD, "action": "update_properties"}, CREATE, find, invoke, ADD, ADD]

        result = self._rows(operations, answer)

        self.assertEqual({key: value for key, value in answer.items() if key != "results"}, _without_rows(result))
        single = _single(_FakeUnity(lambda _request: {"result": found}), find)["result"]
        self.assertEqual(
            [
                {
                    "index": 0,
                    "ok": False,
                    "error": "Not everything was applied, see errors.",
                    "updated_count": 1,
                    "errors": errors,
                },
                {"index": 1, "ok": True, "instance_id": -5},
                {"index": 2, "ok": True, "result": single},
                {"index": 3, "ok": True, "result": {"status": "Skipped", "ok": False}},
                {"index": 4, "ok": False, "error": "Object not found"},
            ],
            result["results"],
        )

    def test_reads_look_like_the_single_call(self) -> None:
        operation = {**ADD, "action": "read_fields", "fields": ["a", "b"]}
        for entry, expected in (
            ({"a": 1}, {"status": "Success", "values": {"a": 1}, "unreadable_fields": ["b"]}),
            (None, None),
        ):
            row = self._rows([operation], _summary([entry]))["results"][0]
            self.assertEqual({"index": 0, "ok": True, "result": expected}, row)

    def test_read_that_the_route_cannot_use_keeps_the_entry(self) -> None:
        operation = {**ADD, "action": "read_fields", "fields": ["a"]}
        for entry in ("a text", ["a", 1]):
            with self.subTest(entry=entry):
                row = self._rows([operation], _summary([entry]))["results"][0]
                self.assertEqual({"index": 0, "ok": True, "result": entry}, row)

    def test_rows_of_writes_keep_our_keys(self) -> None:
        cases = [
            (True, {"index": 9, "ok": False, "error": "e", "result": 1, "name": "A", "errors": []}, {"name": "A"}),
            (True, "Success", {}),
            (True, None, {}),
            (True, [1], {}),
            (False, "No data provided", {"error": "No data provided"}),
            (
                False,
                {"status": "Partial", "data": {"instance_id": -5}, "errors": [1]},
                {"error": "Not everything was applied, see errors.", "instance_id": -5, "errors": [1]},
            ),
        ]
        for ok, entry, more in cases:
            with self.subTest(entry=entry):
                row = self._rows([ADD], _summary([entry], failed=() if ok else (0,)))["results"][0]
                self.assertEqual({"index": 0, "ok": ok, **more}, row)

    def test_batch_that_never_started_has_no_rows(self) -> None:
        answer = {**_summary([SKIPPED], skipped=1), "status": "Failed", "code": "busy", "outcome": "not_applied"}
        self.assertEqual({**answer, "results": []}, self._rows([ADD], answer))

    def test_old_package_is_unknown_not_success(self) -> None:
        response = _batch(_FakeUnity(lambda _request: {"result": {"results": [{"status": "Success"}]}}), [ADD])
        self.assertEqual({"code": "unknown", "outcome": "unknown", "retryable": False}, response["error"]["data"])
        self.assertIn("older than this bridge: it ran all 1 operations", response["error"]["message"])

    def test_answer_that_does_not_fit_is_unknown(self) -> None:
        good = _summary([{"status": "Success"}])
        for answer in ({**good, "results": None}, {**good, "results": []}, {**good, "skipped": None}):
            with self.subTest(answer=answer):
                response = _batch(_FakeUnity(lambda _request, answer=answer: {"result": answer}), [ADD])
                self.assertEqual("unknown", response["error"]["data"]["outcome"])

    def test_broken_connection_says_unknown(self) -> None:
        for reason, unknown in ((ConnectionResetError("reset"), True), (ConnectionRefusedError("refused"), False)):
            with self.subTest(reason=reason), patch.object(_transport.logger, "warning"):

                def fail(_request: Any, reason: OSError = reason) -> Any:
                    raise urllib.error.URLError(reason)

                message = _batch(_FakeUnity(fail), [ADD])["error"]["message"]
                self.assertIs(unknown, "UNKNOWN" in message)

        data = {"code": "timeout", "outcome": "unknown", "retryable": False}
        error = {"code": -32000, "message": "'batch_execute' is STILL RUNNING.", "data": data}
        self.assertEqual({"error": error}, _batch(_FakeUnity(lambda _request: {"error": error}), [ADD]))


def _without_rows(result: dict[str, Any]) -> dict[str, Any]:
    return {key: value for key, value in result.items() if key != "results"}


if __name__ == "__main__":
    unittest.main()
