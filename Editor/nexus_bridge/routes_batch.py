"""The batch action of unity_hierarchy_manager: many normal tool calls sent as one batch_execute request."""

from __future__ import annotations

from typing import Any

from . import _transport
from .routes_base import (
    ActionHandler,
    JsonObject,
    JsonRpcResponse,
    _alias,
    _error_object,
    _invalid_params,
    json_type_name,
)
from .routes_managers import (
    _HIERARCHY_ALIASES,
    _ignored_names_text,
    _route_component_manager,
    _route_hierarchy_manager,
    _route_search_manager,
)

_MAX_OPERATIONS = 50  # the limit of batch_execute
_ON_ERROR = ("stop", "continue")
_NOTHING = "Nothing was changed."
_ALLOWED = "Allowed: hierarchy_manager, component_manager, invoke_method, search_manager (path, regex)."

_BATCH_ROUTES: dict[str, ActionHandler] = {
    "hierarchy_manager": _route_hierarchy_manager,
    "component_manager": _route_component_manager,
    "invoke_method": lambda args: _transport.call_unity("invoke_method", args),
    "search_manager": _route_search_manager,
}

# Actions that need several server calls. They must be named here: while an operation is translated a route gets an
# empty answer, so it often stops after its first call, and the rest would be lost without a word.
_NOT_IN_A_BATCH: dict[str, tuple[str, ...]] = {"hierarchy_manager": ("batch", "get")}

_QUICK_SEARCHES = ("path", "regex")
_WORD_KEYS = {"invoke_method": "method_name", "search_manager": "strategy"}
_TRANSFORM_KEYS = ("position", "rotation", "scale", "eulerAngles", "localScale")

# Raw methods whose answer is what the caller asked for, so the row carries it whole.
_READS = frozenset(
    {
        "inspect_component",
        "get_component_schema",
        "component_values",
        "invoke_method",
        "find_by_path",
        "find_objects",
    }
)
# Keys of a write's answer that its row does not repeat, and the ones that are always the row's own.
_NOT_IN_A_ROW = frozenset({"status", "message", "data", "index", "ok", "error", "result"})


def _refuse(message: str) -> JsonRpcResponse:
    return {"error": {"code": -32602, "message": f"{message} {_NOTHING}"}}


def _unknown_outcome(message: str) -> JsonRpcResponse:
    data = {"code": "unknown", "outcome": "unknown", "retryable": False}
    return {"error": {"code": -32000, "message": message, "data": data}}


def _batch_arguments_problem(operations: Any, on_error: Any) -> JsonRpcResponse | None:
    """The refusal for a wrong ``operations`` or ``on_error`` as a whole, else None."""
    problem = None
    if not isinstance(operations, list):
        got = json_type_name(operations)
        problem = f"'operations' must be an array of 1 to {_MAX_OPERATIONS} objects, got {got}."
    elif not operations:
        problem = "'operations' is empty."
    elif len(operations) > _MAX_OPERATIONS:
        count = len(operations)
        problem = f"'operations' takes at most {_MAX_OPERATIONS} entries, got {count}. Send them in several batches."
    elif on_error not in _ON_ERROR:
        problem = f"'on_error' must be one of: {', '.join(_ON_ERROR)}."
    return None if problem is None else _invalid_params(f"{problem} {_NOTHING}")


def _tool_name(operation: JsonObject) -> str:
    return operation["tool"].removeprefix("unity_")


def _is_allowed(tool: str, word: Any) -> bool:
    if tool == "search_manager":
        return not isinstance(word, str) or word in _QUICK_SEARCHES
    return tool in _BATCH_ROUTES and word not in _NOT_IN_A_BATCH.get(tool, ())


def _create_with_transform_problem(index: int, operation: JsonObject) -> str | None:
    """create_empty sets a transform with a second server call, which a batch cannot make."""
    creates = _alias(operation.get("action"), _HIERARCHY_ALIASES) == "create_empty"
    if not creates or all(operation.get(key) is None for key in _TRANSFORM_KEYS):
        return None
    return (
        f"Operation {index} (hierarchy_manager create_empty): position, rotation and scale cannot be set here, they need "
        "a second server call. Leave them out and send set_transform with the new id afterwards."
    )


