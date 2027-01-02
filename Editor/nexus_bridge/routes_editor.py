"""Editor controller, execution, and utility routing for NexusUnity."""

from __future__ import annotations

import json
import re
import time
from typing import Any

from . import _transport
from .routes_base import (
    ActionHandler,
    JsonObject,
    JsonRpcResponse,
    _compact,
    _compile_failed_keys,
    _dispatch,
    _error_data,
    _error_object,
    _first_present,
    _invalid_action,
    _invalid_params,
    _number_error,
    _result_object,
    agent_error,
    json_type_name,
)
from .routes_wait_member import wait_for_member
from .schemas import MCP_TOOLS


def _poll_test_results(
    start_time: float, timeout: float, poll_interval: float, prev_time: str | None, result_path: str | None
) -> tuple[JsonRpcResponse | None, str | None]:
    """Poll until new results appear; returns (response or None on timeout, last error it waited through)."""
    last_error: str | None = None
    while time.time() - start_time < timeout:
        params = {"result_path": result_path} if result_path else {}
        current_resp = _transport.call_unity("get_test_results", params)
        error = current_resp.get("error") if current_resp else None
        if error:
            message = str(error.get("message", ""))
            # The package tests stop and restart the server, and a run can trigger a domain reload,
            # so the server drops out for a few seconds mid-run. A long test keeps the main thread busy.
            # Keep polling until the timeout in both cases.
            busy = _error_data(error).get("code") == "timeout"
            if not busy and not message.startswith("Unity Server unreachable"):
                return current_resp, last_error
            last_error = message
        else:
            payload = _result_object(current_resp)
            if payload.get("status") == "Success" and payload.get("timestamp_utc") != prev_time:
                test_results = dict(payload)
                test_results["time_waited_seconds"] = round(time.time() - start_time, 2)
                return {"result": test_results}, last_error

        time.sleep(poll_interval)
    return None, last_error


def _run_tests_wait(args: JsonObject) -> JsonRpcResponse:
    number_error = _number_error(args, "timeout_seconds", "poll_interval_seconds")
    if number_error is not None:
        return number_error
    timeout = _first_present(args.get("timeout_seconds"), 180)
    poll_interval = _first_present(args.get("poll_interval_seconds"), 1.0)
    start_time = time.time()

    prev_resp = _transport.call_unity("get_test_results")
    if _error_data(_error_object(prev_resp)).get("code") == "timeout":
        # Without the old time stamp the first poll would report the old results as the new ones.
        return prev_resp
    prev_payload = _result_object(prev_resp)
    prev_time = prev_payload.get("timestamp_utc") if prev_payload.get("status") == "Success" else None

    run_params = _compact({"mode": args.get("mode", "EditMode"), "filter": args.get("filter")})
    trigger_resp = _transport.call_unity("run_tests", run_params)
    if trigger_resp and "error" in trigger_resp:
        return trigger_resp

    trigger_payload = _result_object(trigger_resp)
    if trigger_payload.get("status") not in ("Submitted", "Success"):
        return {"result": trigger_payload}

    result_path = trigger_payload.get("result_path")
    polled, last_error = _poll_test_results(start_time, timeout, poll_interval, prev_time, result_path)
    if polled is not None:
        return polled

    timeout_result = {
        "status": "Timeout",
        "message": "Timed out waiting for a new Unity TestResults XML file.",
        "time_waited_seconds": round(time.time() - start_time, 2),
        "trigger": trigger_payload,
    }
    if isinstance(result_path, str):
        timeout_result["result_path"] = result_path
    if last_error:
        timeout_result["last_error"] = last_error
    return {"result": timeout_result}


_READINESS_POLL_SECONDS = 0.2


def _epoch_value(epoch: object, key: str) -> int:
    if not isinstance(epoch, dict):
        return 0
    value = epoch.get(key, 0)
    return value if isinstance(value, int) else 0


def _compilation_result(status: str, ready: bool, reason: str, epoch: JsonObject, start_time: float) -> JsonRpcResponse:
    return {
        "result": {
            "status": status,
            "ready": ready,
            "reason": reason,
            "epoch": epoch,
            "time_waited_seconds": round(time.time() - start_time, 2),
        }
    }


