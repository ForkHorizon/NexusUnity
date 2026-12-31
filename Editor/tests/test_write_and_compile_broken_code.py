"""write_and_compile while the code does not compile."""

from __future__ import annotations

import unittest
from typing import Any
from unittest.mock import patch

from nexus_bridge import routing


class WriteAndCompileBrokenCodeTests(unittest.TestCase):
    def _write(self, logs: list[dict[str, Any]]) -> dict[str, Any]:
        waited = {"status": "Failed", "ready": False, "code": "compile_errors", "compile_failed": True}
        wait_response = {"result": {**waited, "hint": "The code does not compile.", "time_waited_seconds": 1.5}}
        with (
            patch("nexus_bridge._transport.call_unity", return_value={"result": {"logs": logs}}),
            patch("nexus_bridge.routes_editor._wait_for_compilation", return_value=wait_response),
        ):
            args = {"files": [{"path": "Assets/Test.cs", "content": "class Test {}"}]}
            result: dict[str, Any] = routing._route_write_and_compile(args)["result"]
        self.assertEqual("Failed", result["status"])
        self.assertEqual("compile_errors", result.get("code"))
        return result

    def test_write_and_compile_reports_the_errors_of_a_failed_wait(self) -> None:
        entry = {"Type": "Error", "Message": "Assets/Test.cs(1,1): error CS1525"}
        result = self._write([entry, {"Type": "Log", "Message": "ignore"}])
        self.assertEqual([entry], result["compiler_errors"])
        self.assertNotIn("hint", result)

    def test_write_and_compile_fails_for_broken_code_without_a_log(self) -> None:
        result = self._write([])
        self.assertEqual([], result["compiler_errors"])
        self.assertEqual("The code does not compile.", result.get("hint"))


if __name__ == "__main__":
    unittest.main()
