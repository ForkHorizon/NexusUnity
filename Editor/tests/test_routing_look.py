"""Tests for the look action: a current picture of the game, or an error that says what to do."""

from __future__ import annotations

import contextlib
import importlib
import io
import json
import sys
import unittest
from typing import Any
from unittest.mock import patch

from nexus_bridge import routing

with patch.object(sys, "argv", ["nexus_unity_bridge.py"]):
    bridge: Any = importlib.import_module("nexus_unity_bridge")

IMAGE = "QkFTRTY0"
METHOD = "nexus.capture_game_view"
NO_IMAGE = "The capture returned no image."
STALE = (
    "No picture: in Edit Mode Unity does not redraw the Game view while another app is in front, so the picture "
    'would show an old state. Call unity_editor_controller(action="play", state=true), then '
    'unity_wait(condition="play_mode", state=true); both work in the background. Then look again.'
)


def _picture(**changes: Any) -> dict[str, Any]:
    data = {"width": 432, "height": 768, "encoding": "jpg", "source": "game_view", "is_playing": True, "base64": IMAGE}
    data.update(changes)
    return {"result": {"ok": True, "data": {k: v for k, v in data.items() if v is not None}, "error": None}}


def _failure(**error: Any) -> dict[str, Any]:
    return {"result": {"ok": False, "data": None, "error": error}}


def _look(answer: dict[str, Any], **arguments: Any) -> tuple[dict[str, Any], Any]:
    with patch("nexus_bridge._transport.call_unity", return_value=answer) as unity:
        return routing.route_tool("editor_controller", {"action": "look", **arguments}), unity


