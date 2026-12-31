from __future__ import annotations

import unittest
from typing import Any
from unittest.mock import call, patch

from nexus_bridge import routing


class WriteAndCompileTests(unittest.TestCase):
    def test_write_and_compile_returns_write_errors_without_waiting(self) -> None:
        files = [
            {"path": "Assets/One.cs", "content": "one"},
            {"path": "Assets/Two.cs", "content": "two"},
        ]
        call_results: list[dict[str, Any] | None] = [
            None,
            {"error": {"code": -32000, "message": "disk full"}},
            {"result": {"ok": True}},
        ]

        with (
            patch("nexus_bridge._transport.call_unity", side_effect=call_results) as mock_call_unity,
            patch("nexus_bridge.routes_editor._wait_for_compilation") as mock_wait_for_compilation,
        ):
            response: dict[str, Any] = routing._route_write_and_compile({"files": files, "confirm": True})

        self.assertEqual("Failed", response["result"]["status"])
        self.assertEqual("Failed to write some files", response["result"]["message"])
        self.assertEqual(
            [{"path": "Assets/One.cs", "error": {"code": -32000, "message": "disk full"}}],
            response["result"]["errors"],
        )
        mock_wait_for_compilation.assert_not_called()
        self.assertEqual(
            [
                call("clear_logs"),
                call("write_file", {"path": "Assets/One.cs", "content": "one", "confirm": True}),
                call("write_file", {"path": "Assets/Two.cs", "content": "two", "confirm": True}),
            ],
            mock_call_unity.call_args_list,
        )

    def test_write_and_compile_waits_and_filters_compiler_errors(self) -> None:
        files = [{"path": "Assets/Test.cs", "content": "class Test {}"}]
        wait_response: dict[str, Any] = {"result": {"status": "Ready", "time_waited_seconds": 1.5}}
        log_response: dict[str, Any] = {
            "result": {
                "logs": [
                    {"Type": "Error", "Message": "compile failed"},
                    {"Type": "Assert", "Message": "assertion"},
                    {"Type": "Log", "Message": "ignore"},
                ]
            }
        }

        with (
            patch("nexus_bridge.routes_editor.time.time", return_value=10.0),
            patch(
                "nexus_bridge._transport.call_unity", side_effect=[None, {"result": {"ok": True}}, log_response]
            ) as mock_call_unity,
            patch(
                "nexus_bridge.routes_editor._wait_for_compilation", return_value=wait_response
            ) as mock_wait_for_compilation,
        ):
            response: dict[str, Any] = routing._route_write_and_compile({"files": files, "confirm": True})

        self.assertEqual("Failed", response["result"]["status"])
        self.assertEqual(1.5, response["result"]["time_waited_seconds"])
        self.assertEqual(
            [
                {"Type": "Error", "Message": "compile failed"},
                {"Type": "Assert", "Message": "assertion"},
            ],
            response["result"]["compiler_errors"],
        )
        mock_wait_for_compilation.assert_called_once_with(timeout=90, start_time=10.0)
        self.assertEqual(
            [
                call("clear_logs"),
                call("write_file", {"path": "Assets/Test.cs", "content": "class Test {}", "confirm": True}),
                call("read_logs", {"count": 200}),
            ],
            mock_call_unity.call_args_list,
        )


