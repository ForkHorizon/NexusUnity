"""Tests for the bridge JSON-RPC method table in nexus_unity_bridge.py."""

from __future__ import annotations

import importlib
import io
import os
import subprocess
import sys
import unittest
from typing import Any
from unittest.mock import patch

with patch.object(sys, "argv", ["nexus_unity_bridge.py"]):
    bridge: Any = importlib.import_module("nexus_unity_bridge")


class HandleRpcRequestTests(unittest.TestCase):
    def test_initialize_reports_server_info(self) -> None:
        response = bridge._handle_rpc_request({"method": "initialize", "id": 1})

        self.assertEqual(1, response["id"])
        self.assertEqual("NexusUnity-Bridge", response["result"]["serverInfo"]["name"])
        self.assertEqual("2024-11-05", response["result"]["protocolVersion"])

    def test_list_aliases_return_the_same_static_catalogs(self) -> None:
        for method in ("tools/list", "listTools", "list_tools"):
            with self.subTest(method=method):
                response = bridge._handle_rpc_request({"method": method, "id": 2})
                self.assertIs(bridge.STATIC_TOOLS, response["result"]["tools"])
        for method in ("resources/list", "listResources"):
            with self.subTest(method=method):
                response = bridge._handle_rpc_request({"method": method, "id": 3})
                self.assertIs(bridge.STATIC_RESOURCES, response["result"]["resources"])

    def test_read_resource_merges_the_resource_payload(self) -> None:
        with patch.object(bridge, "read_resource", return_value={"result": {"contents": []}}) as read:
            response = bridge._handle_rpc_request({"method": "readResource", "id": 4, "params": {"uri": "u"}})

        read.assert_called_once_with("u")
        self.assertEqual({"jsonrpc": "2.0", "id": 4, "result": {"contents": []}}, response)

    def test_tool_call_aliases_delegate_to_the_tool_handler(self) -> None:
        for method in ("tools/call", "callTool"):
            request = {"method": method, "id": 5}
            with self.subTest(method=method), patch.object(bridge, "_handle_tool_call", return_value={"ok": 1}) as call:
                self.assertEqual({"ok": 1}, bridge._handle_rpc_request(request))
                call.assert_called_once_with(request, 5)

    def test_unknown_method_errors_only_when_an_id_is_present(self) -> None:
        response = bridge._handle_rpc_request({"method": "nope", "id": 6})

        self.assertEqual(-32601, response["error"]["code"])
        self.assertIsNone(bridge._handle_rpc_request({"method": "notifications/initialized"}))
        self.assertIsNone(bridge._handle_rpc_request({"method": ["not", "hashable"]}))


class _BrokenStdout:
    def __init__(self) -> None:
        self.writes = 0

    def write(self, data: str) -> int:
        self.writes += 1
        raise BrokenPipeError(32, "Broken pipe")

    def flush(self) -> None:
        pass


class MainLoopTests(unittest.TestCase):
    def _run_main(self, lines: str, stdout: Any) -> None:
        stdin = io.StringIO(lines)
        with (
            patch.object(sys, "argv", ["nexus_unity_bridge.py"]),
            patch.object(bridge.threading, "Thread"),
            patch.object(sys, "stdin", stdin),
            patch.object(sys, "stdout", stdout),
        ):
            bridge.main()

    def test_broken_stdout_stops_the_bridge_loop(self) -> None:
        stdout = _BrokenStdout()
        with self.assertLogs("nexus_bridge", level="INFO") as logs:
            self._run_main('{"method": "initialize", "id": 1}\n{"method": "initialize", "id": 2}\n', stdout)

        self.assertEqual(1, stdout.writes)
        self.assertTrue(any("Stdout closed" in line for line in logs.output))

    def test_request_error_keeps_the_bridge_loop_running(self) -> None:
        stdout = io.StringIO()
        responses = [ValueError("boom"), {"jsonrpc": "2.0", "id": 2, "result": {}}]
        with (
            patch.object(bridge, "_handle_rpc_request", side_effect=responses),
            self.assertLogs("nexus_bridge", level="ERROR"),
        ):
            self._run_main('{"id": 1}\n{"id": 2}\n', stdout)
            self.assertEqual('{"jsonrpc": "2.0", "id": 2, "result": {}}\n', stdout.getvalue())


class BridgeProcessTests(unittest.TestCase):
    """Real child processes: the flush that Python does at exit is invisible to a fake stdout."""

    def _run_until_client_closes(self, *closed: str, method: str = "initialize") -> tuple[int, str]:
        request = '{"jsonrpc": "2.0", "id": %d, "method": "%s"}\n'
        process = subprocess.Popen(
            [sys.executable, os.path.abspath(bridge.__file__)],
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            text=True,
            env={**os.environ, "NEXUS_UNITY_LOG_LEVEL": "DEBUG", "NEXUS_UNITY_AUTH_TOKEN": "test"},
        )
        pipes = {"stdin": process.stdin, "stdout": process.stdout, "stderr": process.stderr}
        with process:
            try:
                pipes["stdin"].write(request % (1, "initialize"))
                pipes["stdin"].flush()
                self.assertIn('"id": 1', pipes["stdout"].readline())
                for name in closed:
                    pipes[name].close()
                if "stdin" not in closed:
                    pipes["stdin"].write(request % (2, method))
                    pipes["stdin"].flush()
                exit_code = process.wait(timeout=20)
                return exit_code, "" if "stderr" in closed else pipes["stderr"].read()
            finally:
                # The end of the with block waits without a time limit, so a bridge that hangs must die here.
                process.kill()

    def test_bridge_process_exits_zero_when_stdout_is_closed(self) -> None:
        for method in ("initialize", "tools/list"):
            with self.subTest(method=method):
                exit_code, stderr = self._run_until_client_closes("stdout", method=method)

                self.assertEqual(0, exit_code)
                self.assertIn("Stdout closed", stderr)
                self.assertNotIn("BrokenPipeError", stderr)

    def test_bridge_process_exits_zero_when_the_client_is_gone(self) -> None:
        for closed in (("stdout", "stderr"), ("stdout", "stderr", "stdin"), ("stderr", "stdin")):
            with self.subTest(closed=closed):
                exit_code, _ = self._run_until_client_closes(*closed)

                self.assertEqual(0, exit_code)


if __name__ == "__main__":
    unittest.main()
