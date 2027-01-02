"""unity_wait condition member: the bridge polls one value with short reads, so Unity itself never waits."""

from __future__ import annotations

import json
import math
import time
from dataclasses import dataclass, field
from typing import Any

from . import _transport
from .routes_base import (
    _FIELD_NOTES_KEY,
    JsonObject,
    JsonRpcResponse,
    _error_data,
    _error_object,
    _first_present,
)

_POLL_SECONDS = 0.2
_OPS = ("equals", "notEquals", "greaterThan", "lessThan")
_ORDER_OPS = ("greaterThan", "lessThan")
# JSON has no such numbers, so Unity sends them as text.
_NUMBER_TEXTS = {"NaN": math.nan, "Infinity": math.inf, "-Infinity": -math.inf}
# A note with another code means that waiting cannot help.
_NOTES_TO_WAIT_THROUGH = (None, "null_in_path", "list_cut")
_NULL_HINT = (
    "The value is null. A Nexus Unity package older than this bridge also gives null "
    "for a private, computed or misspelled name."
)
_INTERRUPTED_HINTS = {
    "play_mode_exited": "Play Mode ended during the wait, so the game state is reset.",
    "play_mode_entered": (
        "Play Mode started during the wait, so the objects were loaded again. Find the object, then wait again."
    ),
    "connection_lost": (
        "Unity stopped answering during the wait, usually because of a script reload, which loses a part of the "
        "game state. Wait for editor_idle and check the game before you wait again."
    ),
    "object_gone": (
        "The object or the component was there at the start and cannot be read any more. "
        "The value is the last one seen."
    ),
}


class _UnityBusyError(Exception):
    """Unity did not get to the call in time: this poll does not count, and the wait goes on."""


@dataclass
class _Wait:
    """The state of one wait."""

    params: JsonObject
    member: str
    op: str
    wanted: Any
    limit: float
    is_last_call: bool
    started: float
    start_state: JsonObject | None = None
    state: JsonObject = field(default_factory=dict)
    polls: int = 0
    value: Any = None
    first: Any = None
    changed: bool = False
    note: JsonObject = field(default_factory=dict)

    def record(self, value: Any, note: JsonObject) -> None:
        if self.polls == 0:
            self.first = value
        # In Python True equals 1.
        same = value == self.first and isinstance(value, bool) == isinstance(self.first, bool)
        self.changed = self.changed or not same
        self.value, self.note = value, note
        self.polls += 1

    def answer(self, status: str, **extra: Any) -> JsonRpcResponse:
        result = {
            "status": status,
            "value": self.value,
            "initial_value": self.first,
            "changed": self.changed,
            "time_waited_seconds": round(time.time() - self.started, 2),
            "is_playing": self.state.get("is_playing"),
            "is_paused": self.state.get("is_paused"),
            **extra,
        }
        return {"result": result}

    def interrupted(self, reason: str, error: JsonObject | None) -> JsonRpcResponse:
        message = {"message": error.get("message")} if error else {}
        return self.answer("Interrupted", reason=reason, hint=_INTERRUPTED_HINTS[reason], **message)


def _refused(message: str) -> JsonRpcResponse:
    return {"error": {"code": -32602, "message": message}}


def _show(value: Any) -> str:
    """The value as JSON, cut after 100 characters."""
    text = json.dumps(value, ensure_ascii=False)
    return text if len(text) <= 100 else text[:100] + "..."


def _kind(value: Any) -> str:
    # bool stands before the numbers: in Python True is an int.
    if isinstance(value, bool):
        return "true or false"
    return "a number" if isinstance(value, (int, float)) else "a text"


def _is_number(value: Any) -> bool:
    return _kind(value) == "a number"