def _scene_report(source: JsonObject) -> JsonObject:
    """What the refreshes did with open scenes that were changed on disk, ready to be added to an answer."""
    scenes = source.get("scenes")
    return {"scenes": scenes} if isinstance(scenes, list) and scenes else {}


def _scenes_delivered(answer: JsonRpcResponse) -> JsonRpcResponse:
    """Tell Unity which scene entries this answer carries, so that it reports each one once. Unity keeps all others."""
    report = _scene_report(_result_object(answer))
    if report:
        _transport.call_unity("is_editor_idle", {"delivered_scenes": report["scenes"]})
    return answer


def _readiness_cycle_finished(
    baseline_compile: int, baseline_reload: int, payload: JsonObject, saw_blocked: bool
) -> bool:
    """Accept ready immediately when idle. After a blocked snapshot, require an epoch move or an explicit no-op."""
    if not payload.get("ready") or payload.get("reconnect"):
        return False
    if not saw_blocked:
        return payload.get("reason") in ("ready", "already_ready")
    epoch = payload.get("epoch") if isinstance(payload.get("epoch"), dict) else {}
    if _epoch_value(epoch, "reload") > baseline_reload or _epoch_value(epoch, "compile") > baseline_compile:
        return True
    return payload.get("reason") == "already_ready"


def _wait_for_compilation(timeout: float, start_time: float | None = None) -> JsonRpcResponse:
    """Re-poll Editor readiness. A dropped connection is not success; one HTTP call cannot span a domain reload."""
    start_time = time.time() if start_time is None else start_time
    baseline_compile = 0
    baseline_reload = 0
    have_baseline = False
    saw_blocked = False
    last_reason = "timeout"
    last_epoch: JsonObject = {}
    while time.time() - start_time < timeout:
        resp = _transport.call_unity("is_editor_idle")
        payload = _result_object(resp)
        epoch = payload.get("epoch")
        if "ready" not in payload or not isinstance(epoch, dict):
            last_reason = "domain_reload" if not resp or "error" in (resp or {}) else "unknown"
            time.sleep(_READINESS_POLL_SECONDS)
            continue
        if not have_baseline:
            baseline_compile = _epoch_value(epoch, "compile")
            baseline_reload = _epoch_value(epoch, "reload")
            have_baseline = True
        last_epoch = epoch
        last_reason = str(payload.get("reason") or "unknown")
        if payload.get("reconnect") or last_reason == "domain_reload" or not payload.get("ready"):
            saw_blocked = True
            time.sleep(_READINESS_POLL_SECONDS)
            continue
        # Broken code is a finished state: Unity is ready and no reload will come, so no new epoch is needed.
        broken = _compile_failed_keys(payload)
        if broken or _readiness_cycle_finished(baseline_compile, baseline_reload, payload, saw_blocked):
            answer = _compilation_result("Failed" if broken else "Ready", not broken, last_reason, epoch, start_time)
            answer["result"].update({**broken, "code": "compile_errors"} if broken else {})
            answer["result"].update(_scene_report(payload))
            return answer
        saw_blocked = True
        time.sleep(_READINESS_POLL_SECONDS)
    return _compilation_result("Timeout", False, last_reason, last_epoch, start_time)


def _route_list_tools(_: JsonObject) -> JsonRpcResponse:
    return {"result": {"tools": MCP_TOOLS}}


def _files_problem(files: Any) -> str | None:
    """The first wrong shape in ``files`` of write_and_compile, or None when all entries can be sent."""
    if not isinstance(files, list):
        return f"'files' must be an array, got {json_type_name(files)}."
    for index, entry in enumerate(files):
        if not isinstance(entry, dict):
            return f"files[{index}] must be an object, got {json_type_name(entry)}."
        path, content = entry.get("path"), entry.get("content")
        if not isinstance(path, str) or not path:
            return f"files[{index}].path must be a non-empty string, got {json_type_name(path)}."
        if not isinstance(content, str):
            return f"files[{index}].content must be a string, got {json_type_name(content)}."
    return None