class RunTestsWaitTests(unittest.TestCase):
    def test_run_tests_wait_returns_success_when_new_results_appear(self) -> None:
        call_results: list[dict[str, Any]] = [
            {"result": {"status": "Success", "timestamp_utc": "2026-06-11T00:00:00Z"}},
            {"result": {"status": "Submitted", "result_path": "/tmp/TestResults.xml"}},
            {"result": {"status": "Success", "timestamp_utc": "2026-06-11T00:00:03Z"}},
        ]

        with (
            patch("nexus_bridge._transport.call_unity", side_effect=call_results) as mock_call_unity,
            patch("nexus_bridge.routes_editor.time.time", side_effect=[100.0, 100.0, 103.25]),
            patch("nexus_bridge.routes_editor.time.sleep") as mock_sleep,
        ):
            response: dict[str, Any] = routing._run_tests_wait({})

        self.assertEqual("Success", response["result"]["status"])
        self.assertEqual(3.25, response["result"]["time_waited_seconds"])
        self.assertEqual("2026-06-11T00:00:03Z", response["result"]["timestamp_utc"])
        mock_sleep.assert_not_called()
        mock_call_unity.assert_has_calls(
            [
                call("get_test_results"),
                call("run_tests", {"mode": "EditMode"}),
                call("get_test_results", {"result_path": "/tmp/TestResults.xml"}),
            ]
        )

    def test_run_tests_wait_accepts_legacy_success_trigger(self) -> None:
        call_results: list[dict[str, Any]] = [
            {"result": {"status": "Success", "timestamp_utc": "2026-06-11T00:00:00Z"}},
            {"result": {"status": "Success", "result_path": "/tmp/TestResults.xml"}},
            {"result": {"status": "Success", "timestamp_utc": "2026-06-11T00:00:03Z"}},
        ]

        with (
            patch("nexus_bridge._transport.call_unity", side_effect=call_results) as mock_call_unity,
            patch("nexus_bridge.routes_editor.time.time", side_effect=[100.0, 100.0, 103.25]),
        ):
            response: dict[str, Any] = routing._run_tests_wait({})

        self.assertEqual("Success", response["result"]["status"])
        self.assertEqual(3, mock_call_unity.call_count)

    def test_run_tests_wait_returns_timeout_when_results_do_not_change(self) -> None:
        call_results: list[dict[str, Any]] = [
            {"result": {"status": "Success", "timestamp_utc": "2026-06-11T00:00:00Z"}},
            {"result": {"status": "Submitted", "result_path": "/tmp/TestResults.xml"}},
            {"result": {"status": "Success", "timestamp_utc": "2026-06-11T00:00:00Z"}},
        ]

        with (
            patch("nexus_bridge._transport.call_unity", side_effect=call_results),
            patch("nexus_bridge.routes_editor.time.time", side_effect=[0.0, 0.0, 5.1, 5.1]),
            patch("nexus_bridge.routes_editor.time.sleep") as mock_sleep,
        ):
            response: dict[str, Any] = routing._run_tests_wait({"timeout_seconds": 5.0})

        self.assertEqual("Timeout", response["result"]["status"])
        self.assertEqual("/tmp/TestResults.xml", response["result"]["result_path"])
        self.assertEqual(5.1, response["result"]["time_waited_seconds"])
        self.assertEqual("Timed out waiting for a new Unity TestResults XML file.", response["result"]["message"])
        mock_sleep.assert_called_once_with(1.0)

    def test_run_tests_wait_keeps_polling_while_the_server_restarts(self) -> None:
        unreachable = {"error": {"code": -32000, "message": "Unity Server unreachable. Error: refused"}}
        call_results: list[dict[str, Any]] = [
            {"result": {"status": "Success", "timestamp_utc": "2026-06-11T00:00:00Z"}},
            {"result": {"status": "Submitted", "result_path": "/tmp/TestResults.xml"}},
            unreachable,
            unreachable,
            {"result": {"status": "Success", "timestamp_utc": "2026-06-11T00:00:09Z"}},
        ]

        with (
            patch("nexus_bridge._transport.call_unity", side_effect=call_results),
            patch("nexus_bridge.routes_editor.time.time", side_effect=[0.0, 0.0, 1.0, 2.0, 3.0]),
            patch("nexus_bridge.routes_editor.time.sleep") as mock_sleep,
        ):
            response: dict[str, Any] = routing._run_tests_wait({})

        self.assertEqual("2026-06-11T00:00:09Z", response["result"]["timestamp_utc"])
        self.assertEqual(2, mock_sleep.call_count)

    def test_run_tests_wait_reports_the_last_unreachable_error_on_timeout(self) -> None:
        unreachable = {"error": {"code": -32000, "message": "Unity Server unreachable. Error: refused"}}
        call_results: list[dict[str, Any]] = [
            {"result": {"status": "Success", "timestamp_utc": "2026-06-11T00:00:00Z"}},
            {"result": {"status": "Submitted"}},
            unreachable,
        ]

        with (
            patch("nexus_bridge._transport.call_unity", side_effect=call_results),
            patch("nexus_bridge.routes_editor.time.time", side_effect=[0.0, 0.0, 5.1, 5.1]),
            patch("nexus_bridge.routes_editor.time.sleep"),
        ):
            response: dict[str, Any] = routing._run_tests_wait({"timeout_seconds": 5.0})

        self.assertEqual("Timeout", response["result"]["status"])
        self.assertEqual(unreachable["error"]["message"], response["result"]["last_error"])

    def test_run_tests_wait_returns_other_errors_immediately(self) -> None:
        refused = {"error": {"code": -32000, "message": "Unity Server returned HTTP 403 Forbidden."}}
        call_results: list[dict[str, Any]] = [
            {"result": {"status": "Success", "timestamp_utc": "2026-06-11T00:00:00Z"}},
            {"result": {"status": "Submitted"}},
            refused,
        ]

        with (
            patch("nexus_bridge._transport.call_unity", side_effect=call_results),
            patch("nexus_bridge.routes_editor.time.time", side_effect=[0.0, 0.0]),
        ):
            response: dict[str, Any] = routing._run_tests_wait({})

        self.assertEqual(refused, response)

    def test_run_tests_wait_returns_non_submitted_trigger_without_polling(self) -> None:
        call_results: list[dict[str, Any]] = [
            {"result": {"status": "Success", "timestamp_utc": "2026-06-11T00:00:00Z"}},
            {"result": {"status": "Error", "message": "A test run is already active."}},
        ]

        with patch("nexus_bridge._transport.call_unity", side_effect=call_results) as mock_call_unity:
            response: dict[str, Any] = routing._run_tests_wait({})

        self.assertEqual("Error", response["result"]["status"])
        self.assertEqual("A test run is already active.", response["result"]["message"])
        mock_call_unity.assert_has_calls(
            [
                call("get_test_results"),
                call("run_tests", {"mode": "EditMode"}),
            ]
        )
        self.assertEqual(2, mock_call_unity.call_count)

    def _run_with_clock(self, answers: list[dict[str, Any]], clock: list[float]) -> tuple[dict[str, Any], int]:
        """The answer of run_tests_wait with a limit of 5 s, and how many calls it sent."""
        with (
            patch("nexus_bridge._transport.call_unity", side_effect=answers) as mock_call_unity,
            patch("nexus_bridge.routes_editor.time.time", side_effect=clock),
            patch("nexus_bridge.routes_editor.time.sleep"),
        ):
            return routing._run_tests_wait({"timeout_seconds": 5.0}), mock_call_unity.call_count

    def test_run_tests_wait_keeps_polling_while_the_main_thread_is_busy(self) -> None:
        new_results = {"result": {"status": "Success", "timestamp_utc": "2026-06-11T00:00:09Z"}}
        answers = [
            _OLD_RESULTS,
            {"result": {"status": "Submitted"}},
            _main_thread_timeout("not_applied"),
            new_results,
        ]

        response, _ = self._run_with_clock(answers, [0.0, 0.0, 1.0, 2.0])

        self.assertEqual("2026-06-11T00:00:09Z", response["result"]["timestamp_utc"])

    def test_run_tests_wait_reports_the_busy_main_thread_on_timeout(self) -> None:
        busy = _main_thread_timeout("unknown")

        response, _ = self._run_with_clock(
            [_OLD_RESULTS, {"result": {"status": "Submitted"}}, busy], [0.0, 0.0, 5.1, 5.1]
        )

        self.assertEqual("Timeout", response["result"]["status"])
        self.assertEqual(busy["error"]["message"], response["result"]["last_error"])

    def test_run_tests_wait_starts_nothing_when_the_first_read_times_out(self) -> None:
        busy = _main_thread_timeout("not_applied")

        response, calls = self._run_with_clock([busy, {"result": {"status": "Submitted"}}, _OLD_RESULTS], [0.0] * 5)

        self.assertEqual((busy, 1), (response, calls))