def _argument_problem(args: JsonObject, timeout: Any) -> str | None:
    """The message for the first bad argument, or None."""
    op, wanted = _first_present(args.get("op"), "equals"), args.get("value")
    names = (args.get("component_name"), args.get("member"))
    has_target = args.get("instance_id") is not None and all(isinstance(name, str) and name for name in names)
    rows = (
        (
            not has_target,
            'wait for a member needs instance_id, component_name and member, for example member "Wave".',
        ),
        (op not in _OPS, f"op must be one of {', '.join(_OPS)}."),
        ("value" not in args, "wait for a member needs value. Send null to wait for an empty reference."),
        (op in _ORDER_OPS and not _is_number(wanted), f"{op} needs a number in value, not {_show(wanted)}."),
        (
            isinstance(wanted, (dict, list)),
            "value must be a number, a text, true, false or null. "
            'Wait for one part instead, for example member "position.x".',
        ),
        # The comparison is false for NaN too.
        (not (_is_number(timeout) and timeout >= 0), "timeout_seconds must be a number of 0 or more."),
    )
    return next((message for is_bad, message in rows if is_bad), None)


def _comparable(value: Any, wanted: Any) -> Any:
    """The value of the game; the texts for NaN and infinity become numbers when a number is wanted."""
    return _NUMBER_TEXTS.get(value, value) if isinstance(value, str) and _is_number(wanted) else value


def _comparison_problem(wait: _Wait, value: Any) -> str | None:
    """Why the two values can never be compared, or None."""
    if value is None or wait.wanted is None:
        return None
    member = wait.member
    if isinstance(value, (dict, list)):
        return (
            f"'{member}' is {_show(value)}: an object or a list cannot be compared. "
            f"Name one number or text in it, for example '{member}.name' or '{member}.Count'."
        )
    kind, wanted_kind = _kind(_comparable(value, wait.wanted)), _kind(wait.wanted)
    if kind == wanted_kind:
        return None
    return f"'{member}' is {_show(value)} ({kind}) and cannot be compared with {_show(wait.wanted)} ({wanted_kind})."


def _are_equal(value: Any, wanted: Any) -> bool:
    if not _is_number(wanted) or (isinstance(value, int) and isinstance(wanted, int)):
        return value == wanted
    try:
        return math.isclose(value, wanted, rel_tol=1e-6, abs_tol=1e-6)
    except OverflowError:
        # A whole number too large for a float is equal to no float.
        return False


def _is_met(wait: _Wait) -> bool:
    value, wanted = _comparable(wait.value, wait.wanted), wait.wanted
    if wait.note.get("code") == "null_in_path":
        return False
    if value is None or wanted is None:
        are_equal = value is None and wanted is None
        return (wait.op == "equals" and are_equal) or (wait.op == "notEquals" and not are_equal)
    are_equal = _are_equal(value, wanted)
    if wait.op == "equals":
        return are_equal
    if wait.op == "notEquals":
        return not are_equal
    return not are_equal and (value > wanted if wait.op == "greaterThan" else value < wanted)


def _ask(*request: Any) -> JsonRpcResponse | None:
    """One call to Unity; raises when its main thread was busy."""
    response = _transport.call_unity(*request)
    error = _error_object(response)
    if error:
        code = _error_data(error).get("code")
        # An older package has only the text.
        is_old_text = str(error.get("message")).startswith("Timeout waiting for Main Thread")
        if code == "timeout" or (code is None and is_old_text):
            raise _UnityBusyError
    return response


def _payload(response: JsonRpcResponse | None) -> JsonObject | None:
    """The result of a call that worked; an empty object is one too."""
    result = response.get("result") if response and not _error_object(response) else None
    return result if isinstance(result, dict) else None


def _failed_call(wait: _Wait, response: JsonRpcResponse | None) -> JsonRpcResponse:
    """Before the first value the error as it came, later a lost connection."""
    error = _error_object(response)
    if wait.polls > 0:
        return wait.interrupted("connection_lost", error)
    return response if response and error else {"error": {"code": -32000, "message": "Unity gave an empty answer."}}


def _read_mode(wait: _Wait, error: JsonObject | None = None) -> JsonRpcResponse | None:
    """Read the state of the Editor; an answer when that failed or when Play Mode began or ended."""
    response = _ask("get_editor_state")
    state = _payload(response)
    if state is None:
        return _failed_call(wait, response)
    wait.state = state
    if wait.start_state is None:
        wait.start_state = state
    if state.get("is_playing") == wait.start_state.get("is_playing"):
        return None
    return wait.interrupted("play_mode_entered" if state.get("is_playing") else "play_mode_exited", error)


