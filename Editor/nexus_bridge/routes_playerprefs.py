"""PlayerPrefs routing for NexusUnity: single keys, and many keys in one batch_execute call."""

from __future__ import annotations

import math
from collections.abc import Sequence
from typing import Any

from . import _transport
from .routes_base import (
    JsonObject,
    JsonRpcResponse,
    _compact,
    _dispatch,
    _error_object,
    _invalid_action,
    _result_object,
)

_MAX_ENTRIES = 50  # the limit of batch_execute
_MAX_FLOAT = 3.4028234e38
_TYPES = ("string", "int", "float")


def _refuse(message: str) -> JsonRpcResponse:
    return {"error": {"code": -32602, "message": message}}


def _is_missing(key: Any) -> bool:
    return key is None or key == ""


def _kind_of(value: Any) -> str | None:
    """The PlayerPrefs type of a JSON value; None when PlayerPrefs cannot store it."""
    if isinstance(value, str):
        return "string"
    if isinstance(value, int) and not isinstance(value, bool):
        return "int" if -(2**31) <= value < 2**31 else None
    if isinstance(value, float) and math.isfinite(value) and abs(value) <= _MAX_FLOAT:
        return "float"
    return None


def _entry_problem(key: str, value: Any, wanted: str | None) -> str | None:
    """Why this entry of values cannot be written; None when it can."""
    if key == "":
        return "values: an empty key is not allowed. Nothing was written."
    if value is None:
        return f"values: '{key}' is null. To remove a saved value use action delete. Nothing was written."
    kind = _kind_of(value)
    if kind is None:
        return (
            f"values: '{key}' cannot be stored. Allowed: a whole number (32 bit), a decimal number, a text. "
            "Nothing was written."
        )
    if wanted is None or kind == wanted or (wanted == "float" and kind == "int"):
        return None
    return f"values: '{key}' is not of the type {wanted}. Nothing was written."


def _values_problem(args: JsonObject) -> str | None:
    """Why this call with values cannot be sent; None when it can."""
    values, wanted = args["values"], args.get("type")
    if args.get("key") is not None or args.get("value") is not None:
        return "Pass key and value, or values, not both. Nothing was written."
    if not isinstance(values, dict) or not 1 <= len(values) <= _MAX_ENTRIES:
        return 'values must be an object with 1 to 50 entries, for example {"Level": 5}. Nothing was written.'
    if wanted is not None and wanted not in _TYPES:
        return "type must be string, int or float. Nothing was written."
    problems = (_entry_problem(key, value, wanted) for key, value in values.items())
    return next((problem for problem in problems if problem is not None), None)


def _keys_problem(args: JsonObject) -> str | None:
    """Why this call with keys cannot be sent; None when it can."""
    keys = args["keys"]
    if args.get("key") is not None:
        return "Pass key or keys, not both. Nothing was deleted."
    if (
        not isinstance(keys, list)
        or not 1 <= len(keys) <= _MAX_ENTRIES
        or not all(isinstance(key, str) and key for key in keys)
    ):
        return "keys must be a list with 1 to 50 key names. Nothing was deleted."
    if "all" in keys:
        return (
            "'all' is not allowed in keys, because it stands for every saved value. Nothing was deleted. "
            'To clear everything use key "all" with confirm true.'
        )
    return None


def _send_batch(method: str, rows: Sequence[JsonObject], done_name: str) -> tuple[list[str], JsonRpcResponse]:
    """Call method once per row in one batch; returns the keys that are done and the answer without them."""
    response = _transport.call_unity("batch_execute", {"requests": [{"method": method, "params": row} for row in rows]})
    if _error_object(response) is not None:
        return [], response
    results = _result_object(response).get("results")
    if not isinstance(results, list) or len(results) != len(rows) or None in results:
        message = (
            "Unexpected answer from batch_execute. The outcome is UNKNOWN: "
            "read the keys back before you send this again."
        )
        return [], {"error": {"code": -32000, "message": message}}

    done: list[str] = []
    failed: list[JsonObject] = []
    for index, row in enumerate(rows):
        result = results[index]
        if isinstance(result, dict) and result.get("status") == "Error":
            failed.append({"key": row["key"], "message": result.get("message")})
        else:
            done.append(row["key"])
    if not failed:
        return done, {"result": {"status": "Success"}}
    message = f"{len(failed)} of {len(rows)} keys failed. The keys under '{done_name}' are done and stay so."
    return done, {"result": {"status": "Partial" if done else "Failed", "failed": failed, "message": message}}


def _with_done(response: JsonRpcResponse, name: str, done: Any) -> JsonRpcResponse:
    return response if "error" in response else {"result": {**response["result"], name: done}}


def _set_many(args: JsonObject) -> JsonRpcResponse:
    problem = _values_problem(args)
    if problem is not None:
        return _refuse(problem)
    rows = [
        {"key": key, "value": value, "type": args.get("type") or _kind_of(value)}
        for key, value in args["values"].items()
    ]
    done, response = _send_batch("set_player_pref", rows, "written")
    return _with_done(response, "written", {row["key"]: row["type"] for row in rows if row["key"] in done})


def _delete_many(args: JsonObject) -> JsonRpcResponse:
    problem = _keys_problem(args)
    if problem is not None:
        return _refuse(problem)
    done, response = _send_batch("delete_player_pref", [{"key": key} for key in dict.fromkeys(args["keys"])], "deleted")
    return _with_done(response, "deleted", done)


def _get(args: JsonObject) -> JsonRpcResponse:
    if _is_missing(args.get("key")):
        return _refuse("key is required. Nothing was read.")
    return _transport.call_unity(
        "get_player_pref", _compact({"key": args.get("key"), "type": args.get("type", "string")})
    )


def _set(args: JsonObject) -> JsonRpcResponse:
    if args.get("values") is not None:
        return _set_many(args)
    if _is_missing(args.get("key")):
        return _refuse("key is required (or values for several keys). Nothing was written.")
    if args.get("value") is None:
        return _refuse("value is required. Nothing was written. To remove a saved value use action delete.")
    return _transport.call_unity(
        "set_player_pref",
        _compact({"key": args.get("key"), "value": args.get("value"), "type": args.get("type", "string")}),
    )


def _delete(args: JsonObject) -> JsonRpcResponse:
    if args.get("keys") is not None:
        return _delete_many(args)
    if _is_missing(args.get("key")):
        return _refuse("key is required (or keys for several keys). Nothing was deleted.")
    return _transport.call_unity(
        "delete_player_pref", _compact({"key": args.get("key"), "confirm": args.get("confirm")})
    )


def _list(_args: JsonObject) -> JsonRpcResponse:
    return _transport.call_unity("list_player_prefs")


_ACTIONS = {"get": _get, "set": _set, "delete": _delete, "list": _list}


def _route_playerprefs_manager(args: JsonObject) -> JsonRpcResponse:
    action = args.get("action")
    response = _dispatch(_ACTIONS, action, args)
    return response if response is not None else _invalid_action(action, list(_ACTIONS))
