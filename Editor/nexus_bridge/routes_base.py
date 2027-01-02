"""Routing base helpers and types for NexusUnity Python bridge."""

from __future__ import annotations

from typing import Any
from collections.abc import Callable, Mapping, Sequence

from . import _transport

JsonObject = dict[str, Any]
JsonRpcResponse = dict[str, Any]
ActionHandler = Callable[[JsonObject], JsonRpcResponse]

# Where component_values puts the reasons for fields that it could not read; no C# member can have this name.
_FIELD_NOTES_KEY = "$notes"

COMPILE_FAILED_HINT = (
    'The code does not compile; Unity runs the OLD code. unity_editor_controller(action="read_logs") shows the '
    "errors; if it shows none, the list was cleared and only Unity's Console window still has them. "
    "After a repair call refresh_assets, then wait again."
)


def _dispatch(handlers: Mapping[str, ActionHandler], action: Any, args: JsonObject) -> JsonRpcResponse | None:
    """Run the handler registered for ``action``; None when the action is unknown or not a string."""
    handler = handlers.get(action) if isinstance(action, str) else None
    return handler(args) if handler is not None else None


def _compact(params: JsonObject) -> JsonObject:
    return {key: value for key, value in params.items() if value is not None}


def _first_present(*values: Any) -> Any:
    for value in values:
        if value is not None:
            return value
    return None


def json_type_name(value: Any) -> str:
    """The JSON name of a value for an error text; an empty text gets its own name."""
    if value is None:
        return "null"
    if value == "":
        return "empty string"
    # bool stands before the numbers: in Python True is an int.
    names = {str: "string", bool: "boolean", int: "number", float: "number", list: "array", dict: "object"}
    return names.get(type(value), type(value).__name__)


def _alias(action_name: Any, aliases: Mapping[str, str]) -> Any:
    """The canonical action name; a value that is not text stays as it is and becomes an invalid action."""
    return aliases.get(action_name, action_name) if isinstance(action_name, str) else action_name


def _invalid_params(message: str) -> JsonRpcResponse:
    return {"error": {"code": -32602, "message": f"Invalid params: {message}"}}


def _number_error(args: JsonObject, *keys: str) -> JsonRpcResponse | None:
    """An error for the first of ``keys`` that is neither null nor a number, else None."""
    for key in keys:
        value = args.get(key)
        if value is not None and json_type_name(value) != "number":
            return _invalid_params(f"'{key}' must be a number, got {json_type_name(value)}.")
    return None


def _invalid_action(action_name: Any, valid_actions: Sequence[str]) -> JsonRpcResponse:
    valid = ", ".join(valid_actions)
    error_payload = {
        "code": -32602,
        "message": f"Invalid action: {action_name}. Valid actions: {valid}",
    }
    return {"error": error_payload}


def _result_object(response: JsonRpcResponse | None) -> JsonObject:
    if not response:
        return {}
    result_payload = response.get("result")
    return result_payload if isinstance(result_payload, dict) else {}


def _compile_failed_keys(state: JsonObject) -> JsonObject:
    """Extra answer keys while the code is broken; empty when it compiles, or when an older package does not say."""
    return {"compile_failed": True, "hint": COMPILE_FAILED_HINT} if state.get("compile_failed") is True else {}


def _error_object(response: JsonRpcResponse | None) -> JsonObject | None:
    if not response:
        return None
    return response.get("error")


def _error_data(error: Any) -> JsonObject:
    """The fields of an error (code, outcome, retryable); empty when it has none."""
    data = error.get("data") if isinstance(error, dict) else None
    return data if isinstance(data, dict) else {}


def agent_error(error: Any) -> Any:
    """The error without its C# stack trace, which only helps people who work on the package."""
    data = error.get("data") if isinstance(error, dict) else None
    if not isinstance(data, dict) or "stackTrace" not in data:
        return error
    cleaned = {key: value for key, value in error.items() if key != "data"}
    rest = {key: value for key, value in data.items() if key != "stackTrace"}
    if rest:
        cleaned["data"] = rest
    return cleaned


def _transform_params(args: JsonObject, instance_id: int | None = None) -> JsonObject:
    params: JsonObject = {"instance_id": instance_id if instance_id is not None else args.get("instance_id")}
    for key in ["position", "rotation", "scale", "eulerAngles", "localScale"]:
        params[key] = args.get(key)
    return _compact(params)


def _extract_created_instance_id(response: JsonRpcResponse) -> int | None:
    if "error" in response:
        return None
    result_payload = _result_object(response)
    data = result_payload.get("data", {})
    return data.get("instance_id") if isinstance(data, dict) else None


def _apply_created_transform(response: JsonRpcResponse, args: JsonObject) -> JsonRpcResponse:
    instance_id = _extract_created_instance_id(response)
    if instance_id is None:
        return response
    params = _transform_params(args, instance_id)
    if len(params) <= 1:
        return response
    transform_response = _transport.call_unity("set_transform", params)
    if transform_response and "error" in transform_response:
        if _error_data(transform_response["error"]).get("code") == "timeout":
            return _created_without_transform(instance_id)
        return transform_response
    return response


def _created_without_transform(instance_id: int) -> JsonRpcResponse:
    """The timeout of the second call alone would make the agent create the object again."""
    message = (
        f"The object was created (instance_id {instance_id}), but Unity was too busy to set its position, rotation or "
        'scale. Do not create it again. Wait with unity_wait(condition="editor_idle"), then call '
        f'unity_hierarchy_manager(action="set_transform", instance_id={instance_id}) with the same values.'
    )
    data = {"code": "timeout", "outcome": "partial", "retryable": False, "instance_id": instance_id}
    return {"error": {"code": -32000, "message": message, "data": data}}
