"""Manager routing (scene, hierarchy, component, search, asset) for NexusUnity."""

from __future__ import annotations

from . import _transport
from .routes_base import (
    ActionHandler,
    JsonObject,
    JsonRpcResponse,
    _alias,
    _apply_created_transform,
    _compact,
    _dispatch,
    _error_object,
    _invalid_action,
    _result_object,
    _transform_params,
)


def _route_scene_manager(args: JsonObject) -> JsonRpcResponse:
    aliases = {"create_scene": "create", "open_scene": "open", "save_scene": "save", "list_scenes": "list"}
    action = _alias(args.get("action"), aliases)
    if action == "create":
        return _transport.call_unity(
            "create_scene",
            _compact(
                {"name": args.get("name"), "path": args.get("path"), "open_if_exists": args.get("open_if_exists")}
            ),
        )
    if action == "open":
        return _transport.call_unity("open_scene", {"path": args.get("path")})
    if action == "save":
        return _transport.call_unity("save_scene", {"path": args.get("path")})
    if action == "list":
        return _transport.call_unity("list_scenes")
    return _invalid_action(
        args.get("action"),
        ["create", "create_scene", "open", "open_scene", "save", "save_scene", "list", "list_scenes"],
    )


def _dispatch_hierarchy_create(action: str | None, args: JsonObject) -> JsonRpcResponse | None:
    if action == "create_empty":
        response = _transport.call_unity(
            "create_game_object", _compact({"name": args.get("name"), "parent_id": args.get("parent_id")})
        )
        return _apply_created_transform(response, args)
    if action == "create_primitive":
        return _transport.call_unity(
            "create_primitive",
            _compact(
                {
                    "primitive_type": args.get("primitive_type"),
                    "name": args.get("name"),
                    "parent_id": args.get("parent_id"),
                    "position": args.get("position"),
                    "rotation": args.get("rotation"),
                    "scale": args.get("scale"),
                    "material_path": args.get("material_path"),
                }
            ),
        )
    if action == "create_hierarchy":
        return _transport.call_unity(
            "create_hierarchy", _compact({"tree": args.get("tree"), "parent_id": args.get("parent_id")})
        )
    return None


def _instance_call(method: str, *keys: str) -> ActionHandler:
    """Handler that sends ``instance_id`` plus the named argument keys, unchanged."""
    return lambda args: _transport.call_unity(
        method, {"instance_id": args.get("instance_id"), **{key: args.get(key) for key in keys}}
    )


def _unexpected_answer(method: str) -> JsonRpcResponse:
    return {"error": {"code": -32000, "message": f"Unexpected answer from {method}. Nothing was changed."}}


def _read_result(method: str, params: JsonObject) -> tuple[JsonObject, JsonRpcResponse | None]:
    """Call a read method; returns its result object, or the error response to pass on."""
    response = _transport.call_unity(method, params)
    if not isinstance(response, dict):
        return {}, _unexpected_answer(method)
    if _error_object(response) is not None:
        return {}, response
    result = response.get("result")
    return (result, None) if isinstance(result, dict) else ({}, _unexpected_answer(method))


def _route_get(args: JsonObject) -> JsonRpcResponse:
    """One GameObject plus its direct children; never half an answer with Success."""
    params = {"instance_id": args.get("instance_id")}
    found, failure = _read_result("get_game_object", params)
    if failure is not None:
        return failure
    data = found.get("data")
    if not isinstance(data, dict):
        return _unexpected_answer("get_game_object")
    listed, failure = _read_result("get_children", params)
    if failure is not None:
        return failure
    children = listed.get("children")
    if not isinstance(children, list):
        return _unexpected_answer("get_children")
    return {"result": {"status": "Success", "data": {**data, "children": children}}}


_HIERARCHY_MODIFY_ACTIONS: dict[str, ActionHandler] = {
    "set_name": lambda args: _transport.call_unity(
        "set_property",
        {
            "instance_id": args.get("instance_id"),
            "property_name": "m_Name",
            "value": args.get("name") or args.get("new_name"),
        },
    ),
    "set_transform": lambda args: _transport.call_unity("set_transform", _transform_params(args)),
    "destroy": _instance_call("destroy_game_object"),
    "duplicate": _instance_call("duplicate_object"),
    "set_active": _instance_call("set_active", "active"),
    "set_parent": _instance_call("set_parent", "parent_id"),
    "set_sibling_index": _instance_call("set_sibling_index", "index"),
}


_HIERARCHY_ALIASES = {
    "create": "create_empty",
    "create_gameobject": "create_empty",
    "create_game_object": "create_empty",
    "rename": "set_name",
    "transform": "set_transform",
}