def _route_write_and_compile(args: JsonObject) -> JsonRpcResponse:
    files: Any = args.get("files")
    problem = _files_problem(files)
    if problem is not None:
        return _invalid_params(f"{problem} NOT applied: no file was written.")
    confirm = args.get("confirm", True)
    start_time: float = time.time()
    clear_resp = _transport.call_unity("clear_logs")
    if _error_data(_error_object(clear_resp)).get("outcome") == "not_applied":
        # Nothing is written yet, and the errors of an earlier compile would be reported as new ones.
        return clear_resp

    write_errors: list[JsonObject] = []
    for file_info in files:
        write_resp = _transport.call_unity(
            "write_file",
            _compact({"path": file_info["path"], "content": file_info["content"], "confirm": confirm}),
        )
        write_error = _error_object(write_resp)
        if write_error is not None:
            write_errors.append({"path": file_info["path"], "error": agent_error(write_error)})

    if write_errors:
        return {"result": {"status": "Failed", "message": "Failed to write some files", "errors": write_errors}}

    wait_resp = _wait_for_compilation(timeout=90, start_time=start_time)
    wait_result = _result_object(wait_resp)
    wait_status: str = wait_result["status"]
    time_waited: float = wait_result["time_waited_seconds"]

    compiler_errors: list[JsonObject] = []
    if wait_status in ("Ready", "Failed"):
        log_resp = _transport.call_unity("read_logs", {"count": 200})
        log_payload = _result_object(log_resp)
        if log_resp and "result" in log_resp:
            for log_entry in log_payload.get("logs", []):
                entry_type = str(log_entry.get("Type", log_entry.get("type", ""))).lower()
                if entry_type in ["error", "exception", "assert"]:
                    compiler_errors.append(log_entry)

    failure: JsonObject = {}
    if wait_status == "Failed":
        failure = _compact(
            {"code": wait_result.get("code"), "hint": None if compiler_errors else wait_result.get("hint")}
        )
    answer: JsonRpcResponse = {
        "result": {
            "status": "Failed" if compiler_errors else wait_status,
            "time_waited_seconds": time_waited,
            "compiler_errors": compiler_errors,
            **failure,
            **_scene_report(wait_result),
        }
    }
    return _scenes_delivered(answer)


def _call(method: str) -> ActionHandler:
    return lambda _args: _transport.call_unity(method)


def _requires_state(method: str, message: str) -> ActionHandler:
    """Forward ``state`` as ``value``; without it, answer an error and call nothing."""

    def handler(args: JsonObject) -> JsonRpcResponse:
        state = args.get("state")
        if state is None:
            return {"error": {"code": -32602, "message": message}}
        return _transport.call_unity(method, {"value": state})

    return handler


def _run_tests_wait_action(args: JsonObject) -> JsonRpcResponse:
    """Look up _run_tests_wait at call time so callers and tests can replace it."""
    return _run_tests_wait(args)


def _empty_logs_hint(text: str, is_type: bool) -> str:
    """Say why a filtered read_logs found nothing, so that "no entries" is not taken for "no errors"."""
    if is_type:
        reason = f"No entry has the type '{text}'. error, exception, warning and log are separate types."
    else:
        reason = f"No entry contains '{text}'. The filter is plain text, not a regex, and case-sensitive."
    return f"{reason} Entries from before the last script reload or clear_logs are gone."


def _read_logs(args: JsonObject) -> JsonRpcResponse:
    """Read the console; ``filter`` is a log type or a text, and the server applies it before ``count``."""
    count = args.get("count")
    params: JsonObject = {"count": 100 if count is None else count}
    text = args.get("filter")
    if text is None or text == "":
        return _transport.call_unity("read_logs", params)
    if isinstance(text, (int, float)) and not isinstance(text, bool):
        text = str(text)
    if not isinstance(text, str):
        return {"error": {"code": -32602, "message": "filter must be text. Nothing was read."}}
    is_type = text.lower() in ("error", "exception", "warning", "log")
    params["filter_type" if is_type else "search_text"] = text
    response = _transport.call_unity("read_logs", params)
    result = _result_object(response)
    if isinstance(params["count"], int) and params["count"] > 0 and result.get("logs") == []:
        result["hint"] = _empty_logs_hint(text, is_type)
    return response


