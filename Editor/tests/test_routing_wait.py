from __future__ import annotations

import unittest
from typing import Any
from unittest.mock import call, patch

from nexus_bridge import routing
from nexus_bridge.schemas import MCP_TOOLS


def _idle(reason: str, compile_epoch: int, reload_epoch: int, ready: bool = True) -> dict[str, Any]:
    return {
        "result": {
            "ready": ready,
            "reason": reason,
            "reconnect": reason == "domain_reload",
            "epoch": {"compile": compile_epoch, "reload": reload_epoch},
            "is_idle": ready,
        }
    }


OLD_CODE = "The code does not compile; Unity runs the OLD code."


def _broken(reason: str, compile_epoch: int, reload_epoch: int, ready: bool = True) -> dict[str, Any]:
    answer = _idle(reason, compile_epoch, reload_epoch, ready)
    answer["result"]["compile_failed"] = True
    return answer


class _Clock:
    def __init__(self) -> None:
        self.now = 0.0

    def time(self) -> float:
        return self.now

    def sleep(self, seconds: float) -> None:
        self.now += seconds


class WaitForCompilationTests(unittest.TestCase):
    def _run(self, responses: list[dict[str, Any] | None], timeout: float = 30.0) -> tuple[dict[str, Any], Any]:
        clock = _Clock()
        with (
            patch("nexus_bridge._transport.call_unity", side_effect=responses) as mock_call_unity,
            patch("nexus_bridge.routes_editor.time.time", clock.time),
            patch("nexus_bridge.routes_editor.time.sleep", clock.sleep),
        ):
            response: dict[str, Any] = routing._wait_for_compilation(timeout=timeout)
        return response, mock_call_unity

    def test_already_ready_returns_without_refresh(self) -> None:
        response, mock_call_unity = self._run([_idle("already_ready", 3, 4)])
        self.assertEqual("Ready", response["result"]["status"])
        self.assertTrue(response["result"]["ready"])
        self.assertEqual("already_ready", response["result"]["reason"])
        self.assertEqual({"compile": 3, "reload": 4}, response["result"]["epoch"])
        mock_call_unity.assert_called_once_with("is_editor_idle")

    def test_script_write_does_not_accept_ready_until_epoch_advances(self) -> None:
        response, mock_call_unity = self._run(
            [
                _idle("script_write", 3, 4, ready=False),
                _idle("ready", 3, 4),
                None,
                _idle("ready", 4, 5),
            ]
        )
        self.assertEqual("Ready", response["result"]["status"])
        self.assertEqual({"compile": 4, "reload": 5}, response["result"]["epoch"])
        self.assertEqual(4, mock_call_unity.call_count)
        self.assertNotIn(call("refresh_asset_database"), mock_call_unity.call_args_list)
        self.assertNotIn(call("initialize"), mock_call_unity.call_args_list)

    def test_noop_already_ready_is_accepted_after_script_write(self) -> None:
        response, _mock_call_unity = self._run(
            [
                _idle("script_write", 1, 1, ready=False),
                _idle("already_ready", 1, 1),
            ]
        )
        self.assertEqual("Ready", response["result"]["status"])
        self.assertEqual("already_ready", response["result"]["reason"])

    def test_connection_loss_is_not_success(self) -> None:
        response, mock_call_unity = self._run([None, None], timeout=0.3)
        self.assertEqual("Timeout", response["result"]["status"])
        self.assertFalse(response["result"]["ready"])
        self.assertEqual("domain_reload", response["result"]["reason"])
        self.assertGreaterEqual(mock_call_unity.call_count, 2)
        self.assertNotIn(call("refresh_asset_database"), mock_call_unity.call_args_list)

    def test_legacy_idle_payload_without_epoch_is_not_success(self) -> None:
        legacy = {"result": {"is_idle": True, "is_compiling": False, "is_updating": False}}
        response, _mock_call_unity = self._run([legacy, legacy, legacy], timeout=0.3)
        self.assertEqual("Timeout", response["result"]["status"])
        self.assertFalse(response["result"]["ready"])

    def test_wait_route_delegates_compilation_condition_to_helper(self) -> None:
        expected_response: dict[str, Any] = {"result": {"status": "Ready", "time_waited_seconds": 4.5}}

        with (
            patch(
                "nexus_bridge.routes_editor._wait_for_compilation", return_value=expected_response
            ) as mock_wait_for_compilation,
            patch("nexus_bridge.routes_editor.time.time", return_value=55.0),
        ):
            response: dict[str, Any] = routing.route_tool("wait", {"condition": "compilation", "timeout_seconds": 12.0})

        self.assertEqual(expected_response, response)
        mock_wait_for_compilation.assert_called_once_with(timeout=12.0, start_time=55.0)

    def test_wait_passes_the_scene_report_on(self) -> None:
        scenes = [{"path": "Assets/Main.unity", "result": "reloaded"}]
        poll = _idle("already_ready", 1, 1)
        poll["result"]["scenes"] = scenes
        response, _mock_call_unity = self._run([poll])
        self.assertEqual("Ready", response["result"]["status"])
        self.assertEqual(scenes, response["result"].get("scenes"))

        response, _mock_call_unity = self._run([_idle("already_ready", 1, 1)])
        self.assertNotIn("scenes", response["result"])

        poll["result"].update(ready=False, reason="script_write")
        response, _mock_call_unity = self._run([poll, poll, poll], timeout=0.3)
        self.assertEqual("Timeout", response["result"]["status"])
        self.assertNotIn("scenes", response["result"], "the list could be the one of an older refresh")

    def test_write_and_compile_passes_the_scene_report_on(self) -> None:
        scenes = [{"path": "Assets/Main.unity", "result": "conflict", "reason": "unsaved_scene"}]
        args = {"files": [{"path": "Assets/Probe.cs", "content": "// probe"}]}
        for report in (scenes, None):
            poll = _idle("already_ready", 1, 1)
            if report:
                poll["result"]["scenes"] = report
            answers = {"is_editor_idle": poll, "read_logs": {"result": {"logs": []}}}
            with patch(
                "nexus_bridge._transport.call_unity",
                side_effect=lambda method, _params=None, known=answers: known.get(method, {"result": {}}),
            ):
                result = routing.route_tool("write_and_compile", args)["result"]
            self.assertEqual("Ready", result["status"])
            self.assertEqual(report, result.get("scenes"))

    def _delivered(self, tool: str, args: dict[str, Any], poll: dict[str, Any]) -> tuple[dict[str, Any], list[Any]]:
        """Call the tool; return its result and the scene lists that the bridge named as delivered."""
        calls: list[Any] = []

        def answer(method: str, params: dict[str, Any] | None = None) -> dict[str, Any]:
            if method != "is_editor_idle":
                return {"result": {"logs": []}}
            if params:
                calls.append(params["delivered_scenes"])
            return poll

        clock = _Clock()
        with (
            patch("nexus_bridge._transport.call_unity", side_effect=answer),
            patch("nexus_bridge.routes_editor.time.time", clock.time),
            patch("nexus_bridge.routes_editor.time.sleep", clock.sleep),
        ):
            return routing.route_tool(tool, args)["result"], calls

    def test_an_answer_with_scenes_tells_unity_that_they_are_delivered(self) -> None:
        scenes = [{"path": "Assets/Main.unity", "result": "reloaded"}]
        poll = _idle("already_ready", 1, 1)
        poll["result"]["scenes"] = scenes
        files = {"files": [{"path": "Assets/Probe.cs", "content": "// probe"}]}
        for tool, args in (("wait", {"condition": "compilation"}), ("write_and_compile", files)):
            with self.subTest(tool=tool):
                result, delivered = self._delivered(tool, args, poll)
                self.assertEqual(scenes, result.get("scenes"))
                self.assertEqual([scenes], delivered)

    def test_an_answer_without_scenes_leaves_them_for_the_next_one(self) -> None:
        blocked = _idle("script_write", 1, 1, ready=False)
        blocked["result"]["scenes"] = [{"path": "Assets/Main.unity", "result": "reloaded"}]
        idle = _idle("already_ready", 1, 1)
        idle["result"]["scenes"] = blocked["result"]["scenes"]
        for condition, poll in (("compilation", blocked), ("editor_idle", idle)):
            with self.subTest(condition=condition):
                args = {"condition": condition, "timeout_seconds": 1}
                result, delivered = self._delivered("wait", args, poll)
                self.assertNotIn("scenes", result)
                self.assertEqual([], delivered)

    def test_compilation_wait_fails_when_code_is_broken(self) -> None:
        polls = (
            [_broken("already_ready", 5, 4)],
            [_idle("script_write", 4, 4, ready=False), None, _broken("ready", 5, 4)],
        )
        for responses in polls:
            with self.subTest(polls=len(responses)):
                result = self._run(responses)[0]["result"]
                self.assertEqual("Failed", result["status"])
                self.assertIs(False, result["ready"])
                self.assertEqual("compile_errors", result.get("code"))
                self.assertIs(True, result.get("compile_failed"))
                self.assertIn(OLD_CODE, result.get("hint", ""))

    def test_compilation_wait_is_ready_when_code_compiles(self) -> None:
        blocked = _broken("script_write", 4, 4, ready=False)
        repaired = _idle("ready", 5, 5)
        repaired["result"]["compile_failed"] = False
        result = self._run([blocked, repaired])[0]["result"]
        self.assertEqual("Ready", result["status"])
        for key in ("code", "compile_failed", "hint"):
            self.assertNotIn(key, result)

    def test_broken_code_ends_the_wait_without_a_new_epoch(self) -> None:
        blocked = _idle("script_write", 4, 4, ready=False)
        result = self._run([blocked, *[_broken("ready", 4, 4)] * 200])[0]["result"]
        self.assertEqual("Failed", result["status"])
        self.assertEqual("compile_errors", result.get("code"))

    def test_broken_code_keeps_the_scene_report(self) -> None:
        scenes = [{"path": "Assets/Main.unity", "result": "reloaded"}]
        poll = _broken("ready", 5, 4)
        poll["result"]["scenes"] = scenes
        files = {"files": [{"path": "Assets/Probe.cs", "content": "// probe"}]}
        for tool, args in (("wait", {"condition": "compilation"}), ("write_and_compile", files)):
            with self.subTest(tool=tool):
                result, delivered = self._delivered(tool, args, poll)
                self.assertEqual("Failed", result["status"])
                self.assertEqual(scenes, result.get("scenes"))
                self.assertEqual([scenes], delivered)

    def test_editor_idle_wait_names_broken_code(self) -> None:
        for poll, keys in ((_broken("ready", 5, 4), True), (_idle("ready", 5, 4), False)):
            with self.subTest(broken=keys), patch("nexus_bridge._transport.call_unity", return_value=poll):
                result = routing.route_tool("wait", {"condition": "editor_idle"})["result"]
                self.assertEqual("Ready", result["status"])
                self.assertEqual(keys, result.get("compile_failed", False))
                self.assertEqual(keys, OLD_CODE in result.get("hint", ""))
                self.assertEqual(keys, "hint" in result)