def _operation_problem(index: int, operation: Any) -> str | None:
    """Why this operation cannot stand in a batch, before its route is asked; None when it can."""
    if not isinstance(operation, dict):
        return f"Operation {index} must be an object, got {json_type_name(operation)}."
    tool = operation.get("tool")
    if not isinstance(tool, str) or not tool:
        return f"Operation {index} has no 'tool'. {_ALLOWED}"
    tool = _tool_name(operation)
    key = _WORD_KEYS.get(tool, "action")
    word = operation.get(key)
    if not _is_allowed(tool, word):
        label = f"{tool} {word}" if isinstance(word, str) else tool
        return f"Operation {index} ({label}) cannot run in a batch. {_ALLOWED}"
    if not isinstance(word, str):
        return f"Operation {index} ({tool}): '{key}' must be a string, got {json_type_name(word)}."
    return _create_with_transform_problem(index, operation) if tool == "hierarchy_manager" else None


def _call_route(operation: JsonObject) -> JsonRpcResponse:
    """Run the normal route of the operation's tool; only useful inside ``_transport.answered_by``."""
    args = {key: value for key, value in operation.items() if key != "tool"}
    return _BATCH_ROUTES[_tool_name(operation)](args)


def _translate(index: int, operation: Any) -> tuple[JsonObject, str | None]:
    """The raw request of one operation, or why there is none. Nothing is sent."""
    problem = _operation_problem(index, operation)
    if problem is not None:
        return {}, problem
    sent: list[JsonObject] = []

    def record(method: str, params: JsonObject) -> JsonRpcResponse:
        sent.append({"method": method, "params": params})
        return {"result": {}}

    with _transport.answered_by(record):
        response = _call_route(operation)
    label = f"Operation {index} ({_tool_name(operation)})"
    error = _error_object(response)
    if not sent and error is not None:
        text = str(error.get("message")).removesuffix(_NOTHING).rstrip().removesuffix(".")
        return {}, f"{label}: {text}."
    if len(sent) != 1:
        return {}, f"{label}: this action needs several server calls and cannot run in a batch. Call it on its own."
    return sent[0], None


def _failure_text(entry: Any) -> str:
    message = entry.get("message") if isinstance(entry, dict) else entry
    return message if isinstance(message, str) and message else "Not everything was applied, see errors."


def _read_result(operation: JsonObject, entry: Any) -> Any:
    """What the single call would return: its route runs again, with the server's entry as the answer."""
    with _transport.answered_by(lambda _method, _params: {"result": entry}):
        response = _call_route(operation)
    return entry if _error_object(response) is not None else response.get("result")


def _subtree_row(row: JsonObject, operation: JsonObject, entry: Any) -> JsonObject:
    """An older package reads the start object only. The route knows its answers, so it judges the entry again."""
    answer = {"result": entry} if row["ok"] else {"error": {"code": -32000, "message": _failure_text(entry)}}
    with _transport.answered_by(lambda _method, _params: answer):
        response = _call_route(operation)
    error = _error_object(response)
    if error is None:
        return {**row, "result": response.get("result")}
    return {**row, "ok": False, "error": _failure_text(error)}


def _row(index: int, operation: JsonObject, method: str, entry: Any, ok: bool) -> JsonObject:
    row: JsonObject = {"index": index, "ok": ok}
    if method == "component_values" and operation.get("include_children") is True:
        return _subtree_row(row, operation, entry)
    if ok and method in _READS:
        return {**row, "result": _read_result(operation, entry)}
    if not ok:
        row["error"] = _failure_text(entry)
    if not isinstance(entry, dict):
        return row
    row.update({key: value for key, value in entry.items() if key not in _NOT_IN_A_ROW})
    if not row.get("errors", True):
        del row["errors"]
    data = entry.get("data")
    if isinstance(data, dict) and "instance_id" in data:
        row["instance_id"] = data["instance_id"]
    return row


def _count_failed_rows(result: JsonObject) -> JsonObject:
    """The answer with the counts of its rows: the server counts a read that it did not understand as applied."""
    rows = result["results"]
    failed = [row["index"] for row in rows if not row["ok"]]
    found = [index for index in failed if index not in result["failed_indexes"]]
    if not found:
        return result
    message = (
        f"This Unity package did not understand operation {', '.join(map(str, found))}, see results; the batch did not "
        "stop there. Nothing was changed by it."
    )
    return {
        "code": "partial",
        "outcome": "partial",
        "retryable": False,
        **result,
        "status": "Partial",
        "applied": len(rows) - len(failed),
        "failed": len(failed),
        "failed_indexes": failed,
        "message": f"{result['message']} {message}" if result.get("message") else message,
    }


