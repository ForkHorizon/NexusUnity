"""Tests for capture_window_snapshot: the window Game goes to the action look, every other window stays a raw call."""

from __future__ import annotations

import contextlib
import importlib
import io
import json
import sys
import unittest
from typing import Any
from unittest.mock import patch

from nexus_bridge import routes_ui, routing

with patch.object(sys, "argv", ["nexus_unity_bridge.py"]):
    bridge: Any = importlib.import_module("nexus_unity_bridge")

LOOK_METHOD = "nexus.capture_game_view"
SNAPSHOT_METHOD = "ui_capture_window_snapshot"
GAME_TITLES = ("Game", "Game View")
FACTS = {"width": 4, "height": 2, "encoding": "jpg", "source": "game_view", "is_playing": True}
LOOK = {"result": {"ok": True, "data": {**FACTS, "base64": "QUJD"}}}


def _snapshot(answer: dict[str, Any], **arguments: Any) -> tuple[dict[str, Any], str, dict[str, Any]]:
    """Run the action; return its answer and the one raw call it made."""
    with patch("nexus_bridge._transport.call_unity", return_value=answer) as unity:
        result = routing.route_tool("ui_automation", {"action": "capture_window_snapshot", **arguments})
    unity.assert_called_once()
    method, params = unity.call_args.args
    return result, method, params


def _look(answer: dict[str, Any]) -> dict[str, Any]:
    with patch("nexus_bridge._transport.call_unity", return_value=answer):
        return routing.route_tool("editor_controller", {"action": "look"})


class GameWindowSnapshotTests(unittest.TestCase):
    def test_snapshot_of_game_window_routes_to_look(self) -> None:
        for title in GAME_TITLES:
            for image in ({}, {"include_image": True}):
                with self.subTest(title=title, image=image):
                    result, method, _ = _snapshot(LOOK, window_title=title, **image)
                    self.assertEqual(LOOK_METHOD, method)
                    self.assertEqual(["image", "text"], [block["type"] for block in result["content"]])
                    self.assertEqual(_look(LOOK), result)

    def test_failed_look_of_the_game_window_is_the_same_error(self) -> None:
        error = {"code": "busy", "message": "Busy.", "retryable": True, "hint": "Try again."}
        failed = {"result": {"ok": False, "error": error}}
        result, method, _ = _snapshot(failed, window_title="Game")
        self.assertEqual(LOOK_METHOD, method)
        self.assertEqual({"code": "busy", "retryable": True}, result["error"]["data"])
        self.assertEqual(_look(failed), result)

    def test_game_window_without_image_stays_a_snapshot(self) -> None:
        for title in GAME_TITLES:
            with self.subTest(title=title):
                _, method, params = _snapshot({"result": {}}, window_title=title, include_image=False)
                self.assertEqual(SNAPSHOT_METHOD, method)
                self.assertEqual({"window_title": title, "include_image": False}, params)

    def test_arguments_of_look_are_not_taken_over(self) -> None:
        plain = {"delivery": "base64", "max_dimension": 768}
        _, method, params = _snapshot(LOOK, window_title="Game", instance_id=5)
        self.assertEqual((LOOK_METHOD, plain), (method, params))

        arguments = {"window_title": "Game", "instance_id": 5, "target": "A", "max_dimension": 64}
        with patch("nexus_bridge._transport.call_unity", return_value=LOOK) as unity:
            routes_ui._route_ui_automation({"action": "capture_window_snapshot", **arguments})
        unity.assert_called_once_with(LOOK_METHOD, plain)


class OtherWindowSnapshotTests(unittest.TestCase):
    def test_snapshot_of_other_window_is_unchanged(self) -> None:
        given = {"include_hierarchy": True, "max_depth": 2, "max_elements": 9}
        for title in ("Inspector", "game", "Game ", "Simulator", None):
            named = {} if title is None else {"window_title": title}
            with self.subTest(title=title):
                _, method, params = _snapshot({"result": {}}, **named, **given, delivery="file")
                self.assertEqual(SNAPSHOT_METHOD, method)
                self.assertEqual({**named, **given}, params)


class SnapshotFromTheCommandLineTests(unittest.TestCase):
    def _run(self, answer: dict[str, Any], *arguments: str) -> tuple[str, dict[str, Any]]:
        argv = ["nexus_unity_bridge.py", "ui_automation", "action=capture_window_snapshot", *arguments]
        printed = io.StringIO()
        called = patch("nexus_bridge._transport.call_unity", return_value=answer)
        with patch.object(sys, "argv", argv), called as unity, contextlib.redirect_stdout(printed):
            bridge._run_cli_mode()
        unity.assert_called_once()
        return printed.getvalue(), unity.call_args.args[1]

    def test_cli_mode_uses_file_delivery_for_the_game_window(self) -> None:
        saved = {"result": {"ok": True, "data": {**FACTS, "file_path": "/tmp/a.jpg"}}}
        shown, params = self._run(saved, "window_title=Game")
        self.assertEqual("file", params["delivery"])
        self.assertEqual("/tmp/a.jpg", json.loads(shown)["result"]["file_path"])
        self.assertNotIn("base64", shown)

        shown, params = self._run(LOOK, "window_title=Game", "delivery=base64")
        self.assertEqual("base64", params["delivery"])
        self.assertEqual("QUJD", json.loads(shown)["content"][0]["data"])

        _, params = self._run({"result": {}}, "window_title=Inspector")
        self.assertEqual({"window_title": "Inspector"}, params)


if __name__ == "__main__":
    unittest.main()
