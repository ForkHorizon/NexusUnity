"""Component, search, and asset manager tool schemas for NexusUnity."""

from __future__ import annotations

from typing import Any

JsonObject = dict[str, Any]

COMPONENT_MANAGER_TOOL: JsonObject = {
    "name": "unity_component_manager",
    "description": "Unified component and property management",
    "inputSchema": {
        "type": "object",
        "oneOf": [
            {
                "description": "Add a component to a GameObject",
                "properties": {
                    "action": {"const": "add"},
                    "instance_id": {"type": "integer"},
                    "component_name": {"type": "string"},
                },
                "required": ["action", "instance_id", "component_name"],
            },
            {
                "description": "Remove a component from a GameObject",
                "properties": {
                    "action": {"const": "remove"},
                    "instance_id": {"type": "integer"},
                    "component_name": {"type": "string"},
                },
                "required": ["action", "instance_id", "component_name"],
            },
            {
                "description": "Inspect all serialized fields of a component",
                "properties": {
                    "action": {"const": "inspect"},
                    "instance_id": {"type": "integer"},
                    "component_name": {"type": "string"},
                },
                "required": ["action", "instance_id", "component_name"],
            },
            {
                "description": (
                    'Read only the named fields, e.g. ["text","rectTransform.sizeDelta"]; private and computed '
                    "members work. include_children: one row per component of this type in the whole subtree"
                ),
                "properties": {
                    "action": {"const": "read_fields"},
                    "instance_id": {"type": "integer"},
                    "component_name": {"type": "string"},
                    "fields": {"type": "array", "items": {"type": "string"}},
                    "include_children": {"type": "boolean"},
                    "max_results": {"type": "integer"},
                },
                "required": ["action", "instance_id", "component_name", "fields"],
            },
            {
                "description": "Get the serialized-field schema for a component type",
                "properties": {
                    "action": {"const": "get_schema"},
                    "instance_id": {"type": "integer"},
                    "component_name": {"type": "string"},
                },
                "required": ["action", "instance_id", "component_name"],
            },
            {
                "description": "Batch-update multiple properties on a component",
                "properties": {
                    "action": {"const": "update_properties"},
                    "instance_id": {"type": "integer"},
                    "component_name": {"type": "string"},
                    "properties": {"type": "object"},
                },
                "required": ["action", "instance_id", "component_name", "properties"],
            },
            {
                "description": (
                    "Set one serialized property of a component (with component_name) or of the object itself, "
                    "such as m_Layer (without)"
                ),
                "properties": {
                    "action": {"const": "set_property"},
                    "instance_id": {"type": "integer"},
                    "component_name": {"type": "string"},
                    "property_name": {"type": "string"},
                    "value": {"description": "Any JSON value"},
                },
                "required": ["action", "instance_id", "property_name", "value"],
            },
            {
                "description": "Enable or disable a component",
                "properties": {
                    "action": {"const": "set_enabled"},
                    "instance_id": {"type": "integer"},
                    "component_name": {"type": "string"},
                    "enabled": {"type": "boolean"},
                },
                "required": ["action", "instance_id", "component_name", "enabled"],
            },
        ],
    },
}

SEARCH_MANAGER_TOOL: JsonObject = {
    "name": "unity_search_manager",
    "description": "Unified discovery and reference search",
    "inputSchema": {
        "type": "object",
        "oneOf": [
            {
                "description": (
                    "Find objects: query is a case-insensitive regex on the object name, type a component type name "
                    "(Light), tag a tag. At most 50 rows; total counts all"
                ),
                "properties": {
                    "strategy": {"const": "regex"},
                    "query": {"type": "string"},
                    "tag": {"type": "string"},
                    "type": {"type": "string"},
                },
                "required": ["strategy"],
            },
            {
                "description": "Find one object by its scene path (Canvas/Shop/Buy), active or not",
                "properties": {"strategy": {"const": "path"}, "query": {"type": "string"}},
                "required": ["strategy", "query"],
            },
            {
                "description": "Find objects using a natural-language semantic query",
                "properties": {"strategy": {"const": "semantic"}, "query": {"type": "string"}},
                "required": ["strategy", "query"],
            },
            {
                "description": (
                    "Find all objects that reference a specific asset or component. With symbol (or type/name), "
                    "statically list every prefab, variant, scene and ScriptableObject using a C# type, field "
                    "(with each stored value vs the C# default) or UnityEvent method, loaded or not"
                ),
                "properties": {
                    "strategy": {"const": "references"},
                    "target_id": {"type": "integer"},
                    "target_guid": {"type": "string"},
                    "symbol": {
                        "type": "object",
                        "properties": {
                            "kind": {"type": "string", "enum": ["type", "field", "method"]},
                            "type": {"type": "string"},
                            "name": {"type": "string"},
                        },
                    },
                    "kind": {"type": "string", "enum": ["type", "field", "method"]},
                    "type": {"type": "string"},
                    "name": {"type": "string"},
                    "paths": {"type": "string"},
                    "max_results": {"type": "integer"},
                    "level": {"type": "string", "enum": ["static", "editor", "auto"]},
                    "results": {"type": "string", "enum": ["auto", "summary", "full"]},
                },
                "required": ["strategy"],
            },
            {
                "description": (
                    "Before changing C# code: what breaks in prefabs, scenes and assets if a field is renamed or "
                    "retyped, a method renamed, a script deleted or a type moved (severity, confidence, fix hint)"
                ),
                "properties": {
                    "strategy": {"const": "impact"},
                    "change": {
                        "type": "string",
                        "enum": ["rename_field", "change_field_type", "rename_method", "delete_script", "move_type"],
                    },
                    "type": {"type": "string"},
                    "name": {"type": "string"},
                    "new_name": {"type": "string"},
                    "paths": {"type": "string"},
                    "max_results": {"type": "integer"},
                    "level": {"type": "string", "enum": ["static", "editor", "auto"]},
                    "results": {"type": "string", "enum": ["auto", "summary", "full"]},
                },
                "required": ["strategy", "change", "type"],
            },
        ],
    },
}