def _batch_error(response: JsonRpcResponse) -> JsonRpcResponse:
    """An error of the whole call; after a broken connection nobody knows whether the batch ran."""
    error = response["error"]
    message = str(error.get("message")) if isinstance(error, dict) else ""
    if not message.startswith("Unity Server unreachable") or "Nothing is listening" in message:
        return response
    message += " It is UNKNOWN whether the batch ran: read one of its objects back before you send it again."
    return {**response, "error": {**error, "message": message}}


def _fail_ignored_names(requests: list[JsonObject], result: JsonObject) -> JsonObject:
    """The answer with each duplicate failed whose ``names`` an older package ignored; the package did not stop there."""
    entries = list(result["results"])
    ran = len(entries) - result["skipped"]
    ignored: list[int] = []
    for index in range(ran):
        request, entry = requests[index], entries[index]
        if request["method"] != "duplicate_object" or not isinstance(entry, dict):
            continue
        text = _ignored_names_text(request["params"], entry)
        if text is not None:
            entries[index] = {**entry, "message": text}
            ignored.append(index)
    if not ignored:
        return result
    failed = sorted({*result["failed_indexes"], *ignored})
    message = (
        f"This Unity package ignored 'names' in operation {', '.join(map(str, ignored))}: one copy without the new "
        "names exists for each, see results. Do not send these again; update the package."
    )
    if ignored[0] < ran - 1:
        message += " Later operations ran all the same."
    return {
        "code": "partial",
        "outcome": "partial",
        "retryable": False,
        **result,
        "status": "Partial",
        "applied": ran - len(failed),
        "failed": len(failed),
        "failed_indexes": failed,
        "message": f"{result['message']} {message}" if result.get("message") else message,
        "results": entries,
    }


def _batch_answer(operations: list[JsonObject], requests: list[JsonObject], response: Any) -> JsonRpcResponse:
    """The server's answer with one row per operation that ran instead of the raw entries."""
    if _error_object(response) is not None:
        return _batch_error(response)
    result = response.get("result")
    failed = result.get("failed_indexes") if isinstance(result, dict) else None
    if not isinstance(failed, list):
        return _unknown_outcome(
            f"The Nexus package in Unity is older than this bridge: it ran all {len(requests)} operations, also after an "
            "error, and did not count errors. The outcome is UNKNOWN: read the objects back, do not send the batch "
            "again, and update the package."
        )
    entries, skipped = result.get("results"), result.get("skipped")
    if not isinstance(entries, list) or len(entries) != len(requests) or not isinstance(skipped, int):
        return _unknown_outcome(
            "Unexpected answer from batch_execute. The outcome is UNKNOWN: read the objects back before you send this again."
        )
    result = _fail_ignored_names(requests, result)
    entries, failed = result["results"], result["failed_indexes"]
    rows = [
        _row(index, operations[index], requests[index]["method"], entries[index], index not in failed)
        for index in range(len(entries) - skipped)
    ]
    return {"result": _count_failed_rows({**result, "results": rows})}


def _route_batch(args: JsonObject) -> JsonRpcResponse:
    """Check and translate all operations first, then send them as one request."""
    operations, on_error = args.get("operations"), args.get("on_error")
    if on_error is None:
        on_error = "stop"
    refusal = _batch_arguments_problem(operations, on_error)
    if refusal is not None:
        return refusal
    requests: list[JsonObject] = []
    for index, operation in enumerate(operations):
        request, problem = _translate(index, operation)
        if problem is not None:
            return _refuse(problem)
        requests.append(request)
    response = _transport.call_unity("batch_execute", {"requests": requests, "on_error": on_error})
    return _batch_answer(operations, requests, response)


def route_hierarchy_tool(args: JsonObject) -> JsonRpcResponse:
    """The handler of ``hierarchy_manager``: a batch, or one normal action."""
    return _route_batch(args) if args.get("action") == "batch" else _route_hierarchy_manager(args)