_OLD_RESULTS: dict[str, Any] = {"result": {"status": "Success", "timestamp_utc": "2026-06-11T00:00:00Z"}}


def _main_thread_timeout(outcome: str) -> dict[str, Any]:
    """The server's error for a call that did not start in time, or that is still running."""
    not_started = outcome == "not_applied"
    message = "Unity was busy for 40 s" if not_started else "'get_test_results' is STILL RUNNING"
    data = {"code": "timeout", "outcome": outcome, "retryable": not_started}
    return {"error": {"code": -32000, "message": message, "data": data}}


class PlayAndPauseStateTests(unittest.TestCase):
    def test_play_without_state_is_an_error_and_calls_nothing(self) -> None:
        self._assert_refused(
            "play", "play needs state: true to enter Play Mode, false to leave it. Nothing was changed."
        )

    def test_pause_without_state_is_an_error_and_calls_nothing(self) -> None:
        self._assert_refused("pause", "pause needs state: true to pause, false to continue. Nothing was changed.")

    def test_play_and_pause_forward_false(self) -> None:
        for action, method in (("play", "toggle_play_mode"), ("pause", "pause_play_mode")):
            with (
                self.subTest(action=action),
                patch("nexus_bridge._transport.call_unity", return_value={"result": {"ok": True}}) as mock_call_unity,
            ):
                response = routing.route_tool("editor_controller", {"action": action, "state": False})

                self.assertEqual({"result": {"ok": True}}, response)
                mock_call_unity.assert_called_once_with(method, {"value": False})

    def _assert_refused(self, action: str, message: str) -> None:
        for args in ({"action": action}, {"action": action, "state": None}):
            with self.subTest(args=args), patch("nexus_bridge._transport.call_unity") as mock_call_unity:
                response = routing.route_tool("editor_controller", args)

                self.assertEqual({"error": {"code": -32602, "message": message}}, response)
                mock_call_unity.assert_not_called()