def _route_hierarchy_manager(args: JsonObject) -> JsonRpcResponse:
    action = _alias(args.get("action"), _HIERARCHY_ALIASES)
    if action == "get":
        return _route_get(args)
    created = _dispatch_hierarchy_create(action, args)
    if created is not None:
        return created
    modified = _dispatch(_HIERARCHY_MODIFY_ACTIONS, action, args)
    if modified is not None:
        return modified
    return _invalid_action(
        args.get("action"),
        [
            "create_empty",
            "create",
            "create_gameobject",
            "create_game_object",
            "create_primitive",
            "create_hierarchy",
            "get",
            "destroy",
            "duplicate",
            "rename",
            "set_name",
            "set_transform",
            "set_active",
            "set_parent",
            "set_sibling_index",
            "batch",
        ],
    )


def _read_fields(args: JsonObject) -> JsonRpcResponse:
    """Named fields under ``values``: a flat ``content`` key would pass for a finished MCP answer."""
    fields = args.get("fields")
    if not isinstance(fields, list) or not fields or not all(isinstance(name, str) and name for name in fields):
        message = (
            'read_fields needs fields: a list with at least one field name, for example ["m_Text"]. Nothing was read.'
        )
        return {"error": {"code": -32602, "message": message}}
    params = {
        "instance_id": args.get("instance_id"),
        "component_name": args.get("component_name"),
        "fields": fields,
    }
    values, failure = _read_result("component_values", params)
    if failure is not None:
        return failure
    result: JsonObject = {"status": "Success", "values": values}
    unreadable = [name for name in dict.fromkeys(fields) if name not in values]
    if unreadable:
        result["unreadable_fields"] = unreadable
    return {"result": result}


def _set_property(args: JsonObject) -> JsonRpcResponse:
    """One field: of the named component through update_component, or of the object itself."""
    name = args.get("property_name")
    if not isinstance(name, str) or not name:
        return {"error": {"code": -32602, "message": "set_property needs property_name. Nothing was changed."}}
    if "value" not in args:
        message = "set_property needs value. Send null to clear a reference. Nothing was changed."
        return {"error": {"code": -32602, "message": message}}
    target: JsonObject = {"instance_id": args.get("instance_id")}
    component_name = args.get("component_name")
    if component_name is None or component_name == "":
        return _transport.call_unity("set_property", {**target, "property_name": name, "value": args["value"]})
    return _transport.call_unity(
        "update_component", {**target, "component_name": component_name, "properties": {name: args["value"]}}
    )


_COMPONENT_ACTIONS: dict[str, ActionHandler] = {
    "add": _instance_call("add_component", "component_name"),
    "remove": _instance_call("remove_component", "component_name"),
    "inspect": _instance_call("inspect_component", "component_name"),
    "read_fields": _read_fields,
    "get_schema": _instance_call("get_component_schema", "component_name"),
    "update_properties": _instance_call("update_component", "component_name", "properties"),
    "set_property": _set_property,
    "set_enabled": _instance_call("set_enabled", "component_name", "enabled"),
}


def _route_component_manager(args: JsonObject) -> JsonRpcResponse:
    action = args.get("action")
    result = _dispatch(_COMPONENT_ACTIONS, action, args)
    if result is not None:
        return result
    return _invalid_action(action, list(_COMPONENT_ACTIONS))


_IMPACT_KEYS = (
    "change",
    "kind",
    "type",
    "name",
    "new_name",
    "paths",
    "changed_scripts",
    "max_results",
    "level",
    "results",
)


def _asset_impact(op: str, args: JsonObject) -> JsonRpcResponse:
    """Call the read-only nexus.asset_impact command; a nested symbol {kind, type, name} is flattened."""
    symbol = args.get("symbol")
    merged = {**symbol, **args} if isinstance(symbol, dict) else args
    return _transport.call_unity(
        "nexus.asset_impact", {"op": op, **_compact({key: merged.get(key) for key in _IMPACT_KEYS})}
    )


def _route_lint_project(args: JsonObject) -> JsonRpcResponse:
    if args.get("scope") == "assets":
        return _asset_impact("validate_asset_integrity", args)
    return _transport.call_unity("lint_project", args)


def _search_references(args: JsonObject) -> JsonRpcResponse:
    if args.get("symbol") or args.get("type"):
        return _asset_impact("find_references", args)
    return _transport.call_unity(
        "find_references", {"target_id": args.get("target_id"), "target_guid": args.get("target_guid")}
    )


_SEARCH_STRATEGIES: dict[str, ActionHandler] = {
    "regex": lambda args: _transport.call_unity(
        "find_objects", {"name": args.get("query"), "tag": args.get("tag"), "type": args.get("type")}
    ),
    "path": lambda args: _transport.call_unity("find_by_path", {"path": args.get("query")}),
    "semantic": lambda args: _transport.call_unity("semantic_find", {"query": args.get("query")}),
    "references": _search_references,
    "impact": lambda args: _asset_impact("analyze_change_impact", args),
}