class LookTests(unittest.TestCase):
    def _sent(self, **arguments: Any) -> dict[str, Any]:
        _, unity = _look(_picture(), **arguments)
        unity.assert_called_once()
        method, params = unity.call_args.args
        self.assertEqual(METHOD, method)
        return params

    def _sent_object(self, **arguments: Any) -> dict[str, Any]:
        return {key: value for key, value in self._sent(**arguments).items() if key in ("instance_id", "target")}

    def test_look_returns_an_image_block_and_a_text_block(self) -> None:
        for encoding, mime_type in (("jpg", "image/jpeg"), ("png", "image/png")):
            with self.subTest(encoding=encoding):
                result, unity = _look(_picture(encoding=encoding))
                unity.assert_called_once_with(METHOD, {"delivery": "base64", "max_dimension": 768})
                image, text = result["content"]
                self.assertEqual({"type": "image", "data": IMAGE, "mimeType": mime_type}, image)
                self.assertEqual("text", text["type"])
                facts = {"width": 432, "height": 768, "source": "game_view", "is_playing": True}
                self.assertEqual(facts, json.loads(text["text"]))

        result, _ = _look(_picture(is_playing=None))
        self.assertNotIn("is_playing", json.loads(result["content"][1]["text"]))

    def test_base64_is_not_repeated_in_the_text_block(self) -> None:
        result, _ = _look(_picture())
        self.assertEqual(1, json.dumps(result).count(IMAGE))

    def test_failed_envelope_becomes_an_error_with_the_hint(self) -> None:
        closed = "Game View window not found or not open."
        open_it = (
            'Open it with unity_editor_controller(action="menu", item_path="Window/General/Game"), then call again.'
        )
        cases = [
            (
                {"code": "busy", "message": "In progress.", "retryable": True, "hint": "Wait."},
                ("In progress. Wait.", "busy", True),
            ),
            ({"code": "internal", "message": "Broken.", "retryable": False}, ("Broken.", "internal", False)),
            (
                {"code": "unavailable", "message": closed, "retryable": True, "hint": "Open a Game View."},
                (f"{closed} {open_it}", "unavailable", True),
            ),
            ({}, (NO_IMAGE, "capture_failed", False)),
        ]
        for error, (message, code, retryable) in cases:
            with self.subTest(error=error):
                result, _ = _look(_failure(**error))
                expected = {"code": -32000, "message": message, "data": {"code": code, "retryable": retryable}}
                self.assertEqual({"error": expected}, result)

    def test_scene_path_is_sent_as_target(self) -> None:
        cases: list[tuple[dict[str, Any], dict[str, Any]]] = [
            ({"instance_id": "/Canvas/Shop"}, {"target": "Canvas/Shop"}),
            ({"instance_id": "//Canvas "}, {"target": "/Canvas "}),
            ({"instance_id": "-1234"}, {"instance_id": -1234}),
            ({"instance_id": -1234}, {"instance_id": -1234}),
            ({"instance_id": " 12 "}, {"target": " 12 "}),
            ({"instance_id": "\u0661\u0662"}, {"target": "\u0661\u0662"}),
            ({"instance_id": ""}, {}),
            ({"instance_id": None, "target": None}, {}),
            ({"instance_id": "/"}, {"target": ""}),
            ({"instance_id": 1.5}, {"instance_id": 1.5}),
            ({"target": "/Canvas"}, {"target": "Canvas"}),
            ({"target": "/Canvas", "instance_id": 0}, {"target": "Canvas"}),
            ({"target": "/Canvas", "instance_id": "0"}, {"target": "Canvas"}),
            ({"target": "", "instance_id": 5}, {"instance_id": 5}),
            ({"target": 5}, {"target": 5}),
        ]
        for arguments, expected in cases:
            with self.subTest(arguments=arguments):
                self.assertEqual(expected, self._sent_object(**arguments))
        self.assertIs(True, self._sent_object(instance_id=True)["instance_id"])

    def test_instance_id_and_target_together_are_refused(self) -> None:
        message = "Pass instance_id or target, not both. Nothing was captured."
        for instance_id in (5, "5", "Canvas", False):
            with self.subTest(instance_id=instance_id):
                result, unity = _look(_picture(), instance_id=instance_id, target="Canvas")
                self.assertEqual({"error": {"code": -32602, "message": message}}, result)
                unity.assert_not_called()

    def test_max_dimension_is_capped(self) -> None:
        for given, sent in ((None, 768), (1, 1), (1568, 1568), (4000, 1568), (0, 1568), (-5, 1568), ("512", "512")):
            with self.subTest(given=given):
                self.assertEqual(sent, self._sent(max_dimension=given)["max_dimension"])
        self.assertEqual(768, self._sent()["max_dimension"])
        self.assertIs(True, self._sent(max_dimension=True)["max_dimension"])

    def test_look_refuses_a_picture_marked_as_stale(self) -> None:
        result, _ = _look(_picture(is_playing=False, may_be_stale=True))
        expected = {"code": -32000, "message": STALE, "data": {"code": "capture_failed", "retryable": False}}
        self.assertEqual({"error": expected}, result)
        self.assertNotIn(IMAGE, json.dumps(result))

    def test_transport_error_is_returned_unchanged(self) -> None:
        answer = {"error": {"code": -32000, "message": "Unity Server unreachable"}}
        result, _ = _look(answer)
        self.assertIs(answer, result)

        result, _ = _look(_picture(base64=None))
        expected = {"code": -32000, "message": NO_IMAGE, "data": {"code": "capture_failed", "retryable": True}}
        self.assertEqual({"error": expected}, result)

    def test_image_content_passes_through_the_tool_call(self) -> None:
        request = {"params": {"name": "unity_editor_controller", "arguments": {"action": "look"}}}
        with patch("nexus_bridge._transport.call_unity", return_value=_picture()):
            response = bridge._handle_tool_call(request, 7)
        self.assertEqual(7, response["id"])
        self.assertEqual(["image", "text"], [block["type"] for block in response["result"]["content"]])


class LookFromTheCommandLineTests(unittest.TestCase):
    def _run(self, answer: dict[str, Any], *arguments: str) -> tuple[dict[str, Any], dict[str, Any]]:
        printed = io.StringIO()
        argv = ["nexus_unity_bridge.py", "editor_controller", "action=look", *arguments]
        with (
            patch.object(sys, "argv", argv),
            patch("nexus_bridge._transport.call_unity", return_value=answer) as unity,
            contextlib.redirect_stdout(printed),
        ):
            bridge._run_cli_mode()
        unity.assert_called_once()
        return json.loads(printed.getvalue()), unity.call_args.args[1]

    def test_cli_mode_uses_file_delivery(self) -> None:
        saved = _picture(base64=None, file_path="Temp/look.jpg")
        for arguments in ((), ("delivery=null",)):
            with self.subTest(arguments=arguments):
                shown, params = self._run(saved, *arguments)
                self.assertEqual("file", params["delivery"])
                facts = {"width": 432, "height": 768, "source": "game_view", "is_playing": True}
                self.assertEqual({"result": {"file_path": "Temp/look.jpg", **facts}}, shown)

        shown, params = self._run(_picture(), "delivery=base64")
        self.assertEqual("base64", params["delivery"])
        self.assertEqual(IMAGE, shown["content"][0]["data"])

        shown, _ = self._run(_picture(base64=None))
        self.assertEqual(NO_IMAGE, shown["error"]["message"])


if __name__ == "__main__":
    unittest.main()