ASSET_MANAGER_TOOL: JsonObject = {
    "name": "unity_asset_manager",
    "description": "Unified asset and prefab pipeline management",
    "inputSchema": {
        "type": "object",
        "oneOf": [
            {
                "description": "Search for assets by filter string",
                "properties": {"action": {"const": "search"}, "filter": {"type": "string"}},
                "required": ["action"],
            },
            {
                "description": (
                    "Explore metadata and sub-assets at a given asset path. The id of a GameObject inside a prefab "
                    "works with unity_component_manager update_properties"
                ),
                "properties": {"action": {"const": "explore"}, "path": {"type": "string"}},
                "required": ["action", "path"],
            },
            {
                "description": "Read all fields of a ScriptableObject asset",
                "properties": {"action": {"const": "read"}, "path": {"type": "string"}},
                "required": ["action", "path"],
            },
            {
                "description": (
                    "Set fields of a ScriptableObject asset and save it. A name can be a path: "
                    "levels.Array.data[1].stones"
                ),
                "properties": {
                    "action": {"const": "update"},
                    "path": {"type": "string"},
                    "properties": {"type": "object"},
                },
                "required": ["action", "path", "properties"],
            },
            {
                "description": "Create a new material asset",
                "properties": {
                    "action": {"const": "create_material"},
                    "name": {"type": "string"},
                    "shader": {"type": "string"},
                    "path": {"type": "string"},
                    "base_color": {"type": "string"},
                    "color": {"type": "string"},
                    "emission_color": {"type": "string"},
                    "emission": {"type": "string"},
                },
                "required": ["action", "name"],
            },
            {
                "description": "Import an asset from disk into the Unity project",
                "properties": {"action": {"const": "import"}, "path": {"type": "string"}},
                "required": ["action", "path"],
            },
            {
                "description": "Refresh the AssetDatabase to pick up filesystem changes",
                "properties": {"action": {"const": "refresh"}},
                "required": ["action"],
            },
            {
                "description": "Instantiate a prefab from its asset path into the active scene",
                "properties": {"action": {"const": "instantiate_prefab"}, "path": {"type": "string"}},
                "required": ["action", "path"],
            },
            {
                "description": "Create a new prefab asset from an existing scene GameObject",
                "properties": {
                    "action": {"const": "create_prefab"},
                    "instance_id": {"type": "integer"},
                    "path": {"type": "string"},
                },
                "required": ["action", "instance_id", "path"],
            },
            {
                "description": "Apply all prefab instance overrides back to the prefab asset",
                "properties": {"action": {"const": "apply_overrides"}, "instance_id": {"type": "integer"}},
                "required": ["action", "instance_id"],
            },
            {
                "description": "List the overrides of a prefab instance",
                "properties": {"action": {"const": "list_overrides"}, "instance_id": {"type": "integer"}},
                "required": ["action", "instance_id"],
            },
            {
                "description": "Revert one override (property_path from list_overrides), or all of them without property_path",
                "properties": {
                    "action": {"const": "revert_overrides"},
                    "instance_id": {"type": "integer"},
                    "component_name": {"type": "string"},
                    "property_path": {"type": "string"},
                },
                "required": ["action", "instance_id"],
            },
        ],
    },
}
