# Nexus Unity API Reference

Version: `1.8.0`

Nexus Unity exposes two supported public API surfaces:

- Raw HTTP JSON-RPC: 117 base Unity Editor methods plus 4 canonical Nexus commands, for 121 visible `list_tools` names. The 4 `nexus_*` transport aliases remain dispatchable but hidden from the visible schema.
- MCP bridge: 14 consolidated `unity_` tools defined in `Editor/nexus_bridge/schemas.py`. `tools/list` advertises flat object schemas (`MCP_TOOLS`) without top-level `oneOf`, because Claude's tool API rejects top-level combinators; the action key is a required `enum`, and each action's required parameters are listed in its description.

## Raw HTTP JSON-RPC

Raw requests use unprefixed method names:

```bash
curl -s http://127.0.0.1:8081/ \
  -H 'Content-Type: application/json' \
  -H "X-Nexus-Unity-Token: $NEXUS_UNITY_AUTH_TOKEN" \
  -d '{"jsonrpc":"2.0","method":"get_server_status","params":{},"id":1}'
```

Call `list_tools` at runtime for full JSON schemas. Generated MCP configs set `NEXUS_UNITY_AUTH_TOKEN` for the Python bridge. The token persists across Unity restarts, and when it is missing or rejected the bridge rereads the project's `Library/NexusUnityAuthToken.txt`. MCP bridge aliases use the `unity_` prefix for the same raw method when directly routed.

A call that needs Unity's main thread waits up to 40 seconds for it. A client that gives up earlier can send its remaining time in the header `X-Nexus-Timeout-Ms`; the server then answers about 2 seconds before that. A timeout is a JSON-RPC error with `error.data`: `code` is `timeout`, `outcome` is `not_applied` (the call never started and will not run later; `retryable` is `true`) or `unknown` (it is still running; `retryable` is `false`, read the target back first). `outcome` `partial` from `unity_hierarchy_manager` means that the object with `instance_id` exists and only its transform is missing. Other JSON-RPC errors do not carry these fields.

Schema compatibility notes:

- `unity_write_and_compile` is the supported code-edit macro. Older references to `unity_apply_code_change` are stale and should be replaced.
- `update_component` accepts the preferred `properties` object and the legacy `json_data` string form.
- `update_component` and `update_scriptable_object` count a property in `updated_count` only when its value is stored completely. Every other property is in `errors` as `{field, error}` and keeps its old value; the text says what the field needs. An object reference takes an `instance_id` (number or text), an asset path, a GUID, `{path, name}`, `{guid, name}`, `{guid, file_id}`, `{instance_id}`, or `null` to clear it. A path, a GUID or the id of a GameObject assigns the sub-asset or component that fits the field; if several fit, the error lists them. The main object of a file is taken first only if no `name` is sent; `type` (the C# name, as in a read) picks between several objects with the same name. A read returns `{instance_id, name, type}` and for assets `path`; that object can be written back. An `instance_id` of `null` or `0` clears the reference, whatever else is sent. If an `instance_id` comes with a `guid` or the `path` of an asset, its object must be in that file and have the sent `name` and `type`; otherwise, for example after a restart of the Editor, the object is looked up in the file by `name` and `type` instead. An object of a scene can be sent as `find_by_path` returned it: next to the path of an object in a scene, the `instance_id` alone counts. `create_hierarchy` lists such values in `errors` as `{object, component, field, error}` and answers `Partial`.
- A text that looks like a date is not changed: `2026-12-24T15:02:11Z` stays this text in names, values, searches and ids. Only an `invoke_method` parameter of a C# date type reads it as a date.
- `create_scene` accepts optional `path` and `open_if_exists`, so agents can create or reopen a deterministic scene asset in one call.
- `create_primitive` accepts optional `name`, `parent_id`, `position`, `rotation`, `scale`, and `material_path` for visible non-origin object creation.
- Vector3 fields accept either `{ "x": 0, "y": 1, "z": 0 }` or `[0, 1, 0]`.
- `set_transform` accepts `position`, `rotation` / `eulerAngles`, and `scale` / `localScale`.
- `get_game_object` returns `transform.position`, `transform.rotation`, `transform.scale`, and compact `components` data for cheap read-back verification.
- Fast-path health calls (`get_server_status`, `attach_existing_session`, `wait_for_asset_import_idle`, and `wait_for_editor_idle`) read a published readiness snapshot because they may run on the listener thread. `get_server_status.readiness` and `is_editor_idle` share `ready`, `reason`, `reconnect`, and `epoch.compile` / `epoch.reload`. They also have `compile_failed`: the last compile failed and Unity runs the old code. It comes from Unity's own flag, not from the logs, and it does not make `ready` false. `wait_for_editor_idle` keeps `status` (`Ready`, `Timeout`, `Reloading`) and adds those fields. `Reloading` means the HTTP call stopped because a domain reload is armed; poll again after reconnect. `unity_wait` with `condition: compilation` re-polls `is_editor_idle` and does not call `refresh_asset_database` on its own.
- After script writes and after `refresh_asset_database`, readiness stays not-ready (`reason: script_write`, then `compiling` or `domain_reload`) until a compile that started after that write reloads and `epoch.reload` advances. A second write during an in-flight compile does not become ready on the older reload. A failed compile settles once the editor is quiet, with `epoch.compile` advanced and `epoch.reload` unchanged, and `compile_failed` is true; the failure flag is read on the following editor tick because it is stale inside `compilationFinished`. A refresh that compiles nothing returns `reason: already_ready`. The refresh runs on the next editor update, also while another app is in front, and never brings Unity to the front. `wait_for_ready` uses the same predicate and still returns a bare boolean.
- During Play Mode transitions, readiness probes remain busy until Unity finishes entering or exiting Play Mode.
- `toggle_play_mode` only requests the change; Unity makes it after the call. It returns `status` (`Entering`, `Exiting` or `AlreadyInState`), `requested`, `is_playing` (the state at the moment of the call), `transition`, and a `note` while `transition` is true. With compile errors it refuses to start Play. Without `value`, or with `null`, `toggle_play_mode` and `pause_play_mode` toggle.
- `create_material` accepts optional `path`, `base_color` / `color`, and `emission_color` so callers can create visible materials in a chosen folder.
- `write_file` and `write_files_batch` create missing parent directories after path validation.
- `invoke_method.arguments` is an optional JSON array of positional arguments.
- `click_object_in_game` accepts either `instance_id` or hierarchy `path`.
- `simulate_mouse`, `simulate_touch` and `click_object_in_game` answer `Submitted`: the event is queued in the Input System only. Games that read the old `UnityEngine.Input`, and UI driven by `StandaloneInputModule`, do not see it, and the effect is not checked. An unknown `action` answers `Failed` and queues nothing.

### Raw Tool Catalog

- `scene_delta` / `unity_scene_delta`
- `symbol_index` / `unity_symbol_index`
- `invoke_method` / `unity_invoke_method`
- `get_selected_object_full_context` / `unity_get_selected_object_full_context`
- `show_unresolved_missing_references` / `unity_show_unresolved_missing_references`
- `get_editor_timeline` / `unity_get_editor_timeline`
- `dump_scene_graph` / `unity_dump_scene_graph`
- `compact_scene_snapshot` / `unity_compact_scene_snapshot`
- `get_scene_dependencies` / `unity_get_scene_dependencies`
- `get_server_status` / `unity_get_server_status`
- `attach_existing_session` / `unity_attach_existing_session`
- `ping_main_thread` / `unity_ping_main_thread`
- `get_tool_usage_stats` / `unity_get_tool_usage_stats`
- `reset_tool_usage_stats` / `unity_reset_tool_usage_stats`
- `shutdown_server` / `unity_shutdown_server`
- `batch_execute` / `unity_batch_execute`
- `simulate_mouse` / `unity_simulate_mouse`
- `simulate_touch` / `unity_simulate_touch`
- `click_object_in_game` / `unity_click_object_in_game`
- `wait_for_asset_import_idle` / `unity_wait_for_asset_import_idle`
- `wait_for_editor_idle` / `unity_wait_for_editor_idle`
- `read_scriptable_object` / `unity_read_scriptable_object`
- `update_scriptable_object` / `unity_update_scriptable_object`
- `patch_scriptable_object` / `unity_patch_scriptable_object`
- `create_scriptable_object_asset` / `unity_create_scriptable_object_asset`
- `duplicate_scriptable_object_asset` / `unity_duplicate_scriptable_object_asset`
- `list_fields_for_type` / `unity_list_fields_for_type`
- `diff_scriptable_objects` / `unity_diff_scriptable_objects`
- `diff_scriptable_object_against_defaults` / `unity_diff_scriptable_object_against_defaults`
- `get_player_pref` / `unity_get_player_pref`
- `set_player_pref` / `unity_set_player_pref`
- `delete_player_pref` / `unity_delete_player_pref`
- `list_player_prefs` / `unity_list_player_prefs`
- `capture_inspector_screenshot` / `unity_capture_inspector_screenshot`
- `capture_game_view_screenshot` / `unity_capture_game_view_screenshot`
- `nexus.project_map` / `unity_nexus.project_map`
- `nexus.group_compile_errors` / `unity_nexus.group_compile_errors`
- `nexus.capture_game_view` / `unity_nexus.capture_game_view`
- `nexus.asset_impact` / `unity_nexus.asset_impact`
- `generate_mermaid_diagram` / `unity_generate_mermaid_diagram`
- `semantic_find` / `unity_semantic_find`
- `enforce_forced_defaults` / `unity_enforce_forced_defaults`
- `inspect_object` / `unity_inspect_object`
- `lint_project` / `unity_lint_project`
- `create_scene` / `unity_create_scene`
- `open_scene` / `unity_open_scene`
- `save_scene` / `unity_save_scene`
- `list_scenes` / `unity_list_scenes`
- `create_game_object` / `unity_create_game_object`
- `create_primitive` / `unity_create_primitive`
- `destroy_game_object` / `unity_destroy_game_object`
- `duplicate_object` / `unity_duplicate_object`
- `set_active` / `unity_set_active`
- `set_parent` / `unity_set_parent`
- `set_sibling_index` / `unity_set_sibling_index`
- `create_hierarchy` / `unity_create_hierarchy`
- `add_component` / `unity_add_component`
- `remove_component` / `unity_remove_component`
- `inspect_component` / `unity_inspect_component`
- `component_values` / `unity_component_values`
- `get_component_schema` / `unity_get_component_schema`
- `update_component` / `unity_update_component`
- `set_transform` / `unity_set_transform`
- `set_property` / `unity_set_property`
- `set_enabled` / `unity_set_enabled`
- `list_assets` / `unity_list_assets`
- `explore_asset` / `unity_explore_asset`
- `create_material` / `unity_create_material`
- `refresh_asset_database` / `unity_refresh_asset_database`
- `import_asset` / `unity_import_asset`
- `instantiate_prefab` / `unity_instantiate_prefab`
- `create_prefab` / `unity_create_prefab`
- `apply_prefab_overrides` / `unity_apply_prefab_overrides`
- `revert_prefab_overrides` / `unity_revert_prefab_overrides`
- `get_prefab_overrides` / `unity_get_prefab_overrides`
- `edit_prefab_asset` / `unity_edit_prefab_asset`
- `move_asset` / `unity_move_asset`
- `delete_asset` / `unity_delete_asset`
- `copy_asset` / `unity_copy_asset`
- `get_dependencies` / `unity_get_dependencies`
- `create_folder` / `unity_create_folder`
- `read_file` / `unity_read_file`
- `write_file` / `unity_write_file`
- `write_files_batch` / `unity_write_files_batch`
- `undo` / `unity_undo`
- `redo` / `unity_redo`
- `toggle_play_mode` / `unity_toggle_play_mode`
- `pause_play_mode` / `unity_pause_play_mode`
- `step_frame` / `unity_step_frame`
- `execute_menu_item` / `unity_execute_menu_item`
- `focus_scene_view` / `unity_focus_scene_view`
- `open_prefab_stage` / `unity_open_prefab_stage`
- `close_prefab_stage` / `unity_close_prefab_stage`
- `read_logs` / `unity_read_logs`
- `read_logs_since_cursor` / `unity_read_logs_since_cursor`
- `clear_logs` / `unity_clear_logs`
- `attach_script` / `unity_attach_script`
- `wait_for_ready` / `unity_wait_for_ready`
- `run_tests` / `unity_run_tests`
- `get_test_results` / `unity_get_test_results`
- `get_game_object` / `unity_get_game_object`
- `get_active_game_object` / `unity_get_active_game_object`
- `get_root_game_objects` / `unity_get_root_game_objects`
- `get_object_path` / `unity_get_object_path`
- `find_objects` / `unity_find_objects`
- `find_by_path` / `unity_find_by_path`
- `find_references` / `unity_find_references`
- `get_tags_and_layers` / `unity_get_tags_and_layers`
- `ping_object` / `unity_ping_object`
- `get_children` / `unity_get_children`
- `get_editor_state` / `unity_get_editor_state`
- `get_project_info` / `unity_get_project_info`
- `set_selection` / `unity_set_selection`
- `ui_list_windows` / `unity_ui_list_windows`
- `ui_get_hierarchy` / `unity_ui_get_hierarchy`
- `ui_get_window_rect` / `unity_ui_get_window_rect`
- `ui_set_window_rect` / `unity_ui_set_window_rect`
- `ui_capture_window_snapshot` / `unity_ui_capture_window_snapshot`
- `ui_query_elements` / `unity_ui_query_elements`
- `ui_click` / `unity_ui_click`
- `ui_input_text` / `unity_ui_input_text`

`batch_execute` accepts at most 50 requests and rejects nested `batch_execute` calls. The answer has `results` (one entry per request) and `status` (`Success`, `Partial`), `applied`, `failed`, `skipped`, `failed_indexes`. A request failed if it threw, or if its answer says so (`Failed`, `Error`, `Partial`, `ok: false`, …). Optional `on_error`: `stop` or `continue`; then no request starts after 30 seconds, less if the batch had to wait, and `code` is `timeout` when this limit ended the batch. If too little time is left to start, `status` is `Failed` with `code: "busy"` and nothing ran. A client that sends `X-Nexus-Timeout-Ms` below about 17000 always gets `busy` with `on_error`: leave out one of the two. Without `on_error` every request runs. Asynchronous methods (`capture_game_view_screenshot`, `nexus.capture_game_view`) cannot run inside a batch and return an error asking you to call them directly.

### Screenshot results

`capture_game_view_screenshot` and `capture_inspector_screenshot` return `success`, `message`, and `duration_ms`, plus a `data` object containing `width`, `height`, `format`, and `image_base64`. The default Game View format remains `png`. Optional Game View parameters are `format` (`png` or `jpg`/`jpeg`), `quality` / `jpeg_quality` (1–100, JPEG only), `width`, `height`, `max_long_edge`, and `include_telemetry`. Output size is capped at 8192 pixels on the longest edge. The legacy top-level `status`, `format`, and successful `image_base64` fields remain available for existing raw clients; Inspector responses also retain `ui_layout`. `capture_game_view_screenshot` is deprecated: use the action `look`, or `nexus.capture_game_view`. If the Inspector cannot be read from the screen, `message` ends with the reason.

Canonical high-level commands `nexus.project_map`, `nexus.group_compile_errors`, `nexus.capture_game_view`, and `nexus.asset_impact` (and their `nexus_*` aliases) share one handler and description per command. Each returns the same envelope on Legacy HTTP and, when `com.unity.pipeline` is installed, from the optional Pipeline `[CliCommand]`. Those CLI parameters use the same name, description, order, and default as the canonical descriptor. `list_tools` still publishes type and description only.

```json
{"ok": true, "data": {}, "error": null, "meta": {"ms": 0, "mode": "legacy", "gen": 1, "request_id": null}}
```

`data` is the command payload. `nexus.capture_game_view` defaults to JPEG with a 768 px longest edge (`max_dimension` 1024 opts in; 0 keeps the source size). `view` is `game` or `scene`. A `target` name/path or `instance_id` crops Game View to that object, or frames the Scene View on it. `delivery:"file"` returns `file_path` and omits `base64`; the default returns `base64` only. `source` is `game_view` or `scene_view`. `is_playing` is the mode at the time of the picture. `may_be_stale: true` appears only if the picture may show an old state. `is_paused: true` appears only if the picture was taken in Play Mode while the Editor was paused. Aliases `nexus_look` and `nexus.look` call the same command and are not listed twice. `meta.gen` is the editor session generation (`sessionGeneration` on `get_server_status`), not `compile_epoch`. `meta.mode` is the effective runtime, `legacy` or `pipeline`. A string `request_id` argument is copied into `meta.request_id` and is not the JSON-RPC `id`. These reads are not cached.

### Asset impact (`nexus.asset_impact`)

Read-only static scan of Force Text `.prefab`, `.unity`, `.asset`, `.anim` and other text assets plus `.meta` guids and C# sources, including scenes and prefabs that are not loaded. It never imports, saves or reserializes. CLI: `unity command nexus asset_impact --op ... --type ... --name ...` (Pipeline 1.0.0+, read-only).

| Parameter | Meaning |
| --- | --- |
| `op` | `find_references` (default), `analyze_change_impact`, `validate_asset_integrity` |
| `change` | For `analyze_change_impact`: `rename_field`, `change_field_type`, `rename_method`, `delete_script`, `move_type` |
| `kind` | `type`, `field` or `method` (inferred when omitted) |
| `type` / `name` / `new_name` | C# type (full or simple name), member name, optional new name |
| `paths` | Comma-separated string or array of folders/files under `Assets/`, `Packages/` or `ProjectSettings/` (default `Assets`); symlinks are resolved and must stay in the project |
| `changed_scripts` | For `validate_asset_integrity`: only assets using these `.cs` files are checked |
| `max_results` | 1-5000 entries per list (default 500) |
| `results` | `auto` (default: every entry up to 50, otherwise `summary`), `summary` (first 10 entries per list plus `<list>_by_asset` with every asset's `count`, `lines`, `values`, `severity`; `unique_values[].at` keeps 3 locations; `summary` line cut at 300 chars; adds `hint`) or `full`. The applied shape is echoed as `results`. Also applied to `editor` |
| `level` | `static` (default, disk scan only), `editor` (also Layer B: load the assets in the Editor and report what Unity deserializes) or `auto` (Layer B only for assets the static scan left `unknown` or matched without `exact` confidence; no `editor` section when there are none) |

- `find_references` with `kind:"field"` returns `csharp_default`, `values` (one entry per stored component value, Prefab Variant / nested prefab / scene-instance `m_Modifications` override, and `AnimationClip` curve binding, each with `asset`, `file_id`, `object_path`, `source`, `value`, `differs_from_default`, `confidence`, `evidence.line`/`evidence.yaml`), `unique_values` and a one-line `summary` such as `default=100; overrides: Player.prefab/Player=250, Main.unity/Boss=1000`. `kind:"method"` returns UnityEvent `bindings`; `kind:"type"` returns `direct` usages and `via_prefab_instance`.
- `analyze_change_impact` and `validate_asset_integrity` return `findings` with `kind`, `severity` (`Error`, `Warning`, `Info`), `confidence` (`exact`, `strong`, `heuristic`), `consequence` and `recommended_check` (for example `[FormerlySerializedAs("maxHealth")]`), plus `counts`. `Error` is only ever reported with `exact` confidence. Integrity kinds: `missing_script`, `dangling_guid`, `broken_unityevent`.
- Every result lists `skipped` (binary assets, `UNSUPPORTED_SERIALIZATION`) and `unknown` (unparsable YAML), `complete`, `truncated_reason` (`max_files`, `max_bytes`, `max_ms`, `max_results`), `scanned` and `serialization_mode`. A project not in Force Text adds an `UNSUPPORTED_SERIALIZATION` warning and `complete: false`.
- Field values stored under a `[FormerlySerializedAs("old")]` name are reported for the new name with `serialized_as: "old"`. To check a rename after editing, query the new name. Use `level: "editor"` to see what Unity actually loads, and wait for the recompile to finish first (`editor.available` is `false` while compiling).
- `level: "editor"` / `"auto"` adds `editor` (read-only, main thread): `level`, `available` (`false` with `reason` such as `compiling`, `importing` or `not_main_thread`), `values` / `bindings` / `direct` / `findings` (by op and symbol kind), `unknown`, `complete` and `scanned` (`assets`, `objects`, `ms`). Field `values` carry `asset`, `object_path`, `class`, `source` (`component`, `prefab_modification` or `inherited` from a source prefab, via `SerializedProperty.prefabOverride`), `value` (written the way Force Text stores it: `0`/`1`, invariant numbers) and `property_type`; curve bindings have `source: "animation_curve"` and `property_exists`. `bindings` add `event`, `call_index`, `method`, `target_type`, `method_exists` and `source`. Editor integrity kinds: `missing_script`, `broken_unityevent`, `serialize_reference_missing_type`, `missing_animated_property`. Scenes are never opened: an unloaded `.unity` goes to `editor.unknown` with `scene_not_loaded_for_editor_validation`; an asset that fails to load gets `editor_load_failed`. Layer B does not check dangling guids (the static scan does).
- Raw `find_references` keeps its old target mode; passing `symbol: {kind, type, name}` (optional `scope`, `max_results`) runs this scan and returns its envelope.

`ok: false` is still a JSON-RPC `result`. `error` has `code`, `message`, `retryable`, and `hint`. Codes are `invalid_argument` (not retryable), `unavailable`, `busy`, `timeout` (a failed read, retryable), `capture_failed`, `partial` (compiler errors collected while the editor is compiling; `data` is kept and may be incomplete), `editor_not_ready`, and `internal` (not retryable). `capture_failed` is retryable, with one exception: `retryable: false` and the message `This Unity version hides the Game View texture, so Nexus cannot capture it.` mean that no argument helps. Read `ok` and `error`, not `data.success`. `data.success` only means the handler produced a payload. An unknown mutation outcome is `error.outcome: "unknown"` and is never retryable. Stack traces are omitted unless `NEXUS_DEBUG` is set. Legacy raw methods, including `capture_game_view_screenshot`, keep their current JSON. Transport failures such as parse errors and main-thread timeouts stay JSON-RPC errors.

`get_server_status` includes an additive `runtime` object: `requested` and `effective` are `legacy`, `pipeline`, or `auto`; `eligible` is true when Unity 6000, the Pipeline package, Nexus command registration, a session port file, and a healthy loopback probe all pass. The Project Settings **Runtime** mode defaults to `auto`, which prefers Pipeline on eligible installs and Legacy otherwise. Set the mode to `legacy` to force HTTP immediately. Explicit `pipeline` does not silently fall back to HTTP. HTTP remains supported and is not removed.

`runtime.legacy` publishes the sunset ledger: `deprecated` is false until maturity gates pass, `still_supported` is true, `sunset_status` is `announced`, and `removal` is `not_scheduled`. Removal requires Unity CLI 1.0 stable, non-experimental `com.unity.pipeline`, and one Nexus stable release after Pipeline-primary `auto`. `runtime.unity_cli` is informational (`detected`, `version`, `prerelease`, `stable_1_0_or_newer`); the Editor does not shell out to `unity --version`. `runtime.pipeline` includes `detected`, `version`, `experimental`, `supported`, plus health/session fields. `runtime.legacy_unavailable_reason` is `foreign_project` when another Unity project owns port 8081.

`list_tools` accepts optional `profile`: `core`, `visual`, `scene`, or `compat`. Canonical command ids are listed once; `nexus_*` aliases stay dispatchable without being advertised twice.

## MCP Bridge Tools

The MCP bridge is the recommended AI-client surface. It exposes 14 tools and two static read-only resources through `resources/list` and `resources/read`.

A tool result is one text block with compact JSON: no spaces after commas and colons, and letters outside ASCII as they are. Only a picture comes as an image block of its own. Parse it; do not search it for text with spaces. A failed call has `error.code`, `error.message` and, if the server gave more facts, `error.data`. The C# stack trace is left out; the raw HTTP answer has it in `error.data.stackTrace`, and so does the bridge in command line mode.

### `unity_scene_manager`
Actions: `create`, `open`, `save`, `list`. Aliases: `create_scene`, `open_scene`, `save_scene`, `list_scenes`.

`create` accepts optional `path` and `open_if_exists` for deterministic scene assets.

### `unity_hierarchy_manager`
Actions: `create_empty`, `create_primitive`, `create_hierarchy`, `get`, `destroy`, `duplicate`, `rename`, `set_name`, `set_transform`, `set_active`, `set_parent`, `set_sibling_index`, `batch`.

Aliases: `create`, `create_gameobject`, and `create_game_object` map to `create_empty`. `create_primitive` accepts `name`, `parent_id`, `position`, `rotation`, `scale`, and `material_path`; Vector3 fields accept either object or array form.

`get` reads one GameObject: `data` has `name`, `instance_id`, `transform` (position and rotation in world space, local scale), a short list of `components`, and `children` (the direct children with `name`, `instance_id` and `active`).

`batch` runs up to 50 calls in one request, in order. `operations` is a list of 1 to 50 objects; each has `tool` (with or without `unity_`) plus the arguments the tool takes in a single call. `on_error` is `stop` (default) or `continue`. Allowed are `hierarchy_manager` (except `batch`, `get`, and `create_empty` with a position, rotation or scale), `component_manager`, `invoke_method`, and `search_manager` with the strategy `path` or `regex`. All operations are checked before the first one runs; one that is not allowed refuses the whole batch, and nothing is changed. After a failure, earlier operations stay; there is no rollback. `results` has one row per operation that ran: `index`, `ok`, then `result` for a read, `instance_id` and other keys of the answer for a write, or `error` for a failure. A failed row with an `instance_id` means that the object exists: repair it by this id, do not create it again.

```json
{"action": "batch", "operations": [
  {"tool": "hierarchy_manager", "action": "create_empty", "name": "Lamp"},
  {"tool": "hierarchy_manager", "action": "set_active", "instance_id": -1202, "active": true},
  {"tool": "hierarchy_manager", "action": "create_empty", "name": "Table"}]}
```

If no object has the id `-1202`, the answer is:

```json
{"status": "Partial", "applied": 1, "failed": 1, "skipped": 1, "failed_indexes": [1],
 "code": "partial", "outcome": "partial", "retryable": false,
 "message": "Operation 1 failed, see its entry in results; it may have been applied in part. Applied and kept: operation 0. Not run: operation 2. Correct operation 1, then send only operations 1-2 again.",
 "results": [
   {"index": 0, "ok": true, "instance_id": -1200},
   {"index": 1, "ok": false, "error": "Object not found"}]}
```

`duplicate` with `names` (1 to 100 texts) makes one copy per name, directly after the source and in this order, as one Undo step. It returns the copies in `objects` (`name`, `instance_id`, `path`); `name` and `instance_id` at the top are the first copy. A copy of a prefab instance is a plain object: the answer then has `prefab_link: "lost"`. Without `names` it makes one copy with the name of the source, as the last child. The raw method `duplicate_object` behaves the same.

`create_empty`, `create_primitive` and `create_hierarchy` give a new object the layer of its parent, as Unity's own GameObject menu does. Without a parent it is on layer 0 (`Default`). `set_parent`, `duplicate` and `instantiate_prefab` do not change layers.

### `unity_component_manager`
Actions: `add`, `remove`, `inspect`, `read_fields`, `get_schema`, `update_properties`, `set_property`, `set_enabled`.

`set_property` takes `property_name`, `value` (any JSON value) and `component_name`. With `component_name` it is the same as `update_properties` with one field. Without it, it edits the object of `instance_id` itself: a field of the GameObject such as `m_Layer`, or a component or asset by its own id. In that form a whole number for an enum is its raw value, and `null` is not accepted.

`read_fields` reads only the named members of one component: `fields: ["text", "rectTransform.sizeDelta"]` returns `{status, values: {name: value}}`. A name is a serialized field or path (`m_Text`, short `text`), or a member path over instance fields and properties, public or private (`CurrentWave`, `_paused`, `sprite.name`). A named property getter runs; getters that are known to change the object or the scene are refused (`material`, `mesh`, `Volume.profile`, `input` of an input module, `TextMeshPro.meshFilter`, …; `canvasRenderer` of a UI graphic only while the object has no `CanvasRenderer`, because after the read the graphic would not find one that is added later), and so is `Result` of a task that has not finished. `null` means an empty value, unless `field_notes` has an entry for the name with `code` (`unknown_member`, `null_in_path`, `getter_failed`, `blocked_getter`, `not_a_value`, `list_cut`, `unreadable`) and `message`. An object reference is `{instance_id, name, type}` and for assets `path`, and can be written back whole with `update_properties`.

With `include_children: true` it reads every component of this type (base types such as `Collider` work) on the object and below it, inactive objects included: `{status, root, fields, total, rows: [{child, instance_id, values}]}`. `child` is the path below `root`, and `values` are in the order of `fields`. `max_results` is 100 by default and at most 500; a cut answer has `truncated`, `returned` and a `hint`.

`[SerializeReference]` objects are written out once per top-level field. Another place that points at the same object is `{"_type", "_same_as": "<property path of the first place>"}`, so circles end. After 20 objects inside each other the answer has `"_truncated": true`; to read on, pass the property path in `fields` of raw `inspect_component` or `component_values`. This holds for every method that returns serialized fields.

`"_truncated": true` has a second cause, and then `"_reason": "answer_size"` stands next to it. Unity lists a hidden field a second time below the struct or object in front of it, so the same content can be copied at every level. An answer is the same as without a limit unless the copies in it hold more than 500,000 characters (the JSON of each copy, with everything in it), or reading it takes more than 2,000,000 steps for copies. A step is one look at a field that Unity lists again, or at a property in a copy or in the search for repeated objects; long hidden lists behind a struct can take that many, because each element lists all elements behind it (one list of about 2,000 objects, or two lists of 200 small structs). After either limit, each further copy is cut: an object, a struct or a text longer than 200 characters becomes `{"_type", "_truncated", "_reason"}`, and a list ends with one such entry. What stands at its own place in the answer is not counted and never cut for this reason, so look for it there, and its size has no limit. An answer is therefore at most its own content, the 500,000 characters, the rest of the copied objects that are open at that moment, and one short entry for each place where Unity lists a field again. A copy with the name of an own field of the object replaces that field only where nothing is repeated or cut; where the limits do not allow such copies, the own field is shown, without an entry. The limits count for the whole answer, also when it covers many fields or components; in `diff_scriptable_objects` and `diff_scriptable_object_against_defaults` each side has its own.

### `unity_search_manager`
Strategies: `regex`, `path`, `semantic`, `references`, `impact`.

`regex` (raw `find_objects`): `query` is a case-insensitive regular expression on the object **name**, `type` is a **component type name** such as `Light` or `Button`, `tag` is a tag; an object must match all that are given. It returns at most 50 `objects`, plus `total` (all matches) and `truncated`. Objects inside prefab files are not returned.

`path` (raw `find_by_path`): `query` is the scene path, for example `Canvas/Shop/Buy`. Inactive objects are found too (`data.active` is then `false`), and `data.path` has the full path. Without a leading `/`, the end of a path is enough if only one object matches (`Shop/Buy`). Several matches are an error that lists their ids. A miss names the deepest part of the path that exists, and its children.

`references` with `symbol: {kind, type, name}` (or flat `kind`/`type`/`name`) calls `nexus.asset_impact` `find_references`; without it the target mode (`target_id` / `target_guid`) is unchanged. `impact` calls `analyze_change_impact` and needs `change` and `type` (`name` for field and method changes). Both accept `paths` and `max_results`.

### `unity_asset_manager`
Actions: `search`, `explore`, `read`, `update`, `create_material`, `import`, `refresh`, `instantiate_prefab`, `create_prefab`, `apply_overrides`, `list_overrides`, `revert_overrides`.

`create_material` passes through `path`, `base_color` / `color`, and `emission_color`.

`read` returns all fields of a `ScriptableObject` asset. A field that cannot be read is listed in `errors` and the status is `Partial`. A field with the name of an answer key (`status`, `type`, `name`, `content`) is in `fields_with_reserved_names`; the raw method leaves `content` at the top level. `update` takes `path` and `properties`; a name can be a path such as `levels.Array.data[1].stones`. It returns `{status, path, updated_count, errors}` with `Success`, `Partial` or `Failed`, and saves only this asset. The file gets the whole object as Unity holds it, so also unsaved changes and, in Play Mode, values that the running game changed. An asset is refused if an importer makes it from a source file (for example a style sheet), or if its file is missing or write-protected. A `ScriptableObject` stored inside a prefab can be updated like any other. For a GameObject or component inside a prefab, take the `instance_id` of the GameObject from `explore` and use `unity_component_manager` `update_properties`; the prefab file is written with the next project save.

`list_overrides` returns every property override of a prefab instance with `instance_id`, `object`, `target_type`, `property_path` and `value`, and the added and removed components and objects. `revert_overrides` with `property_path` (and `component_name` = `target_type`, if several components have the same path) reverts only this override on this object; `m_Size` includes `m_Size.x`. The size of a list is reverted only with the whole list (`m_Materials`) while entries are overridden. A rotation is reverted only as a whole (`m_LocalRotation`, not `m_LocalRotation.x`), because its four parts depend on each other. A value inside a `[SerializeReference]` object is listed as `managedReferences[<id>].radius`; this path works, and so does the path of the field (`shape.radius`). Reverting a field or a list of references also takes back the values of the objects below it, but never those of an object that another field holds too (a parent, a shared object): their overrides stay, the `message` says so, and a value of such an object is reverted by its own path. Such a revert also stores changes of this instance that a script made without telling Unity; they are overrides afterwards. Known exception: if a value was changed without telling Unity just before the revert of a reference whose object has changed values itself, that value is reset, and the `message` then wrongly says that the component's own code set it. Any change that was made in the same batch or editor event right before a revert can be undone by that revert, and the answer does not say so. If the instance has an override on a missing script, object or asset, Unity would destroy that override while it drops values of objects further below the reverted field, or of a new list entry. The revert is refused then, and changes nothing; a revert that has nothing to drop further below works. If the component's own code computes another value from the reverted objects, that value changes too, and the `message` names it. If Unity cannot revert a value alone, the call is an error and changes nothing. Without `property_path` it reverts the whole instance, and `instance_id` must be the root of that instance; added components and added child objects are removed. `apply_overrides` always applies the whole instance and needs its root too. `apply_overrides` and `revert_overrides` answer with the overrides that are left. Position, rotation and name of the instance root always belong to the instance: they are only counted, in `default_overrides`. A revert can be undone with `undo`. The raw methods `get_prefab_overrides`, `apply_prefab_overrides` and `revert_prefab_overrides` behave the same.

### `unity_editor_controller`
Actions: `undo`, `redo`, `play`, `pause`, `step`, `menu`, `read_logs`, `clear_logs`, `get_state`, `get_server_status`, `refresh_assets`, `run_tests`, `get_test_results`, `run_tests_wait`, `get_tool_usage_stats`, `reset_tool_usage_stats`, `look`.

`look` returns a picture of the Game view as an MCP image block, plus its size, `source` and `is_playing`. `instance_id` (an id or a scene path such as `Canvas/Shop/Buy`) crops the picture to one object. `max_dimension` is the long edge, default 768, at most 1568. It works while another app is in front, in Edit Mode and in Play Mode. If Unity cannot give a current picture (Edit Mode, another app in front, and no single main camera), `look` returns an error instead of an old picture. From the command line it writes a file and returns `file_path`. It also works while the Editor is paused; the text block then has `is_paused: true`, and the game does not move. If the game has no single main camera, `look` returns an error while paused, because changes made since the pause could be missing.

`read_logs` returns the newest `count` entries (default 100), newest first. `filter` narrows them before `count` is applied. Exactly `error`, `exception`, `warning` or `log` (any case) selects this type; the types are separate, so `error` does not include exceptions. Any other text selects entries whose message or stack trace contains it; it is case-sensitive and not a regular expression. If nothing matches, `hint` explains the filter. Only entries since the last script reload are kept, at most the newest 5,000. The raw method has `filter_type` and `search_text` for the same.

`play` and `pause` need `state` (`true` or `false`); without it they return an error and change nothing. `play` answers `Entering` or `Exiting` at once; call `unity_wait(condition="play_mode", state=...)` to know that the state is reached. `AlreadyInState` means that there was nothing to do.

`get_tool_usage_stats` returns in-memory call counts, average/total durations, `last_error_type`, and sanitized `last_error` with sensitive paths redacted; `reset_tool_usage_stats` resets the counters. Raw `run_tests` returns `status: "Submitted"` after Unity accepts the asynchronous request; it does not claim that execution has begun or completed. `run_tests_wait` triggers `run_tests` and polls raw `get_test_results` from the Python bridge so Unity's main thread is not blocked while the agent waits. If submission is rejected, `run_tests_wait` returns that result without polling.

`play` works while another app is in front. It never brings Unity to the front, neither when Play starts nor when it stops.

`refresh_assets` (and `refresh` of `unity_asset_manager`) answers `status: "Refreshing"` in Edit Mode: the refresh runs on the next editor update. Call `unity_wait` with `condition: "compilation"` before you play, test or read results. `Compiling` means that Unity was still busy and this request was not queued: wait, then refresh again. In Play Mode the refresh runs inside the call and can reload scripts, which resets the running game. Inside `batch_execute` the refresh runs after the whole batch. `compile_failed: true` in the answer means that the code was broken before this refresh. In Play Mode the answer is `Failed` with `code: "compile_errors"` as long as the code does not compile.

If the file of an open scene was changed outside Unity, the answer has `scenes`, one entry per scene with `path` and `result`. `will_reload`: the scene is loaded from disk again, and **all object ids in it become new**. `conflict`: the scene (or an open prefab) has unsaved changes, or the file is gone or empty; the Editor keeps its version, everything else is imported, and `status` is `Partial`. `not_loaded`: Unity does not reload scenes in Play Mode; `status` is `Partial`; refresh again after Play. While there is a conflict, `scene_manager` `save` and `open` overwrite the edit on disk. `unity_wait` with `condition: "compilation"` and `unity_write_and_compile` return `scenes` with what the refreshes since the last such answer really did (`reloaded`, `reload_failed`, `conflict`, `not_loaded`): one entry per scene with its latest result, and each list once. `ids_changed: true` on another result means that the scene was also reloaded before that, so its object ids are new. The raw `is_editor_idle` has the same list and keeps it until a call passes the entries back as `delivered_scenes`; a conflict that is solved drops out at the next refresh. `reload_failed`: the scene was not loaded from disk, the Editor keeps its version, and the Console has the reason. If the file is broken (merge conflict markers, no `%YAML` header, no objects, NUL bytes), the entry has a `reason` text, also in the answer of the refresh with `status: "Partial"`; repair the file, then refresh again. `reloaded` with a `warning` text: the file may have been cut while another program was still writing it, because it does not end with a line break, or because Unity logged an error while it loaded the file and the file does not end with the `SceneRoots` entry that current Unity versions write. The object ids are new. If the file is still being written, wait and refresh again before you save the scene; if the file is complete, the scene can be saved. A file cut exactly at a line end for which Unity logs no error loads without a `warning`. A complete scene from an older Unity version (without `SceneRoots`) that logs an error whenever it loads has the `warning` at every reload.

### `unity_ui_automation`
Actions: `list_windows`, `get_hierarchy`, `query`, `get_window_rect`, `set_window_rect`, `capture_window_snapshot`, `click`, `input`.

`get_hierarchy` accepts `deep`, `max_depth`, and `max_elements` (with `children_truncated` and root `truncated` markers when capped). `query` accepts `name`, `text`, `class_name`, `max_depth`, and `max_results`. Window rect and snapshot actions are intended for resize/layout QA; window snapshots include rect and hierarchy (supporting `max_depth` and `max_elements`). `include_image` is `false` by default; with `true` the window is read from the screen, which works only while Unity is the active application, and otherwise the answer says why there is no image. On macOS the top-left corner of the window must also be on the main display, and the screen must not be locked or asleep. For the window `Game` the bridge returns the picture of `unity_editor_controller` `look` instead, unless `include_image` is `false`.

### `unity_wait`
Conditions: `compilation`, `play_mode`, `import`, `editor_idle`, `seconds`, `member`.

`seconds` pauses for `seconds` (a number from 0 to 45) of real time and then answers `Ready`. It does not call Unity, so `Ready` says nothing about the Editor or the game. The bridge handles one call at a time: other calls wait until the pause is over. For a longer pause call it again.

`member` waits until a member of a component has a value: `{"condition": "member", "instance_id": 120, "component_name": "WaveSystem", "member": "CurrentWave", "op": "greaterThan", "value": 4}`. `member` is named as in `read_fields`, so private, computed and dotted names work. `op` is `equals` (default), `notEquals`, `greaterThan` or `lessThan`. The bridge reads the value about five times per second and Unity never blocks; a value that lasts for less than that can be missed. The answer has `status`, `value`, `initial_value`, `changed`, `time_waited_seconds`, `is_playing` and `is_paused`. `Met`: the value is there. `Timeout`: `timeout_seconds` (default 45) is over. `StillWaiting`: one call waits at most 45 seconds, call again. `Interrupted`, with a `reason`: `play_mode_exited`, `play_mode_entered`, `connection_lost` (usually a script reload; a part of the game state is lost) or `object_gone`. An unknown member, or a value of another kind, is an error at once; a package that is older than this bridge does not know private and computed members and gives null for them, so there `equals null` and `notEquals` are `Met` at once; such an answer has a `hint`. Other calls of the same bridge wait meanwhile.

While the code does not compile, `compilation` ends with `status: "Failed"`, `code: "compile_errors"` and `compile_failed: true`, also after `clear_logs`; `editor_idle` says `Ready` with `compile_failed: true`.

### `unity_playerprefs_manager`
Actions: `get`, `set`, `delete`, `list`.

`set` takes `key` and `value`, or `values` with 1 to 50 entries: `{"Level": 5, "Volume": 0.5, "Name": "Ann"}`. With `values`, whole numbers are stored as int, decimal numbers as float, text as string; the answer lists the stored type of each key under `written`. With `key` and `value`, everything is stored as text unless `type` is given. If the game reads a float and the value is whole, pass `type: "float"`, which is then valid for all entries. `delete` takes `key`, or `keys` with 1 to 50 names; `all` is not allowed there. A bad entry is reported before anything is written. If single keys fail in Unity, `status` is `Partial` or `Failed`, and `failed` names them. A missing `key` or `value`, or `null`, is an error, also in the raw methods.

Deleting every PlayerPrefs entry requires `action: "delete"`, `key: "all"`, and `confirm: true`; this operation is not undoable.

### `unity_write_and_compile`
Writes one or more files, waits for Unity compilation/import work, and returns compiler errors.

This is the public MCP bridge macro for code edits. Pass `confirm: true` when writing `.cs` files because Unity compilation is triggered. Use it instead of old internal or stale documentation references to `unity_apply_code_change`. All `files` entries are checked before the first write: if one has no `path` or no `content`, the call returns an error and no file is written. Code that does not compile is always `Failed` with `code: "compile_errors"`; `compiler_errors` can be empty if the error is older than the call.

Raw `attach_script`, `write_file`, and `write_files_batch` calls also require `confirm: true` before writing `.cs` files.

### `delete_asset`
Deletes a file or folder in the project. Requires `path` and `confirm: true`. Deletions use `AssetDatabase.MoveAssetToTrash` to send items to the OS Trash. Deletion of `ProjectSettings/` or `Packages/` paths is forbidden.

### `unity_invoke_method`
Invokes a C# method on a component through reflection.

`arguments` is an optional positional JSON array. Omit it for parameterless methods.

Methods that return a `Task` or `ValueTask` are started, never waited for. A finished task answers like a method that returns its value. A running one answers `{"status": "Success", "task": "running", "hint": "…"}`: its return value is not sent, so read its effect with another call. A failed or cancelled task is an error. A task inside a returned object is written as `Task (not read)`; so is a result that is still a task after 10,000 nested tasks, for example a task that returns itself. The method itself runs on Unity's main thread: one that blocks there, for example with its own `.Wait()`, still blocks the Editor.

If the method throws, the error is `Method invocation failed: <message> (<Type> at <file>:<line>). The full trace is in the Console (read_logs).` The place is the first line of the stack trace that has a source file. The exception itself is written to the Unity Console, unless the game has switched its log off; then the last sentence is missing.

### `unity_dump_scene_graph`
Returns a recursive tree of the active scene.

### `unity_get_scene_dependencies`
Returns a scene-wide dependency map.

### `unity_lint_project`
Runs the deterministic project audit. `scope: "assets"` instead runs `nexus.asset_impact` `validate_asset_integrity` (Missing Scripts, dangling guids, broken UnityEvent bindings; optional `paths`, `changed_scripts`, `max_results`).
