"""Tests of the read_logs action: how the bridge translates count and filter for the server."""

from __future__ import annotations

import unittest
from typing import Any
from unittest.mock import Mock, patch

from nexus_bridge import routing

_ONE_ENTRY: dict[str, Any] = {"result": {"logs": [{"Type": "Error", "Message": "error CS0103"}]}}


def _read_logs(answer: dict[str, Any], **arguments: Any) -> tuple[dict[str, Any], Mock]:
    with patch("nexus_bridge._transport.call_unity", return_value=answer) as unity:
        response = routing.route_tool("editor_controller", {"action": "read_logs", **arguments})
    return response, unity


class ReadLogsRoutingTests(unittest.TestCase):
    def _sent(self, **arguments: Any) -> dict[str, Any]:
        """Return the parameters of the one raw call that these arguments cause."""
        _, unity = _read_logs({"result": {"logs": [{"Type": "Log"}]}}, **arguments)
        unity.assert_called_once()
        method, params = unity.call_args.args
        self.assertEqual("read_logs", method)
        return params

    def _assert_refused(self, message: str, value: Any) -> None:
        response, unity = _read_logs(_ONE_ENTRY, filter=value)
        self.assertEqual({"error": {"code": -32602, "message": message}}, response)
        unity.assert_not_called()

    def test_read_logs_forwards_filter(self) -> None:
        sent = self._sent(filter="error CS", count=20)
        self.assertEqual(20, sent["count"])
        self.assertEqual("error CS", sent.get("search_text"))
        self.assertNotIn("filter_type", sent)

        response, _ = _read_logs(_ONE_ENTRY, filter="error CS", count=20)
        self.assertEqual({"result": {"logs": [{"Type": "Error", "Message": "error CS0103"}]}}, response)

    def test_read_logs_type_word_becomes_filter_type(self) -> None:
        for word in ("error", "Exception", "WARNING", "log"):
            with self.subTest(filter=word):
                sent = self._sent(filter=word)
                self.assertEqual(word, sent.get("filter_type"))
                self.assertNotIn("search_text", sent)
        for text in ("errors", "assert", " error ", "2026-12-24T15:02:11Z"):
            with self.subTest(filter=text):
                sent = self._sent(filter=text)
                self.assertEqual(text, sent.get("search_text"))
                self.assertNotIn("filter_type", sent)

    def test_read_logs_without_filter_sends_only_count(self) -> None:
        for arguments in ({}, {"filter": None}, {"filter": ""}):
            with self.subTest(arguments=arguments):
                sent = self._sent(**arguments)
                self.assertNotIn("filter_type", sent)
                self.assertNotIn("search_text", sent)

    def test_read_logs_null_count_is_not_sent(self) -> None:
        for arguments in ({}, {"filter": "error"}, {"filter": "error CS"}):
            with self.subTest(arguments=arguments):
                self.assertIsNotNone(self._sent(count=None, **arguments).get("count", 100))

    def test_read_logs_filter_number_is_sent_as_text(self) -> None:
        self.assertEqual("404", self._sent(filter=404).get("search_text"))

    def test_read_logs_filter_of_a_wrong_kind_is_an_error(self) -> None:
        for value in (True, ["error"], {"a": 1}):
            with self.subTest(filter=value):
                self._assert_refused("filter must be text. Nothing was read.", value)

    def test_read_logs_empty_answer_explains_the_filter(self) -> None:
        response, _ = _read_logs({"result": {"logs": []}}, filter="Error", count=5)
        self.assertEqual(
            "No entry has the type 'Error'. error, exception, warning and log are separate types. "
            "Entries from before the last script reload or clear_logs are gone.",
            response["result"].get("hint"),
        )
        response, _ = _read_logs({"result": {"logs": []}}, filter="error|warning")
        self.assertEqual(
            "No entry contains 'error|warning'. The filter is plain text, not a regex, and case-sensitive. "
            "Entries from before the last script reload or clear_logs are gone.",
            response["result"].get("hint"),
        )

    def test_read_logs_hint_only_comes_with_an_empty_filtered_answer(self) -> None:
        cases: list[tuple[dict[str, Any], dict[str, Any]]] = [
            ({"result": {"logs": [{"Type": "Error"}]}}, {"filter": "error"}),
            ({"result": {"logs": []}}, {}),
            ({"result": {"logs": []}}, {"filter": "error", "count": 0}),
            ({"error": {"code": -32603, "message": "bad count"}}, {"filter": "error", "count": "abc"}),
        ]
        for answer, arguments in cases:
            with self.subTest(answer=answer, arguments=arguments):
                expected = {key: dict(value) for key, value in answer.items()}
                response, _ = _read_logs(answer, **arguments)
                self.assertEqual(expected, response)


if __name__ == "__main__":
    unittest.main()