_LOOK_DEFAULT_EDGE = 768
_LOOK_MAX_EDGE = 1568
_NO_IMAGE = "The capture returned no image."
_GAME_VIEW_CLOSED = "Game View window not found or not open."
_OPEN_GAME_VIEW = (
    'Open it with unity_editor_controller(action="menu", item_path="Window/General/Game"), then call again.'
)
_STALE_PICTURE = (
    "No picture: in Edit Mode Unity does not redraw the Game view while another app is in front, so the picture "
    'would show an old state. Call unity_editor_controller(action="play", state=true), then '
    'unity_wait(condition="play_mode", state=true); both work in the background. Then look again.'
)
_PAUSED_PICTURE = (
    "No picture: the Editor is paused and the game has no single main camera that Nexus can draw once more, so "
    "changes made since the pause would be missing. "
    'Call unity_editor_controller(action="pause", state=false), look, then pause again.'
)


def _is_whole_view(instance_id: Any) -> bool:
    """True if no object is named; 0 means "no object" on the server. ``False == 0`` in Python, so check the type."""
    return instance_id is None or (type(instance_id) in (int, str) and instance_id in ("", 0, "0"))


def _look_object(args: JsonObject) -> JsonObject:
    """The one object to crop to, as the server takes it: ``target`` for a scene path, else ``instance_id``."""
    target, instance_id = args.get("target"), args.get("instance_id")
    if target is None or target == "":
        if instance_id is None or instance_id == "":
            return {}
        if not isinstance(instance_id, str):
            return {"instance_id": instance_id}
        if re.fullmatch(r"-?[0-9]+", instance_id):
            return {"instance_id": int(instance_id)}
        target = instance_id
    return {"target": target.removeprefix("/") if isinstance(target, str) else target}


def _look_params(args: JsonObject) -> JsonObject:
    edge = args.get("max_dimension")
    if edge is None:
        edge = _LOOK_DEFAULT_EDGE
    elif isinstance(edge, int) and not isinstance(edge, bool) and not 1 <= edge <= _LOOK_MAX_EDGE:
        edge = _LOOK_MAX_EDGE
    delivery = args.get("delivery")
    return {"delivery": "base64" if delivery is None else delivery, "max_dimension": edge, **_look_object(args)}


def _look_error(message: str, code: str, retryable: bool) -> JsonRpcResponse:
    return {"error": {"code": -32000, "message": message, "data": {"code": code, "retryable": retryable}}}


def _look_failure(error: Any) -> JsonRpcResponse:
    """Turn the ``error`` of a failed envelope into a JSON-RPC error that names the next step."""
    error = error if isinstance(error, dict) else {}
    message = error.get("message") or _NO_IMAGE
    hint = _OPEN_GAME_VIEW if message == _GAME_VIEW_CLOSED else error.get("hint")
    text = f"{message} {hint}" if hint else message
    return _look_error(text, error.get("code") or "capture_failed", error.get("retryable") or False)


def _look_answer(data: JsonObject, as_file: bool) -> JsonRpcResponse:
    image = data.get("file_path" if as_file else "base64")
    if not image:
        return _look_error(_NO_IMAGE, "capture_failed", True)
    facts = {key: data[key] for key in ("width", "height", "source", "is_playing", "is_paused") if key in data}
    if as_file:
        return {"result": {"file_path": image, **facts}}
    mime_type = "image/png" if data.get("encoding") == "png" else "image/jpeg"
    return {
        "content": [
            {"type": "image", "data": image, "mimeType": mime_type},
            {"type": "text", "text": json.dumps(facts, separators=(",", ":"))},
        ]
    }


def _route_look(args: JsonObject) -> JsonRpcResponse:
    """A current picture of the Game view, or an error; never a picture that may show an old state."""
    if args.get("target") not in (None, "") and not _is_whole_view(args.get("instance_id")):
        message = "Pass instance_id or target, not both. Nothing was captured."
        return {"error": {"code": -32602, "message": message}}

    params = _look_params(args)
    response = _transport.call_unity("nexus.capture_game_view", params)
    if _error_object(response) is not None:
        return response
    envelope = _result_object(response)
    if envelope.get("ok") is False:
        return _look_failure(envelope.get("error"))

    data = envelope.get("data")
    data = data if isinstance(data, dict) else {}
    if data.get("may_be_stale"):
        stale = _PAUSED_PICTURE if data.get("is_paused") else _STALE_PICTURE
        return _look_error(stale, "capture_failed", False)
    return _look_answer(data, params["delivery"] == "file")