class UiAutomationRoutingTests(unittest.TestCase):
    def test_ui_automation_routes_hierarchy_traversal_caps(self) -> None:
        with patch("nexus_bridge._transport.call_unity", return_value={"result": {"ok": True}}) as mock_call_unity:
            routing.route_tool(
                "ui_automation",
                {
                    "action": "get_hierarchy",
                    "window_title": "Nexus Unity",
                    "deep": True,
                    "max_depth": 5,
                    "max_elements": 50,
                },
            )
            mock_call_unity.assert_called_with(
                "ui_get_hierarchy",
                {"window_title": "Nexus Unity", "deep": True, "max_depth": 5, "max_elements": 50},
            )

    def test_ui_automation_routes_query_traversal_caps(self) -> None:
        with patch("nexus_bridge._transport.call_unity", return_value={"result": {"ok": True}}) as mock_call_unity:
            routing.route_tool(
                "ui_automation",
                {"action": "query", "window_title": "Nexus Unity", "name": "Button", "max_depth": 4, "max_results": 10},
            )
            mock_call_unity.assert_called_with(
                "ui_query_elements",
                {"window_title": "Nexus Unity", "name": "Button", "max_depth": 4, "max_results": 10},
            )

    def test_ui_automation_routes_snapshot_traversal_caps(self) -> None:
        with patch("nexus_bridge._transport.call_unity", return_value={"result": {"ok": True}}) as mock_call_unity:
            routing.route_tool(
                "ui_automation",
                {
                    "action": "capture_window_snapshot",
                    "window_title": "Nexus Unity",
                    "include_hierarchy": True,
                    "max_depth": 3,
                    "max_elements": 20,
                },
            )
            mock_call_unity.assert_called_with(
                "ui_capture_window_snapshot",
                {"window_title": "Nexus Unity", "include_hierarchy": True, "max_depth": 3, "max_elements": 20},
            )

    def test_ui_automation_preserves_zero_caps(self) -> None:
        with patch("nexus_bridge._transport.call_unity", return_value={"result": {"ok": True}}) as mock_call_unity:
            routing.route_tool(
                "ui_automation",
                {"action": "get_hierarchy", "window_title": "Nexus Unity", "max_depth": 0, "max_elements": 0},
            )
            mock_call_unity.assert_called_with(
                "ui_get_hierarchy",
                {"window_title": "Nexus Unity", "max_depth": 0, "max_elements": 0},
            )