def _route_search_manager(args: JsonObject) -> JsonRpcResponse:
    strategy = args.get("strategy")
    handler = _SEARCH_STRATEGIES.get(strategy) if isinstance(strategy, str) else None
    if handler is not None:
        return handler(args)
    return {
        "error": {
            "code": -32602,
            "message": f"Invalid strategy: {strategy}. Valid strategies: {', '.join(_SEARCH_STRATEGIES)}",
        }
    }


def _path_call(method: str) -> ActionHandler:
    return lambda args: _transport.call_unity(method, {"path": args.get("path")})


def _read_asset(args: JsonObject) -> JsonRpcResponse:
    """Read a data asset. A top-level ``content`` would pass for a finished MCP answer, so it moves aside."""
    response = _transport.call_unity("read_scriptable_object", {"path": args.get("path")})
    result = response.get("result") if isinstance(response, dict) else None
    if not isinstance(result, dict) or "content" not in result:
        return response
    fields = dict(result)
    moved = {**fields.pop("fields_with_reserved_names", {}), "content": fields.pop("content")}
    return {**response, "result": {**fields, "fields_with_reserved_names": moved}}


_ONE_OVERRIDE_KEYS = ("component_name", "property_path", "property_name")


def _unknown_argument(args: JsonObject, *known: str) -> JsonRpcResponse | None:
    """An error when ``args`` has a key that the action would ignore; ``property_name`` is accepted, not advertised."""
    unknown = [key for key, value in args.items() if value is not None and key not in ("action", *known)]
    if not unknown:
        return None
    names = ", ".join(f"'{key}'" for key in unknown)
    takes = ", ".join(key for key in known if key != "property_name")
    message = f"Action '{args.get('action')}' does not take {names}. It takes: {takes}. Nothing was changed."
    return {"error": {"code": -32602, "message": message}}


def _apply_overrides(args: JsonObject) -> JsonRpcResponse:
    """Apply always writes everything, so an argument that seems to name one override is refused."""
    refused = _unknown_argument(args, "instance_id")
    return refused if refused is not None else _instance_call("apply_prefab_overrides")(args)


def _revert_overrides(args: JsonObject) -> JsonRpcResponse:
    """Revert one override, or the whole instance; an older package only knows the second, so it is asked first."""
    refused = _unknown_argument(args, "instance_id", *_ONE_OVERRIDE_KEYS)
    if refused is not None:
        return refused
    target: JsonObject = {"instance_id": args.get("instance_id")}
    # A null stays in the call: without the key the package would revert everything.
    one = {key: args[key] for key in _ONE_OVERRIDE_KEYS if key in args}
    if one:
        state = _transport.call_unity("get_prefab_overrides", target)
        if _error_object(state) is not None:
            return state
        if "default_overrides" not in _result_object(state):
            message = (
                "This Unity package cannot revert a single override; it would revert the whole prefab instance. "
                "Update the package, or call revert_overrides without property_path to revert everything. "
                "Nothing was changed."
            )
            return {"error": {"code": -32000, "message": message}}
    return _transport.call_unity("revert_prefab_overrides", {**target, **one})


_ASSET_ACTIONS: dict[str, ActionHandler] = {
    "search": lambda args: _transport.call_unity("list_assets", {"filter": args.get("filter")}),
    "explore": _path_call("explore_asset"),
    "read": _read_asset,
    "update": lambda args: _transport.call_unity(
        "update_scriptable_object", {"path": args.get("path"), "properties": args.get("properties")}
    ),
    "create_material": lambda args: _transport.call_unity(
        "create_material",
        _compact(
            {
                "name": args.get("name"),
                "shader": args.get("shader"),
                "path": args.get("path"),
                "base_color": args.get("base_color") or args.get("color"),
                "emission_color": args.get("emission_color") or args.get("emission"),
            }
        ),
    ),
    "import": _path_call("import_asset"),
    "refresh": lambda _args: _transport.call_unity("refresh_asset_database"),
    "instantiate_prefab": _path_call("instantiate_prefab"),
    "create_prefab": _instance_call("create_prefab", "path"),
    "apply_overrides": _apply_overrides,
    "list_overrides": _instance_call("get_prefab_overrides"),
    "revert_overrides": _revert_overrides,
}


def _route_asset_manager(args: JsonObject) -> JsonRpcResponse:
    action = args.get("action")
    result = _dispatch(_ASSET_ACTIONS, action, args)
    if result is not None:
        return result
    return _invalid_action(action, list(_ASSET_ACTIONS))
