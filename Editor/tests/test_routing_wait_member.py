"""Tests of unity_wait with condition member: the bridge polls one value until a comparison is true."""

from __future__ import annotations

import math
import unittest
from typing import Any
from unittest.mock import patch

from nexus_bridge import routing

EMPTY = object()  # the bridge got no answer at all
PLAYING = {"is_playing": True, "is_paused": False}
STOPPED = {"is_playing": False, "is_paused": False}
STATE = "get_editor_state"
VALUES = "component_values"
LOST = {"error": {"code": -32000, "message": "Unity Server unreachable. Error: gone"}}
NOT_FOUND = {"jsonrpc": "2.0", "id": 1, "error": {"code": -32000, "message": "Component not found"}}
OLD_BUSY = {"jsonrpc": "2.0", "error": {"code": -32000, "message": "Timeout waiting for Main Thread"}}


def _coded_error(code: str) -> dict[str, Any]:
    return {"jsonrpc": "2.0", "error": {"code": -32000, "message": f"Text of {code}.", "data": {"code": code}}}


BUSY = _coded_error("timeout")


def _noted(value: Any, code: str, message: str = "Reason.") -> dict[str, Any]:
    return {"result": {"Wave": value, "$notes": {"Wave": {"code": code, "message": message}}}}


class _FakeTime:
    def __init__(self) -> None:
        self.now = 0.0
        self.sleeps: list[float] = []

    def time(self) -> float:
        return self.now

    def sleep(self, seconds: float) -> None:
        self.sleeps.append(seconds)
        self.now += seconds


class _FakeUnity:
    """Answers each method from its own list; the last entry of a list repeats."""

    def __init__(self, values: list[Any], states: list[Any], member: Any) -> None:
        self.entries = {VALUES: list(values), STATE: list(states)}
        self.member = member
        self.calls: list[tuple[Any, ...]] = []

    def call(self, *request: Any) -> Any:
        self.calls.append(request)
        entries = self.entries[request[0]]
        entry = entries.pop(0) if len(entries) > 1 else entries[0]
        if entry is EMPTY:
            return None
        if isinstance(entry, dict) and ("error" in entry or "result" in entry):
            return entry if entry is LOST else {"jsonrpc": "2.0", **entry}
        return {"jsonrpc": "2.0", "result": {self.member: entry} if request[0] == VALUES else entry}

    def methods(self) -> list[str]:
        return [request[0] for request in self.calls]


def _wait(values: list[Any], states: list[Any] | None = None, **args: Any) -> tuple[dict[str, Any], Any, Any]:
    call = {"condition": "member", "instance_id": 1, "component_name": "Enemy", "member": "Wave", "value": 3, **args}
    clock = _FakeTime()
    unity = _FakeUnity(values, states or [PLAYING], call["member"])
    with (
        patch("nexus_bridge._transport.call_unity", unity.call),
        patch("nexus_bridge.routes_editor.time.time", clock.time),
        patch("nexus_bridge.routes_editor.time.sleep", clock.sleep),
    ):
        response = routing.route_tool("wait", call)
    return response, clock, unity