class WaitForSecondsTests(unittest.TestCase):
    REFUSED = "seconds must be a number from 0 to 45. Call wait again for a longer pause."

    def _wait(self, **args: Any) -> tuple[dict[str, Any], _Clock, Any]:
        clock = _Clock()
        with (
            patch("nexus_bridge._transport.call_unity") as mock_call_unity,
            patch("nexus_bridge.routes_editor.time.time", clock.time),
            patch("nexus_bridge.routes_editor.time.sleep", clock.sleep),
        ):
            response: dict[str, Any] = routing.route_tool("wait", {"condition": "seconds", **args})
        return response, clock, mock_call_unity

    def _assert_refused(self, **args: Any) -> None:
        response, clock, mock_call_unity = self._wait(**args)
        self.assertEqual({"error": {"code": -32602, "message": self.REFUSED}}, response)
        self.assertEqual(0, clock.now)
        mock_call_unity.assert_not_called()

    def test_wait_seconds_sleeps_without_calling_unity(self) -> None:
        response, clock, mock_call_unity = self._wait(seconds=2.5)
        self.assertEqual({"result": {"status": "Ready", "time_waited_seconds": 2.5}}, response)
        self.assertEqual(2.5, clock.now)
        mock_call_unity.assert_not_called()

    def test_wait_seconds_accepts_both_limits(self) -> None:
        for seconds in (0, 45):
            with self.subTest(seconds=seconds):
                response, clock, _mock_call_unity = self._wait(seconds=seconds, timeout_seconds=1)
                self.assertEqual("Ready", response["result"]["status"])
                self.assertEqual(seconds, clock.now, "timeout_seconds does not cut the pause")

    def test_wait_seconds_above_45_is_rejected(self) -> None:
        for seconds in (45.1, 60):
            with self.subTest(seconds=seconds):
                self._assert_refused(seconds=seconds)

    def test_wait_seconds_needs_a_number(self) -> None:
        with self.subTest("missing"):
            self._assert_refused()
        with self.subTest("missing, with timeout_seconds"):
            self._assert_refused(timeout_seconds=5)
        for seconds in (None, True, "2.5", [2], -1, float("nan"), float("inf")):
            with self.subTest(seconds=seconds):
                self._assert_refused(seconds=seconds)

    def test_invalid_condition_lists_all_conditions(self) -> None:
        tool = next(tool for tool in MCP_TOOLS if tool["name"] == "unity_wait")
        response = routing.route_tool("wait", {"condition": "nonsense"})
        listed = response["error"]["message"].split("Valid actions: ")[1].split(", ")
        self.assertEqual(tool["inputSchema"]["properties"]["condition"]["enum"], listed)


if __name__ == "__main__":
    unittest.main()