def _failed_read(wait: _Wait, response: JsonRpcResponse | None) -> JsonRpcResponse:
    error = _error_object(response)
    # Only an answer of Unity has the key jsonrpc; an error made by the bridge has not.
    is_from_unity = bool(response and error and "jsonrpc" in response)
    if wait.polls == 0 or not is_from_unity or _error_data(error).get("code") == "editor_not_ready":
        return _failed_call(wait, response)
    # The end of Play Mode removes objects too, so the mode is looked at first.
    return _read_mode(wait, error) or wait.interrupted("object_gone", error)


def _judge(wait: _Wait, values: JsonObject) -> JsonRpcResponse | None:
    """Compare the value that was read; None when the wait goes on."""
    notes = values.get(_FIELD_NOTES_KEY)
    note = (notes.get(wait.member) if isinstance(notes, dict) else None) or {}
    if note.get("code") not in _NOTES_TO_WAIT_THROUGH:
        return _refused(str(note.get("message")))
    if wait.member not in values:
        return _refused(f"'{wait.member}' is missing in the answer of Unity. Update the Nexus Unity package.")
    value = values[wait.member]
    problem = _comparison_problem(wait, value)
    if problem is not None:
        return _refused(problem)
    wait.record(value, note)
    if not _is_met(wait):
        return None
    return wait.answer("Met", hint=_NULL_HINT) if value is None and not wait.changed else wait.answer("Met")


def _poll(wait: _Wait) -> JsonRpcResponse | None:
    """Look once; None when the wait goes on."""
    try:
        ended = _read_mode(wait) if wait.start_state is None else None
        if ended is not None:
            return ended
        response = _ask("component_values", wait.params)
        values = _payload(response)
        if values is None:
            return _failed_read(wait, response)
        # The mode is read after the value: a value of the other mode must not count.
        return _read_mode(wait) or _judge(wait, values)
    except _UnityBusyError:
        return None


def _hint(wait: _Wait) -> str:
    """Why the value did not come."""
    if wait.polls > 0:
        sentences = [
            f"'{wait.member}' is {_show(wait.value)}, at the start it was {_show(wait.first)}. "
            f"The wait needs {wait.op} {_show(wait.wanted)}."
        ]
    else:
        sentences = ["Unity was busy the whole time, so the value was never read."]
    if wait.note:
        sentences.append(str(wait.note.get("message")))
    if wait.state.get("is_playing") is False:
        sentences.append("Unity is in Edit Mode, where game code does not run. Start Play Mode first.")
    elif wait.state.get("is_paused"):
        sentences.append("The game is paused, so its code does not run.")
    if not wait.is_last_call:
        sentences.append("Nothing failed. Call the same wait again.")
    return " ".join(sentences)


def wait_for_member(args: JsonObject, max_seconds: float) -> JsonRpcResponse:
    """Wait until a member of a component has a value, for at most ``max_seconds`` in one call."""
    timeout = _first_present(args.get("timeout_seconds"), max_seconds)
    problem = _argument_problem(args, timeout)
    if problem is not None:
        return _refused(problem)
    member = args["member"]
    wait = _Wait(
        params={"instance_id": args["instance_id"], "component_name": args["component_name"], "fields": [member]},
        member=member,
        op=_first_present(args.get("op"), "equals"),
        wanted=args["value"],
        limit=min(timeout, max_seconds),
        is_last_call=timeout <= max_seconds,
        started=time.time(),
    )
    while True:
        answer = _poll(wait)
        if answer is not None:
            return answer
        left = wait.limit - (time.time() - wait.started)
        if left <= 0:
            return wait.answer("Timeout" if wait.is_last_call else "StillWaiting", hint=_hint(wait))
        time.sleep(min(_POLL_SECONDS, left))