class WriteErrorTests(unittest.TestCase):
    def test_write_errors_have_no_stack_trace(self) -> None:
        failed = {"error": {"code": -32000, "message": "disk full", "data": {"stackTrace": "at X"}}}
        with patch("nexus_bridge._transport.call_unity", return_value=failed):
            response = routing._route_write_and_compile({"files": [{"path": "Assets/A.cs", "content": "a"}]})

        self.assertEqual({"code": -32000, "message": "disk full"}, response["result"]["errors"][0]["error"])


class WaitArgumentTests(unittest.TestCase):
    def _assert_refused(self, response: dict[str, Any], mock_call_unity: Any) -> None:
        self.assertEqual(-32602, response["error"]["code"])
        self.assertIn("must be a number", response["error"]["message"])
        mock_call_unity.assert_not_called()

    def test_run_tests_wait_rejects_text_numbers_before_the_run_starts(self) -> None:
        failed = {"error": {"code": -1, "message": "x"}}
        for args in ({"timeout_seconds": "5"}, {"poll_interval_seconds": "1"}):
            with (
                self.subTest(args=args),
                patch("nexus_bridge._transport.call_unity", return_value=failed) as mock_call_unity,
            ):
                self._assert_refused(routing._run_tests_wait(args), mock_call_unity)

    def test_run_tests_wait_null_means_default(self) -> None:
        submitted = {"result": {"status": "Submitted"}}
        with (
            patch("nexus_bridge._transport.call_unity", return_value=submitted),
            patch("nexus_bridge.routes_editor._poll_test_results", return_value=({"result": {}}, None)) as poll,
            patch("nexus_bridge.routes_editor.time.time", return_value=10.0),
        ):
            routing._run_tests_wait({})
            routing._run_tests_wait({"timeout_seconds": None, "poll_interval_seconds": None})

        without, with_null = poll.call_args_list
        self.assertEqual(without, with_null)

    def test_wait_checks_timeout_type_and_null_means_default(self) -> None:
        for timeout in ("5", True):
            with self.subTest(timeout=timeout), patch("nexus_bridge._transport.call_unity") as mock_call_unity:
                args = {"condition": "editor_idle", "timeout_seconds": timeout}
                self._assert_refused(routing._route_wait(args), mock_call_unity)

        with patch("nexus_bridge.routes_editor._wait_for_compilation") as wait:
            for args in ({}, {"timeout_seconds": None}, {"timeout_seconds": 0}):
                routing._route_wait({"condition": "compilation", **args})

        without, with_null, zero = (item.kwargs["timeout"] for item in wait.call_args_list)
        self.assertEqual(without, with_null)
        self.assertEqual(0, zero)


if __name__ == "__main__":
    unittest.main()