class WaitForMemberTests(unittest.TestCase):
    def _assert_refused(self, message: str, response: dict[str, Any]) -> None:
        self.assertEqual({"error": {"code": -32602, "message": message}}, response)

    def _assert_interrupted(self, reason: str, value: Any, response: dict[str, Any]) -> dict[str, Any]:
        result = response["result"]
        self.assertEqual(("Interrupted", reason, value), (result["status"], result["reason"], result["value"]))
        return result

    def _status(self, game: Any, **args: Any) -> str:
        return _wait([game], timeout_seconds=0, **args)[0]["result"]["status"]

    def test_wait_member_repeats_until_met(self) -> None:
        response, clock, unity = _wait([1, 1, 4], op="greaterThan")
        expected = {
            "status": "Met",
            "value": 4,
            "initial_value": 1,
            "changed": True,
            "time_waited_seconds": 0.4,
            "is_playing": True,
            "is_paused": False,
        }
        self.assertEqual({"result": expected}, response)
        read = (VALUES, {"instance_id": 1, "component_name": "Enemy", "fields": ["Wave"]})
        self.assertEqual([(STATE,), *[read, (STATE,)] * 3], unity.calls)
        self.assertEqual([0.2, 0.2], clock.sleeps)

        response = _wait([1, 2, 1], op="lessThan", value=0, timeout_seconds=1)[0]
        self.assertTrue(response["result"]["changed"], "the value is back, but a poll saw another one")
        response = _wait([1, True], value=None, timeout_seconds=1)[0]
        self.assertTrue(response["result"]["changed"], "1 and true are two values")

    def test_wait_member_returns_still_waiting_at_the_deadline(self) -> None:
        response, clock, unity = _wait([1], timeout_seconds=100)
        self.assertEqual("StillWaiting", response["result"]["status"])
        self.assertFalse(response["result"]["changed"])
        self.assertAlmostEqual(45, clock.now)
        self.assertLess(len(unity.calls), 500, "every poll is followed by a sleep")
        hint = "'Wave' is 1, at the start it was 1. The wait needs equals 3. Nothing failed. Call the same wait again."
        self.assertEqual(hint, response["result"]["hint"])

    def test_wait_member_times_out_with_the_last_value(self) -> None:
        response, clock, _unity = _wait([1, 2], timeout_seconds=1)
        self.assertEqual(("Timeout", 2), (response["result"]["status"], response["result"]["value"]))
        self.assertEqual(
            "'Wave' is 2, at the start it was 1. The wait needs equals 3.",
            response["result"]["hint"],
        )
        self.assertAlmostEqual(1, clock.now)

        for args in ({}, {"timeout_seconds": None}, {"timeout_seconds": 45}):
            with self.subTest(args=args):
                response, clock, _unity = _wait([1], **args)
                self.assertEqual("Timeout", response["result"]["status"])
                self.assertAlmostEqual(45, clock.now)

        clock = _wait([1], timeout_seconds=0.5)[1]
        self.assertAlmostEqual(0.5, clock.now, msg="the last sleep is only the rest of the time")

        text = "x" * 200
        response = _wait(["é", text], value="y", timeout_seconds=1)[0]
        self.assertEqual(
            f'\'Wave\' is "{"x" * 99}..., at the start it was "é". The wait needs equals "y".',
            response["result"]["hint"],
        )
        self.assertEqual(text, response["result"]["value"])

    def test_wait_member_with_zero_timeout_looks_once(self) -> None:
        for game, status in ((3, "Met"), (1, "Timeout")):
            with self.subTest(game=game):
                response, clock, unity = _wait([game], timeout_seconds=0)
                self.assertEqual(status, response["result"]["status"])
                self.assertEqual([], clock.sleeps)
                self.assertEqual([STATE, VALUES, STATE], unity.methods())

    def test_wait_member_hint_names_edit_mode_and_pause(self) -> None:
        start = "'Wave' is 1, at the start it was 1. The wait needs equals 3."
        edit_mode = " Unity is in Edit Mode, where game code does not run. Start Play Mode first."
        paused = " The game is paused, so its code does not run."
        for is_playing, is_paused, sentence in (
            (False, False, edit_mode),
            (False, True, edit_mode),
            (True, True, paused),
            (True, False, ""),
        ):
            with self.subTest(is_playing=is_playing, is_paused=is_paused):
                state = {"is_playing": is_playing, "is_paused": is_paused}
                result = _wait([1], [state], timeout_seconds=0)[0]["result"]
                self.assertEqual(start + sentence, result["hint"])
                self.assertEqual((is_playing, is_paused), (result["is_playing"], result["is_paused"]))

        missing = "'target' is null, so 'target.name' has no value."
        null_in_path = _noted(None, "null_in_path", missing)
        result = _wait([null_in_path], [STOPPED], timeout_seconds=100)[0]["result"]
        self.assertEqual(
            "'Wave' is null, at the start it was null. The wait needs equals 3. "
            f"{missing}{edit_mode} Nothing failed. Call the same wait again.",
            result["hint"],
        )

    def test_wait_member_is_interrupted_by_a_mode_change(self) -> None:
        exited = "Play Mode ended during the wait, so the game state is reset."
        entered = (
            "Play Mode started during the wait, so the objects were loaded again. Find the object, then wait again."
        )
        for before, after, reason, hint in (
            (PLAYING, STOPPED, "play_mode_exited", exited),
            (STOPPED, PLAYING, "play_mode_entered", entered),
        ):
            with self.subTest(reason=reason):
                response = _wait([1, 3], [before, before, after])[0]
                result = self._assert_interrupted(reason, 1, response)
                self.assertEqual((1, False, hint), (result["initial_value"], result["changed"], result["hint"]))
                self.assertEqual(after["is_playing"], result["is_playing"])
                self.assertNotIn("message", result)

                result = self._assert_interrupted(reason, None, _wait([3], [before, after])[0])
                self.assertIsNone(result["initial_value"])
                self.assertFalse(result["changed"])

    def test_wait_member_is_interrupted_by_a_lost_connection(self) -> None:
        hint = (
            "Unity stopped answering during the wait, usually because of a script reload, which loses a part of the "
            "game state. Wait for editor_idle and check the game before you wait again."
        )
        not_ready = _coded_error("editor_not_ready")
        for failure, message in (
            (LOST, LOST["error"]["message"]),
            (not_ready, "Text of editor_not_ready."),
            (EMPTY, None),
            ({"result": None}, None),
        ):
            with self.subTest(failure=failure, call=VALUES):
                response, _clock, unity = _wait([1, failure])
                result = self._assert_interrupted("connection_lost", 1, response)
                self.assertEqual((hint, message), (result["hint"], result.get("message")))
                self.assertEqual([STATE, VALUES, STATE, VALUES], unity.methods())
            with self.subTest(failure=failure, call=STATE):
                response, _clock, unity = _wait([1, 3], [PLAYING, PLAYING, failure])
                result = self._assert_interrupted("connection_lost", 1, response)
                self.assertEqual((hint, message), (result["hint"], result.get("message")))
                self.assertEqual([STATE, VALUES, STATE, VALUES, STATE], unity.methods())

    def test_wait_member_reports_a_destroyed_object(self) -> None:
        response, _clock, unity = _wait([1, NOT_FOUND])
        result = self._assert_interrupted("object_gone", 1, response)
        self.assertEqual("Component not found", result["message"])
        self.assertEqual(
            "The object or the component was there at the start and cannot be read any more. "
            "The value is the last one seen.",
            result["hint"],
        )
        self.assertEqual([STATE, VALUES, STATE, VALUES, STATE], unity.methods())

        result = self._assert_interrupted("play_mode_exited", 1, _wait([1, NOT_FOUND], [PLAYING, PLAYING, STOPPED])[0])
        self.assertEqual("Component not found", result["message"])

        result = self._assert_interrupted("connection_lost", 1, _wait([1, NOT_FOUND], [PLAYING, PLAYING, LOST])[0])
        self.assertEqual(LOST["error"]["message"], result["message"])

        response = _wait([1, NOT_FOUND, 3], [PLAYING, PLAYING, BUSY, PLAYING])[0]
        self.assertEqual(("Met", 3), (response["result"]["status"], response["result"]["value"]))

    def test_wait_member_returns_first_errors_unchanged(self) -> None:
        for failure in (LOST, NOT_FOUND):
            for values, states in (([3], [failure]), ([failure], [PLAYING]), ([3], [PLAYING, failure])):
                with self.subTest(values=values, states=states):
                    response, clock, _unity = _wait(values, states)
                    self.assertEqual(failure["error"], response["error"])
                    self.assertNotIn("result", response)
                    self.assertEqual([], clock.sleeps)

        for values, states in (([3], [EMPTY]), ([EMPTY], [PLAYING]), ([{"result": None}], [PLAYING])):
            with self.subTest(values=values, states=states):
                response, clock, _unity = _wait(values, states)
                expected = {"error": {"code": -32000, "message": "Unity gave an empty answer."}}
                self.assertEqual(expected, response)
                self.assertEqual([], clock.sleeps)

    def test_wait_member_goes_on_while_unity_is_busy(self) -> None:
        for busy in (BUSY, OLD_BUSY):
            with self.subTest(busy=busy["error"]["message"]):
                response, clock, unity = _wait([1, busy, 3])
                self.assertEqual(("Met", 3), (response["result"]["status"], response["result"]["value"]))
                self.assertEqual([STATE, VALUES, STATE, VALUES, VALUES, STATE], unity.methods())
                self.assertEqual([0.2, 0.2], clock.sleeps)

                response, _clock, unity = _wait([3], [PLAYING, busy, PLAYING])
                self.assertEqual("Met", response["result"]["status"])
                self.assertEqual([STATE, VALUES, STATE, VALUES, STATE], unity.methods())

        never = "Unity was busy the whole time, so the value was never read."
        for values, states, mode, asked in (
            ([BUSY], [PLAYING], (True, False), {STATE, VALUES}),
            ([3], [BUSY], (None, None), {STATE}),
        ):
            with self.subTest(values=values, states=states):
                response, _clock, unity = _wait(values, states, timeout_seconds=1)
                result = response["result"]
                self.assertEqual(("Timeout", never), (result["status"], result["hint"]))
                self.assertEqual((None, None, False), (result["value"], result["initial_value"], result["changed"]))
                self.assertEqual(mode, (result["is_playing"], result["is_paused"]))
                self.assertEqual(asked, set(unity.methods()))

    def test_wait_member_stops_at_a_member_that_cannot_be_read(self) -> None:
        for code in ("unknown_member", "getter_failed", "blocked_getter", "not_a_value", "unreadable"):
            with self.subTest(code=code):
                response, clock, unity = _wait([_noted(None, code, f"Why: {code}")])
                self._assert_refused(f"Why: {code}", response)
                self.assertEqual([], clock.sleeps)
                self.assertEqual([STATE, VALUES, STATE], unity.methods())

        response, clock, _unity = _wait([{"result": {}}])
        self._assert_refused("'Wave' is missing in the answer of Unity. Update the Nexus Unity package.", response)
        self.assertEqual([], clock.sleeps)

        null_in_path = _noted(None, "null_in_path")
        response = _wait([null_in_path, 3])[0]
        self.assertEqual(("Met", True), (response["result"]["status"], response["result"]["changed"]))
        for args in ({"value": None}, {"op": "notEquals"}):
            with self.subTest(args=args):
                self.assertEqual("Timeout", self._status(null_in_path, **args))

        response = _wait([1, _noted(None, "unknown_member")], [PLAYING, PLAYING, STOPPED])[0]
        self._assert_interrupted("play_mode_exited", 1, response)

    def test_wait_member_refuses_different_kinds(self) -> None:
        long_list = list(range(100))
        parts = "an object or a list cannot be compared. Name one number or text in it, for example"
        for game, wanted, message in (
            ("a", 3, "'Wave' is \"a\" (a text) and cannot be compared with 3 (a number)."),
            (3, "3", "'Wave' is 3 (a number) and cannot be compared with \"3\" (a text)."),
            (3, "NaN", "'Wave' is 3 (a number) and cannot be compared with \"NaN\" (a text)."),
            (True, 1, "'Wave' is true (true or false) and cannot be compared with 1 (a number)."),
            (1, True, "'Wave' is 1 (a number) and cannot be compared with true (true or false)."),
            (
                {"instance_id": 12, "name": "Boss"},
                "Boss",
                f"'Wave' is {{\"instance_id\": 12, \"name\": \"Boss\"}}: {parts} 'Wave.name' or 'Wave.Count'.",
            ),
            (
                _noted(long_list, "list_cut"),
                1,
                f"'Wave' is {str(long_list)[:100]}...: {parts} 'Wave.name' or 'Wave.Count'.",
            ),
        ):
            with self.subTest(game=game, wanted=wanted):
                response, clock, _unity = _wait([game], value=wanted)
                self._assert_refused(message, response)
                self.assertEqual([], clock.sleeps)

    def test_wait_member_compares_numbers(self) -> None:
        huge = 10**400
        for game, op, wanted, status in (
            (2, "equals", 2.0, "Met"),
            (0.30000001, "equals", 0.3, "Met"),
            (0.30000001, "notEquals", 0.3, "Timeout"),
            (0.30000001, "greaterThan", 0.3, "Timeout"),
            (0.29999999, "lessThan", 0.3, "Timeout"),
            (0.31, "greaterThan", 0.3, "Met"),
            (0.0000005, "equals", 0, "Met"),
            (100000000.5, "equals", 100000000, "Met"),
            (16777217, "equals", 16777216, "Timeout"),
            (16777217, "greaterThan", 16777216, "Met"),
            (3, "greaterThan", 3, "Timeout"),
            (3, "lessThan", 3, "Timeout"),
            ("NaN", "equals", 1, "Timeout"),
            ("NaN", "notEquals", 1, "Met"),
            ("NaN", "greaterThan", 1, "Timeout"),
            ("Infinity", "greaterThan", 1, "Met"),
            ("-Infinity", "lessThan", 1, "Met"),
            (1.5, "lessThan", huge, "Met"),
            (1.5, "equals", huge, "Timeout"),
        ):
            with self.subTest(game=game, op=op, wanted=wanted):
                self.assertEqual(status, self._status(game, op=op, value=wanted))

    def test_wait_member_compares_null_and_text(self) -> None:
        boss = {"instance_id": 12, "name": "Boss", "type": "GameObject"}
        for game, op, wanted, status in (
            (None, "equals", None, "Met"),
            (None, "notEquals", None, "Timeout"),
            (None, "equals", 3, "Timeout"),
            (None, "notEquals", 3, "Met"),
            (None, "greaterThan", -1, "Timeout"),
            (None, "lessThan", 1, "Timeout"),
            (boss, "notEquals", None, "Met"),
            (boss, "equals", None, "Timeout"),
            (0, "equals", None, "Timeout"),
            ("Won", "equals", "Won", "Met"),
            ("Won", None, "Won", "Met"),
            ("Won", "equals", "won", "Timeout"),
            ("Won", "notEquals", "won", "Met"),
            ("NaN", "equals", "NaN", "Met"),
            (True, "equals", True, "Met"),
            (True, "equals", False, "Timeout"),
            (True, "notEquals", False, "Met"),
        ):
            with self.subTest(game=game, op=op, wanted=wanted):
                self.assertEqual(status, self._status(game, op=op, value=wanted))

        hint = (
            "The value is null. A Nexus Unity package older than this bridge also gives null "
            "for a private, computed or misspelled name."
        )
        for args in ({"value": None}, {"op": "notEquals"}):
            with self.subTest(args=args):
                self.assertEqual(hint, _wait([None], **args)[0]["result"]["hint"])
        self.assertNotIn("hint", _wait([5, None], value=None)[0]["result"])
        self.assertNotIn("hint", _wait([3])[0]["result"])

    def test_wait_member_checks_arguments_first(self) -> None:
        target = 'wait for a member needs instance_id, component_name and member, for example member "Wave".'
        part = (
            "value must be a number, a text, true, false or null. "
            'Wait for one part instead, for example member "position.x".'
        )
        timeout = "timeout_seconds must be a number of 0 or more."
        for args, message in (
            ({"instance_id": None}, target),
            ({"component_name": None}, target),
            ({"component_name": ""}, target),
            ({"member": ""}, target),
            ({"member": 5}, target),
            ({"member": ["Wave"], "op": "about"}, target),
            ({"op": "about"}, "op must be one of equals, notEquals, greaterThan, lessThan."),
            ({"op": ["equals"]}, "op must be one of equals, notEquals, greaterThan, lessThan."),
            ({"op": "greaterThan", "value": "3"}, 'greaterThan needs a number in value, not "3".'),
            ({"op": "lessThan", "value": True}, "lessThan needs a number in value, not true."),
            ({"op": "lessThan", "value": None}, "lessThan needs a number in value, not null."),
            ({"value": {"x": 1}}, part),
            ({"value": [1]}, part),
            ({"timeout_seconds": -1}, timeout),
            ({"timeout_seconds": math.nan}, timeout),
        ):
            with self.subTest(args=args):
                response, _clock, unity = _wait([3], **args)
                self._assert_refused(message, response)
                self.assertEqual([], unity.calls)

        for timeout_seconds in ("5", True):
            with self.subTest(timeout_seconds=timeout_seconds):
                response, _clock, unity = _wait([3], timeout_seconds=timeout_seconds)
                self.assertEqual(-32602, response["error"]["code"])
                self.assertIn("timeout_seconds", response["error"]["message"])
                self.assertIn("must be a number", response["error"]["message"])
                self.assertEqual([], unity.calls)

        with patch("nexus_bridge._transport.call_unity") as call_unity:
            call = {"condition": "member", "instance_id": 1, "component_name": "Enemy", "member": "Wave"}
            response = routing.route_tool("wait", call)
        self._assert_refused("wait for a member needs value. Send null to wait for an empty reference.", response)
        call_unity.assert_not_called()


if __name__ == "__main__":
    unittest.main()
