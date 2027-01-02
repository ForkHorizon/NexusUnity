"""Tests for the look action while the Editor is paused: a current picture with a remark, or an error with the way out."""

from __future__ import annotations

import json
import unittest
from typing import Any
from unittest.mock import patch

from nexus_bridge import routing

IMAGE = "UEFVU0VE"
PAUSED = (
    "No picture: the Editor is paused and the game has no single main camera that Nexus can draw once more, so changes "
    'made since the pause would be missing. Call unity_editor_controller(action="pause", state=false), look, then '
    "pause again."
)


def _look(data: dict[str, Any], **arguments: Any) -> dict[str, Any]:
    envelope = {"result": {"ok": True, "error": None, "data": {"width": 64, "height": 32, "base64": IMAGE, **data}}}
    with patch("nexus_bridge._transport.call_unity", return_value=envelope):
        return routing.route_tool("editor_controller", {"action": "look", **arguments})


class LookWhilePausedTests(unittest.TestCase):
    def test_paused_and_stale_names_the_pause(self) -> None:
        answer = _look({"is_playing": True, "is_paused": True, "may_be_stale": True})
        expected = {"code": -32000, "message": PAUSED, "data": {"code": "capture_failed", "retryable": False}}
        self.assertEqual({"error": expected}, answer)
        self.assertNotIn(IMAGE, json.dumps(answer))

    def test_stale_without_pause_keeps_the_edit_mode_text(self) -> None:
        message = _look({"is_playing": False, "may_be_stale": True})["error"]["message"]
        self.assertTrue(message.startswith("No picture: in Edit Mode Unity does not redraw the Game view"), message)
        self.assertTrue(message.endswith("both work in the background. Then look again."), message)

    def test_text_block_shows_the_pause(self) -> None:
        paused = json.loads(_look({"is_playing": True, "is_paused": True})["content"][1]["text"])
        self.assertEqual({"width": 64, "height": 32, "is_playing": True, "is_paused": True}, paused)
        running = json.loads(_look({"is_playing": True})["content"][1]["text"])
        self.assertEqual({"width": 64, "height": 32, "is_playing": True}, running)

    def test_file_answer_shows_the_pause(self) -> None:
        saved = {"is_playing": True, "file_path": "Temp/look.jpg"}
        facts = {"file_path": "Temp/look.jpg", "width": 64, "height": 32, "is_playing": True}
        self.assertEqual({"result": facts}, _look(saved, delivery="file"))
        self.assertEqual({"result": {**facts, "is_paused": True}}, _look({**saved, "is_paused": True}, delivery="file"))


if __name__ == "__main__":
    unittest.main()