_EDITOR_ACTIONS: dict[str, ActionHandler] = {
    "undo": _call("undo"),
    "redo": _call("redo"),
    "play": _requires_state(
        "toggle_play_mode", "play needs state: true to enter Play Mode, false to leave it. Nothing was changed."
    ),
    "pause": _requires_state(
        "pause_play_mode", "pause needs state: true to pause, false to continue. Nothing was changed."
    ),
    "step": _call("step_frame"),
    "menu": lambda args: _transport.call_unity("execute_menu_item", {"item_path": args.get("item_path")}),
    "read_logs": _read_logs,
    "clear_logs": _call("clear_logs"),
    "get_state": _call("get_editor_state"),
    "get_server_status": _call("get_server_status"),
    "refresh_assets": _call("refresh_asset_database"),
    "run_tests": lambda args: _transport.call_unity(
        "run_tests", _compact({"mode": args.get("mode", "EditMode"), "filter": args.get("filter")})
    ),
    "get_test_results": lambda args: _transport.call_unity(
        "get_test_results", _compact({"result_path": args.get("result_path")})
    ),
    "run_tests_wait": _run_tests_wait_action,
    "get_tool_usage_stats": _call("get_tool_usage_stats"),
    "reset_tool_usage_stats": _call("reset_tool_usage_stats"),
    "look": _route_look,
}


def _route_editor_controller(args: JsonObject) -> JsonRpcResponse:
    action = args.get("action")
    result = _dispatch(_EDITOR_ACTIONS, action, args)
    if result is not None:
        return result
    return _invalid_action(action, list(_EDITOR_ACTIONS))


def _is_condition_ready(condition: str, target_state: bool) -> JsonObject | None:
    """The answer of Unity that meets the condition; None if it does not, or if there is no answer."""
    if condition == "play_mode":
        state = _result_object(_transport.call_unity("get_editor_state"))
        return state if state and state.get("is_playing") == target_state else None
    if condition == "import":
        state = _result_object(_transport.call_unity("is_asset_import_idle"))
        return state if state.get("is_idle") else None
    if condition == "editor_idle":
        state = _result_object(_transport.call_unity("is_editor_idle"))
        return state if state.get("is_idle") else None
    return None


def _wait_for_condition_loop(condition: str, timeout: float, start_time: float, target_state: bool) -> JsonObject:
    while time.time() - start_time < timeout:
        state = _is_condition_ready(condition, target_state)
        if state is not None:
            return {"status": "Ready", **_compile_failed_keys(state)}
        time.sleep(1.0)
    return {"status": "Timeout"}


# One tool call must end before the MCP client gives up (about 60 s).
_WAIT_SECONDS_MAX = 45


def _wait_for_seconds(seconds: Any) -> JsonRpcResponse:
    """Pause in the bridge; Unity is never called."""
    if isinstance(seconds, bool) or not isinstance(seconds, (int, float)) or not 0 <= seconds <= _WAIT_SECONDS_MAX:
        message = f"seconds must be a number from 0 to {_WAIT_SECONDS_MAX}. Call wait again for a longer pause."
        return {"error": {"code": -32602, "message": message}}
    start_time = time.time()
    time.sleep(seconds)
    return {"result": {"status": "Ready", "time_waited_seconds": round(time.time() - start_time, 2)}}


def _route_wait(args: JsonObject) -> JsonRpcResponse:
    number_error = _number_error(args, "timeout_seconds")
    if number_error is not None:
        return number_error
    condition: Any = args.get("condition")
    timeout: float = _first_present(args.get("timeout_seconds"), 60)
    start_time: float = time.time()

    if condition == "compilation":
        return _scenes_delivered(_wait_for_compilation(timeout=timeout, start_time=start_time))
    if condition in ("play_mode", "import", "editor_idle"):
        target_state = args.get("state", True)
        answer = _wait_for_condition_loop(condition, timeout, start_time, target_state)
        return {"result": {**answer, "time_waited_seconds": round(time.time() - start_time, 2)}}
    if condition == "seconds":
        return _wait_for_seconds(args.get("seconds"))
    if condition == "member":
        return wait_for_member(args, _WAIT_SECONDS_MAX)
    return _invalid_action(condition, ["compilation", "play_mode", "import", "editor_idle", "seconds", "member"])
