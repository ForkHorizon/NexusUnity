# Changelog - Nexus Unity

All notable public changes to Nexus Unity are documented here.

## [Unreleased]

### Added
- `unity_wait` has the condition `seconds`: a pause of 0 to 45 seconds of real time (`condition: "seconds", seconds: 2.5`). The bridge waits by itself and does not call Unity.
- `unity_hierarchy_manager` `duplicate` (raw `duplicate_object`) takes `names`: one copy per name, placed directly after the source, as one Undo step. With an older package the bridge answers with an error that names the single copy made; inside `batch` that operation counts as failed. The answer lists all copies in `objects` and says `prefab_link: "lost"` when a prefab instance was copied. Without `names` nothing changes.
- `unity_component_manager` `read_fields` (raw `component_values`) reads member paths over private, computed and referenced members, for example `CurrentWave` or `sprite.name`. With `include_children: true` it returns one row per component of a whole subtree. A name that cannot be read is `null` with the reason in `field_notes` (raw: `$notes`); the raw method no longer leaves it out.
- Object references find the object that the field needs. The path or GUID of a PNG on a `Sprite` field assigns its sprite; `{path, name}` or `{guid, name}` picks one of several, and `type` between objects with the same name; the path of a prefab or the id of a GameObject assigns the component that fits. If several fit, the error lists them (#74).
- An object reference accepts an `instance_id` sent as text.
- References to assets are read with their `path`, also by `read_fields`, and can be written back as they were read. If by then the id belongs to no object, or to one with another file, name or type, for example after a restart of the Editor, the object is found by `path`, `name` and `type`.
- `unity_wait` has the condition `member`: it waits until a field or property of a component has a value (`member: "CurrentWave", op: "greaterThan", value: 4`), for at most 45 seconds per call. The answer has the last value, and says when Play Mode ended, the scripts were reloaded or the object was destroyed.
- `unity_asset_manager` has the action `list_overrides`, and `revert_overrides` takes `property_path` (with `component_name` where needed) to revert one override and keep the others. It also takes back one value inside a `[SerializeReference]` object, by the listed path or by the path of the field, or a whole reference or list of references; overrides of an object that another field holds too stay. If objects further below the reverted field are overridden too, such a revert is refused while the instance has overrides on a missing script, object or asset, because Unity would destroy them. One part of a rotation is refused, because the other parts would change too: revert the whole rotation. With an older package the bridge refuses this call, because that package would revert the whole instance. Scripts that send `revert_prefab_overrides` themselves (HTTP, `batch_execute`) to an older package have no such guard: update the package first.

### Changed
- **Breaking for scripts that rely on layer 0:** new objects take the layer of their parent (`create_game_object`, `create_primitive`, `create_hierarchy`, and the create actions of `unity_hierarchy_manager`). They used to land on `Default`, so user interface objects below a canvas were on the wrong layer. Objects without a parent stay on `Default`.
- **Breaking (raw callers):** `ui_capture_window_snapshot` returns an image only if `include_image` is `true`. Before, it tried to add one by default, which works only while Unity is the active application.
- `unity_ui_automation` `capture_window_snapshot` of the window `Game` returns the picture of `unity_editor_controller` `look`, which also works while another app is in front.
- **Breaking:** `apply_prefab_overrides`, `revert_prefab_overrides` and `get_prefab_overrides` leave out Unity's default overrides (position, rotation and name of the instance root) and count them in `default_overrides`. `has_overrides` is now false when nothing else is overridden. Rows name the scene object (`instance_id`, `object`), and `added_game_objects` and `removed_game_objects` are new.
- Reverting a prefab instance can be undone, added components and objects included.
- **Breaking:** `apply_prefab_overrides`, and `revert_prefab_overrides` without `property_path`, need the id of the root of the prefab instance. The id of a child used to act on the whole outer instance; it is an error now that names the root.
- `apply_prefab_overrides` and `revert_prefab_overrides`, and the actions `apply_overrides` and `revert_overrides`, refuse an argument they do not know, an instance inside a prefab file and an instance whose prefab file is missing.

### Fixed
- Taking a picture while the Editor is paused no longer waits 8 seconds and fails with "GPU readback timed out". The picture shows changes made since the pause, and the game does not move. If the game has no single main camera, the action `look` says so instead of returning a picture that may be old, and `nexus.capture_game_view` sets `may_be_stale`. Its answer has `is_paused: true` while the Editor is paused.
- `ui_capture_window_snapshot` and `capture_inspector_screenshot` say why a window could not be captured, for example because Unity is not the active application. Before, the reason was only in the Unity log (#98). They no longer write a warning to the Console for it.
- macOS: asking for an image of an Editor window or of the Inspector no longer ends the whole Editor while the screen is locked or asleep, or when the top-left corner of the window is not on the main display. The answer then says that there are no pixels. This also means that a window whose top-left corner is not on the main display, for example a window on a second display, now always gets this reason instead of a picture.
- `invoke_method` on a method that returns a `Task` or `ValueTask` no longer freezes the Editor by waiting for it. A task that is still running answers `"task": "running"` at once, and the method continues in Unity; if it fails later, the exception is in the Console. A finished task answers with its value (before: the fields of the `Task` object), and a failed or cancelled task is an error (before: `Success`).
- `invoke_method`: when the called method throws, the error now names the exception type, file and line, and the exception with its full stack trace is written to the Unity Console, so `read_logs` shows it. Before, only the message came back and the Console stayed clean. The error still starts with `Method invocation failed: <message>`.
- A reference from an open prefab to an object of a scene is an error. Before, the answer was `Success` and Unity stored null when it saved the prefab. For a saved asset the error now names this reason; before, it named a wrong type.
- An `instance_id` with more than 32 bits is no longer cut to the id of another object when it is written into a field.
- `apply_prefab_overrides` and `revert_prefab_overrides` answer with the overrides that are left. They used to return the list from before the action.
- The three prefab override methods name an `instance_id` that no longer exists, instead of a Unity-internal error (#68).

## [1.8.0] - 2027-01-02

### Upgrade notes
- **Run `Auto Setup` again** for each AI client in `Window > Nexus Unity > Integrations`, and restart the client. The bridge in the project root is a copy; a package update does not change it. For a client without `Auto Setup`, or one that you set up by hand, press `Deploy Bridge` on the `Server` tab and restart the client. Update the package and the bridge together: with an older package the new action `look` cannot recognise an old picture.
- No raw method, MCP tool, action or parameter was removed. Most changes below correct answers that said `Success` although nothing, or something else, had happened. A script that only checks for `Success` can now see another status.
- `simulate_mouse`, `simulate_touch` and `click_object_in_game` answer `Submitted` instead of `Success`, and `Failed` for an unknown `action`. Accept `Submitted`, and check the effect in the game yourself: the event is only queued.
- `refresh_asset_database` (`refresh_assets`, `asset_manager` `refresh`) answers `Refreshing` in Edit Mode, without `compiler_errors`. Call `unity_wait` with `condition: "compilation"` after it. In Edit Mode `Compiling` still means that Unity was busy and the request was not queued: wait, then refresh again. `Partial` and `Failed` are possible too, see the entry about open scenes. Inside `batch_execute` the refresh runs after the whole batch, so later requests of the same batch do not see its result. In Play Mode, broken code gives `Failed` with `code: "compile_errors"` instead of `Error`.
- `unity_wait` with `compilation` ends with `Failed` and `code: "compile_errors"` when the code does not compile; before, it said `Ready`. `editor_idle` still says `Ready`, with `compile_failed: true`. Handle `Failed`, and do not use `clear_logs` to get past a broken compile.
- In Edit Mode a refresh loads an open scene again when its file was changed on disk, and **all object ids in it become new**. Read `scenes` in the answer, and look the objects up again. The refresh answers `Partial` when such a scene is not loaded: `conflict` (unsaved changes are kept, or the file is gone), `reload_failed` (the file is broken) or `not_loaded` (scenes are not loaded again in Play Mode; refresh after Play). It answers `Failed`, and refreshes nothing, when a scene is `refused` because this Unity version offers no safe way to load it.
- A value that cannot be written is an error. `update_component`, `update_scriptable_object` and `create_hierarchy` list it in `errors`, and do not count it as updated. Read `errors`; `create_hierarchy` answers `Partial` then. Send the text `"True"`, not JSON `true`, for an enum member named `True`.
- An object reference is no longer cleared by a value that does not fit, such as an unknown id, an id sent as text or an empty text. Send `null` to clear it. Exception: `set_property` without `component_name` does not accept `null`; pass `component_name`.
- `set_property` without a `value` is an error. So is the id of a component together with `component_name`: send the id of the GameObject with `component_name`, or the id of the component alone. With `component_name` the answer is the one of `update_component` (`status`, `updated_count`, `errors`): a value that cannot be written gives `status: "Failed"` in a normal result, not a JSON-RPC error. `edit_prefab_asset`, and `set_property` without `component_name`, also refuse a reference from a saved file to an object of a scene, and a whole number that an enum, layer mask, array size or character field cannot hold. Other whole-number fields are not checked: a number outside the range of a small type such as `byte` can still be cut with `Success`, so read the value back.
- `update_scriptable_object` and `patch_scriptable_object` answer `Partial` instead of `Partial Success`, and `Failed` when nothing was updated. They refuse an asset that an importer makes from a source file, or whose file is missing or write-protected. They save only the asset they changed. If you relied on them to save other assets too, save the project yourself.
- `set_player_pref` returns an error for a missing or null `key` or `value`, and `get_player_pref` for a missing or null `key`. To store an empty text, send `""`.
- `find_objects` no longer returns objects that are inside prefab files. Use the action `search` of `unity_asset_manager` to find prefabs. It returns at most 50 rows, as before; read `truncated`.
- `find_by_path` finds inactive objects too. Read `active`: it is `false` for an inactive object and missing for an active one. If several objects match, it fails and lists their ids: use an id or a longer path.
- `read_logs` of `unity_editor_controller` now applies `filter`, which was ignored before. Remove the filter if you want all entries.
- Tool errors from the MCP bridge no longer carry the C# stack trace. Send the raw HTTP request, or run the bridge in command line mode, if you need it: both still have it in `error.data.stackTrace`.
- Tool answers from the MCP bridge are compact JSON with real letters instead of `\uXXXX`. Parse the JSON; a search for text such as `"status": "Success"`, with a space, finds nothing.
- Answers with serialized fields have new markers. `{"_type", "_same_as": "<path>"}` is an object that is already written at that path. `"_truncated": true` means that something was cut. Without a `_reason` the objects were nested too deep: read on with a second call that names the property path in `fields` of raw `inspect_component` or `component_values`. With `"_reason": "answer_size"` a repeated copy was left out: the content stands at its own place in the same answer, or ask for that field by name if you read only some `fields`.
- A call waits 40 seconds for Unity's main thread instead of 60, and the text `Timeout waiting for Main Thread` is gone. Read `outcome` and `retryable` in `error.data`. After `NOT applied`, send the call again; after `STILL RUNNING`, do not: wait and read the result back.
- Raw `batch_execute` returns `status`, `failed` and `failed_indexes`. Check them, because errors inside the batch are now counted. A request that is not an object is one failed entry and no longer ends the batch.
- The MCP bridge answers a request that is valid JSON with a wrong shape with a JSON-RPC error (`-32600`, `-32602`, `-32603`) instead of staying silent, and `unity_write_and_compile` without `files` is an error.
- macOS: Nexus no longer brings Unity to the front when Play starts or stops, or for a refresh. Bring it to the front yourself if you want to look at it.
- C# code in your project that calls `AppNapBypass.ScheduleActivation`, `ReturnToPreviousApp` or `CacheApplicationPath` does not compile any more. These helpers were public in C#, but never part of the documented API (raw JSON-RPC and the MCP bridge). Remove the calls; nothing replaces them, because Nexus works while Unity is in the background.

### Added
- `unity_component_manager` has the action `read_fields`: only the named serialized fields of one component. `unity_hierarchy_manager` has the action `get`: one GameObject with its transform, components and direct children. Both replace a scene dump when the object is known. They work with older packages too.
- `find_objects` (`unity_search_manager`, `strategy: "regex"`) returns `total` and `truncated`. It still returns at most 50 rows, but no longer hides that there are more. The tool schema and `API_REFERENCE.MD` now say that `query` is a regular expression on names and `type` a component type (#195).
- `unity_editor_controller` has the action `look`: a picture of the Game view, or of one object in it (`instance_id` takes an id or a scene path), as an MCP image. It works in Edit Mode and Play Mode while another app is in front. If only an old picture is possible, it returns an error instead. With an older package the bridge cannot recognise an old picture: update both.
- `nexus.capture_game_view` returns `is_playing`, and `may_be_stale: true` when the picture may show an old state.
- `unity_playerprefs_manager` writes up to 50 values in one call (`set` with `values`) and deletes up to 50 keys in one call (`delete` with `keys`). Each value keeps its type; the answer names the stored type and any key that failed.
- `unity_asset_manager` has the actions `read` and `update` for `ScriptableObject` assets by path. `update` sets many fields in one call, also nested ones such as `levels.Array.data[1].stones`.
- `unity_hierarchy_manager` has the action `batch`: up to 50 calls of `hierarchy_manager`, `component_manager`, `invoke_method` and `search_manager` (`path`, `regex`) in one request. All operations are checked before the first one runs. `on_error` is `stop` (default) or `continue`. What was applied before a failure stays.
- Raw `batch_execute` takes `on_error` (`stop`, `continue`). With it no request starts after 30 seconds, and the answer says which ones were not run.
- `scripts/unity-test.sh` stops the Unity it started above 8 GB of memory (`NEXUS_TEST_MEMORY_GB`) or after 30 minutes (`NEXUS_TEST_TIMEOUT_MIN`) per version, says which limit was reached and fails. It prints the time and the peak memory of every run.

### Changed
- **Breaking for scripts that compare the answer with `Success`:** the raw methods `simulate_mouse`, `simulate_touch` and `click_object_in_game` answer `Submitted` with a `note`, because they only queue an event in the Input System and do not know whether the game reacts. An unknown `action` answers `Failed`; before, it did nothing and said `Success`.
- `update_component`, `update_scriptable_object` and `create_hierarchy`: a value that cannot be written is now an entry in `errors` that says what the field needs. Before, it was skipped and counted as updated. This covers types without a converter (quaternion, `Vector2Int`, `LayerMask`, animation curves and others), colours as objects, unknown enum names, enum numbers outside the list, wrong or unknown keys in vectors, `Rect`, `Bounds` and nested objects, and a single value for an array. Two values that were stored before are refused too: JSON `true` for an enum with a member named `True` (send the text `"True"`), and a list of `null` for a `[SerializeReference]` list.
- `create_hierarchy` answers `Partial` with `errors` when a property value could not be written. The rest of the tree is built.
- MCP bridge: tool answers are compact JSON with real letters instead of `\uXXXX`, so they are shorter with the same content. Errors no longer carry the C# stack trace; the raw HTTP answer and the bridge's command line mode still do. Scripts that search an answer for text such as `"status": "Success"` must parse the JSON instead. Run `Auto Setup` again to get the new bridge.
- `set_property` without a `value` is an error. `edit_prefab_asset` no longer saves the prefab when no property was updated, and it is an error when Unity could not save it.
- `set_property` and `edit_prefab_asset` refuse a raw number that the field cannot hold (`'<path>' cannot hold the number N.`); before, it was cut, or the call answered `Success` and stored nothing.
- `set_property` with the id of a component together with `component_name` is now an error (`Component not found`); before, the name was ignored.
- `set_property` without `component_name` and `edit_prefab_asset` refuse a reference from a saved file to an object of a scene or to one that was never saved. Unity would store null.
- `update_scriptable_object` and `patch_scriptable_object` answer `Partial` instead of `Partial Success`, and `Failed` when nothing was updated; then nothing is saved. The answer has the asset `path`. An asset is refused if an importer makes it from a source file, or if its file is missing or write-protected.
- `refresh_asset_database` (`refresh_assets`, `asset_manager` `refresh`) answers `status: "Refreshing"` in Edit Mode, with a `hint` and without `compiler_errors`, and readiness stays not-ready until the refresh, compile and reload are over. It used to answer `Success` before anything had happened. Call `unity_wait` after it. Inside `batch_execute` the refresh now runs after the whole batch.
- `refresh_asset_database` returns `scenes` when the file of an open scene was changed outside Unity, and `status: "Partial"` when such an edit was not loaded (unsaved changes, or Play Mode). `unity_wait` with `condition: "compilation"`, `unity_write_and_compile` and the raw `is_editor_idle` return `scenes` with the result. A reload stays in the list, also over later refreshes and script reloads, until `unity_wait` or `unity_write_and_compile` has returned it.
- `is_editor_idle`, `get_server_status.readiness`, `wait_for_editor_idle` and `wait_for_asset_import_idle` return `compile_failed`. `refresh_asset_database` returns it, with a sentence in `hint`, while the code is broken. In Play Mode its status is `Failed` with `code: "compile_errors"` instead of `Error`.
- A call waits 40 seconds for Unity's main thread instead of 60. The error says what happened: `NOT applied` (never started, safe to send again) or `STILL RUNNING` (do not send again), with `code`, `outcome` and `retryable` in `error.data`. It replaces the text `Timeout waiting for Main Thread`. A call that takes 40 to 60 seconds now ends with `STILL RUNNING` instead of its result; it still finishes in Unity.
- `unity_write_and_compile` writes no file and returns the timeout error when Unity is too busy to clear the old log entries first. Otherwise it could report the errors of an earlier compile as new ones.
- The server reads the optional HTTP header `X-Nexus-Timeout-Ms`, the time the client will still wait.
- Raw `batch_execute` counts errors inside the batch: next to `results` it returns `status` (`Success` or `Partial`), `applied`, `failed`, `skipped` and `failed_indexes`. Without `on_error` it still runs every request. A request that is not an object is now one failed entry; before, it ended the batch half way. If something failed, `code`, `outcome`, `retryable` and `message` say what to do.

### Deprecated
- `capture_game_view_screenshot`: use the action `look`, or `nexus.capture_game_view`. It keeps working.

### Removed
- The macOS code that raised Unity and gave the focus back: `AppNapBypass.ScheduleActivation`, `ReturnToPreviousApp` and `CacheApplicationPath` (#115, #132). The App Nap bypass itself is unchanged.

### Fixed
- Reading a component or asset whose `[SerializeReference]` objects point back to themselves no longer fails after filling gigabytes of memory (`inspect`, `inspect_object`, `read_scriptable_object`, `include_all_properties`). An object that appears again below the same field is now `{"_type", "_same_as": "<path>"}` instead of a second full copy, and nesting stops after 20 objects with `"_truncated": true`.
- `show_unresolved_missing_references` no longer runs forever on such objects (#125).
- Reading objects with hidden `[SerializeReference]` links behind a struct no longer builds an answer of up to hundreds of megabytes that blocks the Editor. Unity lists a hidden field again at every level. If the copies in one answer hold more than 500,000 characters, or take more than 2,000,000 steps to read, further ones are cut to `{"_type", "_truncated": true, "_reason": "answer_size"}`. Everything is still written in full at its own place, and answers below both limits are the same as before.
- Reading a hidden list of about 20 or more objects or structs (`[SerializeReference]` or not) behind a struct no longer blocks the Editor or fills its memory. Each element lists all elements behind it, so every further element doubled the work. The answer is the same as before, up to the two limits above.
- The MCP bridge exits with code 0 when the client closes its pipes. Before, it exited with code 120 and printed a `BrokenPipeError` (#238).
- Taking a picture of the Game view or the Scene view in a project with the colour space Gamma no longer writes the warning "Requested RenderTexture with sRGB format" to the Console each time. The pictures are the same as before.
- If a Unity version hides the Game view texture, `nexus.capture_game_view` says so (`capture_failed`, not retryable) instead of asking for an open Game view.
- `find_by_path` (`unity_search_manager`, `strategy: "path"`) finds inactive objects and returns `path`, and `active: false` for an inactive one. A miss names the deepest part of the path that exists and its children. If several objects match, the call now fails with their ids; before, it returned one of them without saying so.
- `find_objects` no longer returns objects that are inside prefab files.
- A text that looks like a date, such as `2026-12-24T15:02:11Z`, reaches every method as it was sent. Before, the server turned it into a date: PlayerPrefs and text fields stored another text with `Success`, searches found nothing, and a JSON-RPC `id` of this form came back changed. Auto Setup no longer rewrites such texts of other servers in a client config.
- An object reference is no longer cleared when the new value does not fit: an id that no object has, an id sent as text, a path without an asset, an empty text (send `null` to clear the field), an unknown `guid` or `file_id`, or an object of the wrong type (#74). The field keeps its old reference and the answer lists the error.
- A failed value inside an array or nested object no longer leaves the field half written. A nested object that is reached through a circle of `[SerializeReference]` objects is written completely; before, some of its fields could be skipped.
- A decimal number written to a text field has a point, whatever the language settings of the computer are.
- A request that arrives while the server registers its methods again (at the start of Play without a domain reload, or during `Restart`) no longer gets `Method not found` for an existing method. The method tables are now replaced in one step instead of being cleared and refilled in use (#92).
- macOS: starting or stopping Play through Nexus no longer brings Unity to the front, and Nexus no longer gives the focus back to the previous app while Play starts. That focus change reached the game in its first frames, so games that pause on focus loss paused themselves. Unity now stays where it is when Play stops; bring it to the front yourself if you want to look at the Editor.
- `unity_editor_controller` `read_logs` no longer drops `filter`. `error`, `exception`, `warning` and `log` select this type, any other text selects entries that contain it. Before, the filter was ignored and all entries came back. An empty result now has a `hint` (#197).
- `set_active` on a prefab instance is no longer lost when the scene is saved in the same batch while the prefab asset has unsaved changes.
- A refresh that a script write had queued before a domain reload now also runs while Unity is in the background, and so does `MCPServer.Start()` when it is called from another thread. Both waited for `EditorApplication.delayCall`, which Unity does not run in the background.
- Game view pictures taken in Edit Mode while another app was in front showed the state before the last change. If the scene has one screen camera, the main camera, it is now rendered once before the picture is read (about 0.7 s).
- `set_player_pref` with `"value": null` no longer stores an empty text over the saved value. A missing or null `key` or `value` in `get_player_pref` and `set_player_pref` is now a clear error, and nothing is written (#101).
- `set_player_pref` stores a decimal number without `type` as text with a point, whatever the language settings of the computer are.
- `unity_component_manager` `set_property` works for fields of components: `component_name` is no longer dropped, and `value` can be any JSON value (#55). Before, a number or colour sent as text answered `Property updated` and changed nothing.
- `set_property` and `edit_prefab_asset` use the same converter and the same field names as `update_properties` (#100, #123).
- When a GameObject does not have the field, the error names the components that have it.
- After a script reload the server is back on the first editor update instead of the 61st. With Unity in the background it was closed for about 10 seconds in a small test project; now it is about 0.2 seconds.
- `Stop` between a script reload and the automatic start now cancels that start (#108), and Unity's asset import worker processes no longer initialize Nexus or start a server.
- The MCP bridge answers every request that has an id, also a malformed one. Before, `arguments` as text, `name: null` or `timeout_seconds: "5"` were only logged, and the client waited until its own timeout. Wrong shapes get `-32602` with the name of the argument, other failures `-32603`, and a line that is not one JSON object `-32600`. Run `Auto Setup` again to update the bridge in your project (#77).
- `unity_write_and_compile` checks all `files` before it writes the first one. A missing `path` or `content` no longer leaves half of the files written. A call without `files` is now an error.
- `update_scriptable_object` saves only the asset it changed, no longer every changed asset of the project. It writes the file also when the value is the same, so a renamed field reaches the file. An edit that was made to the file outside Unity is loaded first instead of overwritten.
- `read_scriptable_object` lists a field that cannot be read in `errors` and answers `Partial` (#96). A field named `type`, `name` or `status` is no longer lost.
- macOS: with another app in front, `refresh_assets` did not refresh. It raised Unity and said `Success`, so `refresh_assets`, `wait`, `play` ran the old code. The refresh now runs in the background, and neither it nor a script write brings Unity to the front.
- A refresh no longer passes `ImportAssetOptions.ForceUpdate` (#199).
- `attach_script` keeps readiness not-ready until the new script is compiled and loaded, like the other script writes.
- Editing the file of an open scene and refreshing no longer blocks the Editor with Unity's "reload?" dialog. The scene is loaded from disk and its object ids are new; unsaved changes are never discarded.
- Saving a scene starts a new undo step. Before, a change that put back what the save had just written could leave the scene marked as saved, and loading the scene again lost it.
- A refresh does not load the file of an open scene that is broken (merge conflict markers, no `%YAML` header, no objects, NUL bytes): Unity would show an empty scene, and the next save would destroy the file. The scene stays open and is reported as `reload_failed` with a `reason`. If the file looks cut off, the scene is loaded and the entry has a `warning`.
- `set_sibling_index` marks the scene as changed and can be undone. Before, the new order was lost when the scene was loaded again.
- Code that does not compile was reported as good. `unity_wait` with `compilation` now ends with `Failed` and `code: "compile_errors"` instead of `Ready`, `unity_wait` with `editor_idle` adds `compile_failed: true`, and `unity_write_and_compile` is `Failed` even if the log list is empty. Unity's own flag decides, so `clear_logs` no longer hides a broken compile. Run `Auto Setup` again after the update to get the new bridge.
- A call that was reported as timed out no longer runs later. Before, it stayed in the queue, so an agent that sent it again applied the edit twice (#86). `create_empty` with a position now says that the object exists when only its transform timed out.
- `run_tests_wait` goes on waiting while Unity's main thread is busy, instead of ending with an error. If Unity is too busy to read the previous results first, it starts no tests and says so; before, it could report the old results as the new ones.

## [1.7.0] - 2026-12-30

### Upgrade notes
- **Run `Auto Setup` again** for each AI client in `Window > Nexus Unity > Integrations`, then restart the client. The bridge in the project root is a copy; a package update does not change it. For a client without `Auto Setup`, or one that you set up by hand, press `Deploy Bridge` on the `Server` tab instead.
- **The minimum is Unity `6000.3`.** Unity `6000.6` and newer are not supported yet.
- Starting and stopping Play Mode no longer answers `Success`. Read `status` (`Entering`, `Exiting` or `AlreadyInState`), and use `unity_wait` with `condition: "play_mode"` and `state` to know that the state is reached. When the project has compile errors, Play is refused with an error.
- The actions `play` and `pause` of `unity_editor_controller` need `state`; without it they return an error and change nothing.
- `dump_scene_graph` and `compact_scene_snapshot` return at most 200 nodes. Read `truncated`; pass `max_nodes: 0` for the old output.
- Unity CLI users: with `com.unity.pipeline` 1.0.0 or newer the commands are `unity command nexus <name>`. With every version of it the flags are written with hyphens (`--max-logs`), and the image type of a capture is `--encoding`.
- Private scripts that call `shutdown_server` must send the auth token in the header `X-Nexus-Unity-Token`.
- On macOS and Linux only the user who runs Unity can read `Library/NexusUnityAuthToken.txt`. A script that runs as another user can no longer read it.
- `read_logs` with the same `count` now returns about twice as many different messages, because each message is stored once. Lower `count` if you want the old amount of text. In structured results `Count` is now the real number of repeats.
- Look at `runInBackground` in `ProjectSettings/ProjectSettings.asset`: earlier versions may have switched it on in your project. The entry about *Run In Background* under "Fixed" in `CHANGELOG.md` says how to find out when.
- A client that you set up by hand must start `nexus_unity_bridge.py` in the project root. A path inside `Packages/` does not exist for a Git install.

### Security
- **Breaking for private scripts:** `shutdown_server` needs the auth token, like every other method except `get_server_status`. A script that stops the server must send the header `X-Nexus-Unity-Token` with the content of `Library/NexusUnityAuthToken.txt`; otherwise it gets HTTP 401.
- On macOS and Linux the auth token file `Library/NexusUnityAuthToken.txt` is readable only by its owner (mode `0600`). An existing file gets this mode when the project is opened; the token stays the same. If the mode cannot be set, Unity shows a warning in the Console. A bridge that runs as another user of the computer needs the token in `NEXUS_UNITY_AUTH_TOKEN`.

### Added
- `scripts/unity-test.sh [VERSION|all] [TEST_FILTER]` compiles the package and runs its EditMode tests in a throwaway project per installed Unity version, installed the way consumers install it.
- `nexus.asset_impact` (alias `nexus_asset_impact`, CLI `unity command nexus asset_impact`, read-only): static C# <-> Unity YAML impact over every text prefab, Prefab Variant, scene, ScriptableObject and AnimationClip, loaded or not. `find_references` lists each stored value of a field per asset and object (component values, variant / nested prefab / scene-instance overrides, curve bindings) against the C# default; `analyze_change_impact` reports what a field rename or type change, method rename, script delete or type move breaks, with `[FormerlySerializedAs]` hints; `validate_asset_integrity` finds Missing Scripts, dangling guids and broken UnityEvent bindings that `unity vcs hooks` does not. Binary and unparsable assets are listed as `skipped` / `unknown`; `Error` is only reported with `exact` confidence.
- `nexus.asset_impact` `level: "editor"` (CLI `--level editor`) adds an `editor` section with what Unity actually loads (Layer B): effective field values per prefab, Prefab Variant and nested instance tagged `component`, `prefab_modification` or `inherited`; UnityEvent bindings checked against the target's real type; AnimationClip curve bindings; and Editor-side integrity findings (`missing_script`, `broken_unityevent`, `serialize_reference_missing_type`, `missing_animated_property`). It never opens a scene or marks anything dirty: scenes that are not loaded are listed under `editor.unknown` as `scene_not_loaded_for_editor_validation`, and while the Editor compiles or reloads `editor.available` is `false`. `level: "auto"` runs that check only for assets the static scan left `unknown` or matched without `exact` confidence. The default `level: "static"` is unchanged. MCP: `unity_search_manager` (`references`, `impact`) and `unity_lint_project` (`scope: "assets"`) forward `level`.
- `nexus.asset_impact` takes `results` (CLI `--results`): `auto` (default), `summary` or `full`. Results with more than 50 entries now come back as a summary by default: each list keeps its first 10 entries, and a new `<list>_by_asset` lists every asset with its entry count, evidence lines and values. `unique_values` keep 3 locations each and the one-line `summary` stops at 300 characters. On a 300-asset project this cuts `analyze_change_impact rename_field` from 107 KB to 28 KB and `find_references` from 83 KB to 36 KB; pass `results: "full"` for every entry. Results with 50 entries or fewer are unchanged apart from the new `results: "full"` marker. MCP: `unity_search_manager` and `unity_lint_project` forward `results`.
- `analyze_change_impact rename_field` on a field that already has `[FormerlySerializedAs("old")]` now recommends keeping `[FormerlySerializedAs("old")]`, the key actually stored. It used to suggest the field's current name.
- `nexus.asset_impact` field queries follow `[FormerlySerializedAs]`: after a rename, `find_references` on the new name returns values still stored under the old name, marked `serialized_as`, and `csharp_default` resolves when attributes sit on the declaration line.
- Raw `find_references` accepts `symbol: {kind, type, name}` and then returns the `nexus.asset_impact` envelope. The target mode is unchanged.
- MCP bridge: `unity_search_manager` `references` accepts `symbol` (or `kind`/`type`/`name`) for the static scan, and the new `impact` strategy runs `analyze_change_impact`; `unity_lint_project` takes `scope: "assets"` for the asset integrity check.

### Changed
- **Breaking (Unity CLI):** with `com.unity.pipeline` 1.0.0 or newer, the Nexus Pipeline commands move into the `nexus` group: `unity command nexus project_map`, `unity command nexus group_compile_errors`, `unity command nexus capture_game_view`. The global `nexus_*` names remain on older Pipeline versions. HTTP and MCP names are unchanged.
- **Breaking (Unity CLI):** Pipeline CLI flags are kebab-case on every Pipeline version: `--max-logs`, `--max-dimension`, `--instance-id`, `--request-id`. HTTP/MCP keys stay snake_case.
- `nexus.capture_game_view` takes the image encoding as `encoding` (`jpg` or `png`). HTTP still accepts the deprecated `format` key when `encoding` is absent, and `max_long_edge` when `max_dimension` is absent. `list_tools` advertises `encoding`.
- On Pipeline 1.0.0 or newer, the Nexus commands declare `CommandEffect.ReadOnly`, so `unity command` and MCP clients see them as read-only.
- `get_server_status.runtime.legacy` no longer reports the stale `1.0.0-beta.10` Unity CLI observation. The `unity_cli_stable` gate passes with `not_probed_in_editor (1.0.x GA released upstream)`, `runtime.unity_cli.prerelease` and `stable_1_0_or_newer` are `null` (the Editor never runs the `unity` executable), and `requires` lists only the remaining prerequisites. Legacy HTTP stays supported and `deprecated` stays `false`.
- **Breaking for large scenes:** `dump_scene_graph` and `compact_scene_snapshot` return at most 200 nodes by default (depth-first). Results add `node_count` and `truncated`, and a `hint` when truncated. Pass `max_nodes: 0` for the previous unlimited output.
- **Breaking for scripts that read the answer:** `toggle_play_mode` and the bridge action `play` no longer return `status: "Success"` with the `is_playing` value from before the switch. They return `Entering`, `Exiting` or `AlreadyInState`, with `requested`, `transition` and a `note` that names the call to wait with. Play is refused with a clear message when the project has compile errors. The bridge actions `play` and `pause` return an error when `state` is missing. A raw call with `value: null` toggles instead of failing.
- The MCP schema of `unity_dump_scene_graph` now lists the existing `compact` flag and the new `max_nodes`.
- Docs: the manual setup uses the deployed `nexus_unity_bridge.py` in the project root; the documented path inside `Packages/` does not exist for a Git install. README and `DOCUMENTATION.MD` name the Python MCP bridge as the main interface and `com.unity.pipeline` as optional. `SECURITY.md` has a section "Trust Model" and lists versions older than 1.5 as unsupported.
- The declared minimum Unity version is now `6000.3`; it was `6000.0`. Nexus Unity 1.6.2 does not compile on Unity 6000.0, because the type `EntityId` does not exist there. Unity 6000.1 and 6000.2 were not tested. Tested on 6000.3.16f1 and 6000.4.3f1. Unity 6000.6 and newer are not supported yet.

### Fixed
- `nexus.asset_impact` with `level: "auto"` no longer returns an `editor` section with `available: false` while Unity compiles or imports when no asset needs the Editor check.
- The MCP bridge now exits when its stdout pipe is closed (`BrokenPipeError`) instead of staying alive after the parent can no longer read responses (#131).
- `read_logs` no longer returns each main-thread message twice. The same `count` now gives about twice as many different messages, compile errors are listed once in `refresh_assets`, `unity_write_and_compile` and `nexus.group_compile_errors`, and `Count` in structured results is the real number of equal messages in a row.
- Nexus no longer switches on *Run In Background* in your project settings. Up to 1.6.2 it did so at every script reload, and the next *Save Project* wrote `runInBackground: 1` into `ProjectSettings/ProjectSettings.asset`. The setting is now on only while Play Mode runs, so that a game keeps running behind another app; when Play stops, your project's own value comes back. Nexus does not change an existing file back, because it cannot know which value you wanted. To see whether and when yours changed: `git log -p -G"runInBackground" -- ProjectSettings/ProjectSettings.asset`.
- Package development no longer assumes the package is embedded at `Assets/NexusUnity`. With a local `file:` install, `unity_lint_project` audits the package itself, the MCP bridge reads the auth token from `NEXUS_UNITY_PROJECT_ROOT/Library` when set, and the EditMode tests locate package sources through `PackageInfo`.
- `unity_editor_controller` `run_tests_wait` no longer fails with `Unity Server unreachable` partway through a run. The package EditMode tests stop and restart the server, so polling briefly lost the connection and returned that error. The bridge now keeps polling until results appear or `timeout_seconds` ends; a timeout reports the last connection error as `last_error`.
- `com.unity.pipeline` versions with any SemVer pre-release suffix (for example `1.0.0-pre.1`) now count as pre-release. Before, only `exp`, `preview`, `alpha`, and `beta` did.
- Removed the `CS0618` warning for `EditorUtility.InstanceIDToObject` in capture target resolution on Unity 6000.3+.
- `nexus.capture_game_view` rejects an unsupported encoding with `Unsupported capture encoding. Use jpg or png.` instead of `Unsupported capture format.`
- `scripts/stabilize-pipeline-capture.py` and `scripts/stabilize-domain-reload.py` work again: they read the `{ok, data, error, meta}` envelope, use `--encoding` and other named flags, and call the grouped `nexus` / `script recompile` commands on Pipeline 1.0.0+ (shared helper `scripts/_unity_cli.py`).
- Package EditMode `ServerPortTests` failed when another Unity project's Nexus server owned the default port and Pipeline 1.0.0 was the selected runtime (the server correctly stays stopped then). The tests now start the server on their own free loopback port. `Start_WithPort0_AssignsDynamicPort` is renamed `Start_OnFreeLoopbackPort_BindsThatPort`, because the port setting never resolves to 0.
- `unity command ... --encoding png` now switches the capture to PNG. The old `--format png` flag never reached Nexus, because Pipeline 1.0.0 reserves `--format` for its own output format.
- A server started right after a stop no longer reports `Stopped` while it is listening. The accept loop of the previous server could end late and overwrite the new state.

## [1.6.2] - 2026-11-17

Hotfix for Claude clients. No API or behavior changes beyond the fix below.

### Fixed
- Claude Code and other Claude clients saw the nine manager tools (`unity_scene_manager`, `unity_hierarchy_manager`, `unity_component_manager`, `unity_search_manager`, `unity_asset_manager`, `unity_editor_controller`, `unity_ui_automation`, `unity_wait`, `unity_playerprefs_manager`) with no parameters, so every call failed with `Invalid action: None`. Their input schemas used `oneOf` at the top level, which Claude's tool API does not accept. `tools/list` now advertises one flat object schema per tool: all parameters, the action key as a required `enum`, and each action's required parameters in its description. Routing and per-action validation are unchanged.

## [1.6.1] - 2026-11-17

This release ships the work previously tracked as the `1.7.0` development line: canonical `nexus.*` commands with one response envelope, Capture V2, optional Unity Pipeline support, reliable Editor readiness, and fixes that keep AI clients connected to the server.

### Upgrade notes
- After updating the package, run `Auto Setup` again for each AI client in `Window > Nexus Unity > Integrations`, then reload the client (`/mcp` in Claude Code). This redeploys the project-root bridge, which older setups copied once and never updated.
- Remove any global `nexus-unity` MCP entry (for example in `claude_desktop_config.json`) that points to another project's bridge. Prefer the project-scoped config that Auto Setup writes.
- `nexus.capture_game_view` returns JPEG at a 768 px longest edge by default. Pass `format: "png"` or `max_dimension: 0` for the previous output. Legacy `capture_game_view_screenshot` is unchanged.
- C# callers of `NexusCommandEnvelope.Failure` must build the error with `NexusCommandError.Create`. The JSON on the wire is unchanged.
- Package EditMode tests moved from `Tests~/Editor` to `Tests/Editor`. Add the package to `testables` in `Packages/manifest.json` to run them.

### Known issues
- With `com.unity.pipeline` 1.0.0, the Pipeline CLI rejects `--format` for `nexus_capture_game_view` before Nexus receives it. Omit the flag (JPEG is the default) or call the command through the MCP bridge or HTTP.
- Stopping the server from `Window > Nexus Unity` also turns off auto-start for later editor sessions. Click `Start Server` again to turn it back on.

### Added
- Canonical Nexus commands `nexus.project_map`, `nexus.group_compile_errors`, and `nexus.capture_game_view` (HTTP aliases `nexus_*`) share one handler and description each. When `com.unity.pipeline` is installed, optional `[CliCommand]` wrappers in `UnityMCP.Editor.Pipeline` project the same handlers; Pipeline is not a package dependency.
- Runtime setting `legacy` / `pipeline` / `auto` (default `auto`). `auto` prefers Unity Pipeline on eligible installs (Unity 6000, Pipeline package, registered Nexus commands, healthy session) and Legacy otherwise. Explicit `legacy` forces HTTP immediately. HTTP remains the fallback and is not removed.
- Published a Legacy HTTP sunset timeline: Legacy remains fully supported. Removal is not scheduled until Unity CLI 1.0 stable, non-experimental `com.unity.pipeline`, and one Nexus stable release after Pipeline-primary `auto`. `get_server_status.runtime.legacy` reports that ledger.

### Changed
- CI moved fully to CI Scope: the repository has no CI workflow, `.ci-scope.json`, `.code-linter.json` or `.ruff.toml`; rules, limits and exceptions live on the CI Scope website and the pinned gates in `ci-gates`. Removed the old in-repo gate machinery: `tools~/NexusQualityGate*` (Roslyn and Ollama review), `.unity-quality-gate.json`, the `.githooks/pre-push` hook, the `Validate package`, `Unity quality gate` and `Approve external PR` workflows, and the `--quality-ai` / `--checklist-ai` modes of `scripts/prepush-validate.sh`. Python uses the ci-gates strict ruff config. Unity compile and EditMode tests are not in the CI check; run them locally.
- C# envelope API: `NexusCommandEnvelope.Failure(NexusCommandError, data, requestId, ms, stackSource)` takes an error built with `NexusCommandError.Create(code, message, retryable, hint, outcome)` instead of nine loose arguments, and `NexusCommandEnvelope.InvalidArgument(message, requestId, ms)` builds the common non-retryable rejection. `CaptureGameViewCommand.ExecuteFromCli` takes one `CaptureCliArguments` object. Wire JSON is unchanged.
- Quality gates check the package code without blanket waivers: Python bridge code passes the ci-gates strict ruff config (blind `except Exception` handlers narrowed or logged), and `Tests/` and `Editor/tests/` are scanned too.
- Python bridge tests run with `unittest discover -s Editor/tests -t Editor` and no longer edit `sys.path` per module.
- `nexus.capture_game_view` (aliases `nexus_look` and `nexus.look`) defaults to JPEG and a 768 px longest edge. Pass `max_dimension` 1024 to opt in, or 0 for the previous unconstrained size. `view:"scene"` frames a target in the Scene View and restores the camera pose. `target` or `instance_id` crops a Game View capture to that object. `delivery:"file"` writes one image under the project `Temp/NexusCapture` directory and omits Base64. The response never includes both PNG and JPEG. Legacy `capture_game_view_screenshot` stays PNG and full-size.
- Pipeline `[CliCommand]` parameters for `nexus_project_map`, `nexus_group_compile_errors`, and `nexus_capture_game_view` are locked to the canonical descriptor: same name, description, JSON type, order, and default. An EditMode test fails if one side adds, removes, or retargets a parameter. `list_tools` schemas are unchanged and still omit CLI default fields. `nexus_look` stays an unlisted alias, not a fourth command.
- Canonical commands `nexus.project_map`, `nexus.group_compile_errors`, and `nexus.capture_game_view` (and their `nexus_*` aliases) return one envelope: `{ok, data, error, meta}`. `meta.request_id` echoes a string `request_id`. `meta.gen` is the editor session generation. `meta.mode` is the effective runtime (`legacy` or `pipeline`). Domain failures use stable codes (`invalid_argument`, `unavailable`, `busy`, `timeout`, `capture_failed`, `partial`, `editor_not_ready`, `internal`) inside the JSON-RPC `result`. A caller-supplied unknown mutation outcome is never retryable. Stack traces are included only when `NEXUS_DEBUG` is set. Pipeline `[CliCommand]`s return that same envelope. `nexus.capture_game_view` still returns `Task` so Pipeline can await GPU completion. Legacy raw responses, including `capture_game_view_screenshot`, are unchanged.
- Package EditMode tests live under a single `Tests/Editor` suite (guarded by `UNITY_INCLUDE_TESTS`, so consumers only compile it when the test framework is installed and the package is listed in their `Packages/manifest.json` `testables`). Historical `Tests~/Editor` was merged into that suite and removed. The test asmdef uses Unity's `overrideReferences` + `Newtonsoft.Json.dll` / `nunit.framework.dll`.
- Runtime `get_server_status` now returns a main-thread-published snapshot. Requested mode is cached so the HTTP listener does not read EditorPrefs off-thread.
- Inspector/window screenshots use `EditorWindowPixelCapture` (ReadPixels). Game View remains Capture V2 DriverOwnedReadback only.
- Extracted Game View capture into a transport-independent Capture V2 gateway (`ICaptureGateway`) using `AsyncGPUReadback.Request` plus `GetData<byte>()` (DriverOwnedReadback). Legacy `capture_game_view_screenshot` keeps its structured PNG JSON schema by default and now accepts optional `format`, `quality` / `jpeg_quality`, `width`, `height`, `max_long_edge`, and `include_telemetry` parameters. Canonical `nexus.capture_game_view` uses that same gateway with a JPEG default matching the hybrid proof of concept.
- Pipeline `[CliCommand]` Game View capture now returns `Task<NexusCaptureResult>` so Unity Pipeline can await GPU completion off the main thread. Production capture never calls `WaitForCompletion` or `.GetResult()` on the Unity main thread.
- `list_tools` can filter by profile (`core`, `visual`, `scene`, `compat`). Canonical ids are advertised once; transport aliases remain dispatchable.
- Pipeline health probing validates session PID liveness and Unity-like process identity, caches last-healthy state across domain reload, and reports `runtime.unity_cli` / `runtime.pipeline.detected|experimental|supported` without shelling out to the Unity CLI.

### Fixed
- Running the package EditMode tests no longer leaves the editor without a Nexus server. `ServerPortTests` stops the live server, and `MCPServer.Stop()` also turns off auto-start, so after a test run nothing listened on 8081 until someone clicked `Start Server`. A test setup fixture now restarts the server if it was running before the tests.
- The bridge finds `Library/NexusUnityAuthToken.txt` from any working directory by also searching the folders above the bridge script, so a client that starts the bridge outside the project root no longer gets HTTP 401 with a stale configured token.
- The bridge no longer writes a full traceback to stderr for every failed call. Readiness polling during a domain reload hits network errors twice a second, and the traceback flood filled the stderr pipe of a client that does not read it, which blocked the bridge inside a call (`apply_code_change` hung for 35 minutes in the live harness). Network errors now log one line; unexpected errors keep the traceback.
- When nothing listens on the server port, the bridge error now names the URL and says to open the project and click `Start Server` in `Window > Nexus Unity`, instead of only `Unity Server unreachable`.
- `unity_component_manager` `set_property` sent `property_name: "m_Name"` for every call, renaming the object instead of setting the requested property. It now forwards `property_name` and `value`.
- `nexus.capture_game_view` with an unsupported `format` (for example `bmp`) returned a JSON-RPC `-32000` error. It now returns an `invalid_argument` envelope and does not capture.
- Optional Pipeline commands compile on `com.unity.pipeline` 0.7 and 0.8. 0.8 moved `CliCommandAttribute` and `CliArgAttribute` into assembly `Unity.Pipeline.Attributes` without a type forwarder. `UnityMCP.Editor.Pipeline` references that assembly beside `Unity.Pipeline`, which still contains the attributes on 0.7.
- A script write that arrives while another compile is in flight stays not-ready through that older reload, then refreshes again. Play Mode transition frames do not count as quiet ticks. On macOS, script refresh waits until the Editor is focused or 15 seconds have passed. Failed-compile detection reads `scriptCompilationFailed` on the following editor tick.
- Editor readiness now uses one predicate for `get_server_status`, `initialize`, `wait_for_ready`, and idle waits. `compile_epoch` and `reload_epoch` persist in `SessionState` across domain reload. A script write that compiles successfully stays not-ready until `reload_epoch` advances, including the gap after compilation finishes and before the domain reload. A failed compile settles only after the editor is quiet. Pending asset refresh and Play Mode transitions stay not-ready until that cycle finishes. `wait_for_editor_idle` returns `ready`, `epoch`, and `reason`, and returns `Reloading` instead of blocking through a domain reload. `unity_wait` compilation re-polls `is_editor_idle` after a dropped connection and does not treat an early idle flag, or a missing epoch, as success. Legacy `status` and `is_idle` fields remain. `wait_for_ready` still returns a boolean.
- Security: unauthenticated HTTP requests could bypass auth by containing `get_server_status` or `shutdown_server` anywhere in the body; only the actual JSON-RPC `method` is exempt now.
- Capture: readback timeouts no longer busy-loop or poll forever, encode failures no longer wedge the capture gate, the Game View wait resumes on the main thread, and capture size is capped at 8192 per edge.
- Runtime: Pipeline health probe retries and re-runs when the runtime mode changes; the Unity version gate accepts 6000 and newer.
- `batch_execute` reports async capture methods with a clear error; `find_objects` also matches the literal name; `list_tools` accepts array params.
- Game View, Inspector, and UI window screenshots use Unity in-engine render textures and VisualElement captures instead of macOS `screencapture`. Targeted Inspector captures (`instance_id`) rebuild the editor tracker first, MSAA render textures are resolved, and the screen-pixel fallback is skipped while Unity is not the active application, so the desktop behind it is never read.

## [1.6.0] - 2026-08-23
### Security
- Sanitize and redact sensitive exception messages in tool usage stats (`get_tool_usage_stats` and `RecordToolUsage`), replacing absolute filesystem paths, user directories, and multiline frames with generic placeholders and safe truncated summaries, and exposing `last_error_type` (#142).
- Require explicit confirmation (`confirm: true`) for `delete_asset`, enforce `AssetDatabase.MoveAssetToTrash` for OS trash recovery, and block creation, modification, moving, or deletion of `ProjectSettings/` and `Packages/` paths across all asset tools (#140).
- Hardened external PR replay workflow (`approve-external-pr.yml`) with an in-workflow actor authorization gate and a PR content security pre-scan to prevent unauthorized execution and flag critical CI modifications on self-hosted runners (#144).
- The content pre-scan now blocks the replay when a PR touches `.github/workflows/*`, `.githooks/*`, or `scripts/*`, requiring the maintainer to re-run with `acknowledge_critical_files: true` after reviewing the diff, instead of only logging a warning (#144).

### Changed
- Consolidated duplicate internal Ollama-review and serialized-property write helpers.

### Fixed
- Add traversal depth and element/result bounds to UI Toolkit hierarchy serialization and element queries (`ui_get_hierarchy`, `ui_query_elements`, and `ui_capture_window_snapshot`), preventing editor stalls and payload bloat on complex UI windows, with `children_truncated` and `truncated` markers on partial hierarchy responses (#126).
- Dispatch WebSocket request handling asynchronously in `Task.Run`, ensuring `ServerLoop` remains non-blocking for concurrent HTTP JSON-RPC requests and new connections (#129).
- `EditorApplication.update` subscription for `HandlePostCompileFocusReturn` is now idempotent (unsubscribes before subscribing), preventing stacked duplicate frame handlers on repeated initialization or domain reloads (#138).
- `ListPlayerPrefs` now uses `ProcessStartInfo.ArgumentList` and timeout guards for macOS `defaults read` execution, preventing process hangs, alongside regex unhashing for Windows registry keys, Linux XML prefs support, and double-default type verification (#143).
- Persist authentication tokens across Unity Editor process restarts in Library token file, preventing persistent HTTP 401 Unauthorized errors for external MCP CLI integrations after restarting Unity (#166).
- `get_scene_dependencies` now uses `enterChildren = false` after the initial property iteration step, preventing deep recursive traversal into child properties and eliminating duplicated dependency references (#71).
- `find_objects` now safely constructs name search regexes with a 100ms match timeout and falls back gracefully to literal substring search on invalid regex patterns or match timeouts (#119).
- Restrict type resolution (`FindType`) to user project assemblies and standard public `UnityEngine` assemblies, disallow internal system/editor assemblies and namespaces, and enforce strict type allowlist constraints for component and ScriptableObject creation/inspection tools (#139).
- Resolve symlinks and directory junctions to their real filesystem targets in `ValidatePath` before checking project boundaries to prevent path traversal.
- Reject abstract ScriptableObject types before calling `CreateInstance` in `create_scriptable_object_asset` and `list_fields_for_type`.
- `TriggerSafeAssetRefresh` callback is now tracked to prevent callback leaks, duplicate refresh hooks, and memory leaks across assembly reload/shutdown boundaries, with a fail-safe 15-second timeout guard.
- `run_tests` now reports `Submitted` rather than `Success` after Unity accepts its asynchronous request, and `run_tests_wait` now returns rejected submissions immediately instead of polling until timeout.
- Auto Setup now reports a clear refresh-and-retry message if a client is unavailable after the integration list is regenerated, instead of throwing an exception.

## [1.5.0] - 2026-07-12

### Changed
- Relicensed Nexus Unity from `GPL-3.0-only` to the `MIT` license to remove copyleft friction for commercial Unity studios. All prior contributors consented to the relicense.

### Fixed
- Updated Claude Code and Gemini CLI setup commands for their current option ordering and explicit project-scoped stdio registration; Gemini setup no longer bypasses tool approvals with `--trust`.
- Antigravity setup now writes its workspace configuration to `.agents/mcp_config.json` instead of the legacy global Gemini config path.
- Cline setup now writes its shared MCP settings to `~/.cline/data/settings/cline_mcp_settings.json` instead of the retired VS Code extension storage path.
- Claude Code setup now skips the CLI add command when removal of a stale project registration fails, logs the actionable failure, and falls back directly to `.mcp.json`.
- The local HTTP/WebSocket control plane now requires a per-session auth token before JSON-RPC dispatch; generated MCP configs pass the token through the Python bridge.
- `add_component` now returns a clear `GameObject not found` error for stale instance IDs instead of throwing a raw Unity null reference.
- `batch_execute` now caps batches at 50 requests and rejects nested batch execution.
- `create_primitive` now validates parent, transform, and material inputs before creating the GameObject, and Vector3 inputs accept `[x, y, z]` arrays as well as `{x, y, z}` objects.
- `get_game_object` now returns transform state and a compact component list so agents can verify basic write operations with the cheap read-back call.
- Script writes now keep readiness probes in a busy/importing state while the scheduled asset refresh is pending, avoiding premature follow-up write calls during Unity domain reload.
- Script-writing RPC methods now require `confirm: true` before creating or overwriting `.cs` files and triggering Unity compilation.
- MCP bridge static resources can now be read through `resources/read` after discovery through `resources/list`.
- Play mode transitions now keep readiness probes busy so agents do not issue follow-up writes while Unity is still entering or exiting Play Mode.
- `delete_player_pref` now rejects missing or empty keys, and only clears all PlayerPrefs when called with `key: "all"` and `confirm: true`.
- Invalid `NEXUS_UNITY_TIMEOUT_SECONDS` values now fall back to the default bridge timeout instead of crashing the Python bridge at import time.
- Python bridge type helpers no longer require Python 3.11-only typing features.
- Path security tests now exercise JSON-RPC traversal rejection for representative file and asset tools.
- `get_test_results` now reads messages only from scoped NUnit result nodes and falls back to the test result instead of unrelated nested messages.
- `unity_scene_manager` schema aliases now preserve action-specific required parameters.
- Fast-path health JSON-RPC methods now use cached editor state instead of direct Unity API reads on the listener thread.
- MCP CLI installers now pass executable paths and project paths as process arguments instead of shell command strings.

## [1.4.2] - 2026-06-13

### Added
- Added Python unit coverage for MCP bridge schema shape and type expectations.

### Changed
- Expanded the `unity_hierarchy_manager` MCP schema into per-action shapes with clearer required parameters and aliases.
- Refined Python MCP bridge routing with shared JSON-RPC payload types and more structured handler code.
- Added a repository mailmap entry for `air17` so local Git contributor reports resolve historical `air17@github.com` commits to the GitHub account's canonical no-reply identity.

### Fixed
- Removed direct Unity Project Auditor package dependencies and made Unity Project Auditor execution optional, so clean installs avoid duplicate immutable `.meta` GUID warnings and `Could not find any registered modules` Console spam.
- Fixed bridge-side compilation wait timeout handling after asset refresh and tightened test-result polling payload handling.

## [1.4.1] - 2026-06-12

### Fixed
- Added the missing folder `.meta` files for `docs/`, `docs/assets/`, and `Editor/tests/`. These folders were published without their folder-level metas, so a fresh package install logged "no meta file ... will be ignored" warnings and skipped the folders.
- Hardened the pre-push `.meta` pairing check to validate the git-tracked tree instead of the on-disk working directory (Unity auto-generates metas locally, which masked the missing committed metas) and to require a tracked `.meta` for every imported folder, not just files.

## [1.4.0] - 2026-06-11

### Added
- Claude Code integration card that registers `nexus-unity` in a project-root `.mcp.json`, using the `claude` CLI at project scope when available and falling back to writing the file directly. This is separate from the existing Claude Desktop card.
- Dedicated Python bridge unit tests for routing, compilation/test-result polling helpers, transport config, and JSON-RPC payload construction.
- `Python unit tests` GitHub Actions job that runs the bridge unit test suite after static validation.
- Maintainer-dispatched external PR replay workflow that can copy a reviewed fork PR to a trusted `trusted/pr-N` branch for CI reruns.

### Changed
- Python MCP bridge internals now split logging and HTTP transport helpers into `nexus_bridge/_logging.py` and `nexus_bridge/_transport.py`, with stronger type hints, module documentation, and reusable transport configuration.
- Bridge CLI mode now uses `argparse`, validates `key=value` arguments, and parses JSON-looking values before routing direct tool calls.
- MCP bridge tool schemas now include clearer per-action descriptions and static resource metadata for `resources/list`.
- `Validate package` now warns for external fork pull requests and continues the CI pipeline instead of blocking before checkout; maintainers can still use the trusted-branch replay workflow when they want an internal CI branch.
- Local static/pre-push validation now runs the Python bridge unit test suite after compiling the bridge.
- The bridge log level is configurable with `NEXUS_UNITY_LOG_LEVEL`.

### Fixed
- Claude Desktop auto setup on macOS now writes `~/Library/Application Support/Claude/claude_desktop_config.json` instead of the XDG `~/.config/Claude` path, which the macOS app does not read (`SpecialFolder.ApplicationData` resolves to `~/.config` under Mono).
- CLI client detection (Codex, Gemini, Antigravity, Claude Code) now resolves executables with `where` on Windows instead of always failing, which previously left Gemini and Antigravity `Auto Setup` disabled on Windows even when installed.
- Generated MCP configs resolve the Python interpreter as `python3`, then `python`, then the Windows `py` launcher, instead of hardcoding `python3`, so the bridge launches on Windows hosts without a `python3` alias.
- Invalid `NEXUS_UNITY_PORT` values are ignored cleanly so the bridge can fall back to a positional port argument or the default port.

## [1.3.0] - 2026-06-05

### Added
- Integration cards now detect stale project-root MCP bridge deployments and client configs that point at a different Unity project.

### Changed
- The Server tab bridge summary now shows the deployed bridge version and flags package/deployed bridge mismatches.
- Integration setup success messages now explicitly tell users to restart the affected MCP client session after redeploying the bridge.

### Fixed
- Unity 6.3 editor compilation now works again by guarding Unity 6.4-only `EntityId` hierarchy event and serialized object-reference APIs behind 6.4+ fallbacks.

## [1.2.0] - 2026-05-31

### Added
- GitHub funding metadata now configures the repository Sponsor button for `Daliys`.
- MCP manager aliases for common raw-style action names such as `list_scenes`, `create_scene`, `create_gameobject`, `rename`, and tool-usage diagnostics.
- Scene-building manager support for primitive name, parent, transform, material path, object rename, transform updates, and `create_hierarchy` passthrough.
- Material creation support for visible base color and emission color fields.
- Local-Ollama pull request checklist review through `NexusQualityGate --checklist-ai`, with one AI verdict per checklist item and explicit next-action output for failures.

### Changed
- `Validate package` now runs entirely on the maintainer self-hosted Mac runner with the `nexus-unity-ci` label instead of GitHub-hosted runners.
- CI now uses workflow-level `concurrency.queue: max` so trusted runs queue on the local runner instead of being canceled or running in parallel.
- Public contribution docs now describe the trusted-branch replay policy for external fork pull requests before full local CI can execute candidate code.
- Unity package validation now performs a local package smoke import with Unity `6000.4.3f1` instead of the previous optional GitHub-hosted EditMode test job.
- Unity package smoke now generates a dedicated EditMode smoke test assembly in the temporary project so package resolution and editor bridge compilation are verified during CI.
- Manager invalid-action errors now include valid action names to make AI recovery deterministic.
- `create_scene` can create or reopen a scene directly at a provided asset path.
- `set_transform` now updates rotation and scale as well as position.
- The required `Documentation quality AI` CI job now validates both XML documentation quality and pull request checklist evidence while preserving the existing required status-check name.

### Fixed
- `write_file` and `write_files_batch` now create missing parent directories after path validation.

## [1.1.2] - 2026-05-23

### Fixed
- Fixed clean Unity Package Manager installs by moving package-internal Unity test sources into `Tests~/` so user projects do not compile NUnit-dependent test files during normal package import.
- Added the required `com.unity.inputsystem` package dependency for input simulation tools that compile against `UnityEngine.InputSystem`.

### Changed
- Packaging docs now treat all Unity-ignored `~` folders as no-`.meta` areas, including `tools~/` and `Tests~/`.
- Optional agent tooling smoke now validates live UI/tool routing directly instead of depending on package-internal Unity test sources.
- README release notes now direct users from `v1.1.0` and `v1.1.1` to the superseding `#v1.1.2` install pin.

## [1.1.1] - 2026-05-23

### Fixed
- Fixed Unity Package Manager installs by adding an auto-referenced `UnityMCP.Runtime` assembly definition for runtime APIs used by editor code.
- Removed Unity `.meta` files from the ignored `tools~/` validation tooling folder so immutable PackageCache imports no longer report orphan `tools~.meta` assets.

### Changed
- Package validation now ignores Unity-ignored `~` folders for `.meta` pairing and fails if `.meta` files under those folders are tracked again.
- README release notes now tell `v1.1.0` users to update pinned installs to `#v1.1.1` and clear the stale PackageCache entry if Unity keeps old import errors.

## [1.1.0] - 2026-05-23

### Added
- Roslyn-based `NexusQualityGate` for contributor CI, covering XML documentation quality, file size limits, method size warnings/failures, and local test coverage.
- Required self-hosted Ollama documentation review workflow using the `nexus-doc-ai` runner label and serialized GitHub Actions concurrency.
- GitHub issue templates, pull request template, static validation workflow, and code of conduct for public community maintenance.
- README badges and reproducible install URL pinned to `v1.1.0`.
- A single `Window > Nexus Unity` menu entry that opens the main Nexus Unity window.
- Tracked optional fast pre-push hook and installer for contributor local validation.
- Development versioning policy: keep unreleased development on the latest public package version and record user-visible work under `[Unreleased]` until release preparation.
- Public API stress-audit documentation covering raw `list_tools` validation, MCP bridge catalog validation, disposable mutation namespaces, and cleanup expectations.
- Contributor branch policy documentation: public pull requests target `development`; `main` is release-only.
- Pull request target policy workflow for enforcing contributor PRs to `development` and release PRs to `main`.
- UI Toolkit regression tests for the Nexus Unity editor windows.
- MCP integration config generator for Codex TOML, JSON-style MCP clients, VS Code-compatible `servers` config, Cursor, Windsurf, Claude Desktop, and generic copy/paste setup.
- Editor tests for integration config generation and responsive integration hub controls.
- Raw agent diagnostics: `get_test_results`, `get_tool_usage_stats`, `ui_get_window_rect`, and `ui_set_window_rect`.
- Bridge actions for `unity_editor_controller` test polling/server state/asset refresh and `unity_ui_automation` window rect/layout QA.
- Window snapshot diagnostics through raw `ui_capture_window_snapshot` and `unity_ui_automation` `capture_window_snapshot`.
- Scoped tool usage reset via raw `reset_tool_usage_stats`.
- Optional `scripts/agent-tooling-smoke.py` for focused local agent tooling verification.
- Console logging settings for Nexus Unity service messages, available in the main `Settings` tab and `Edit > Project Settings > Nexus Unity`.

### Changed
- Public XML documentation now describes the Unity Editor, filesystem, process, serialization, and UI side effects that the AI review gate expects on editor-facing APIs.
- The AI documentation review now uses Ollama JSON mode and a pragmatic rubric cache version so stale or over-strict model verdicts are not reused after rubric updates.
- AI documentation validation now passes a short Ollama keep-alive and explicitly unloads the local model after each review to avoid leaving large models resident between CI jobs.
- Static package validation now runs the deterministic Nexus quality gate and its local test harness.
- Contributor docs now define useful XML documentation expectations and local commands for deterministic and AI-backed documentation review.
- Consolidated API verification, project audit, test window, and Codex link test actions into the main Nexus Unity window instead of exposing separate Unity submenu entries.
- The package validation workflow now reuses the local static validator and includes an optional Unity EditMode test job when a Unity license secret is configured.
- The local pre-push hook now runs a sub-minute quick gate by default; full Python integration validation is opt-in with `scripts/prepush-validate.sh --integration`.
- Validation now runs on both `main` and `development` and documents that direct pushes to protected branches are blocked for everyone.
- Rebuilt Nexus Unity editor windows with compact UI Toolkit layouts, responsive wrapping, minimum usable bounds, and named automation elements.
- Reworked the main Nexus Unity window around user-facing `Server`, `Integrations`, and `Resources` tabs; test/internal actions now live under collapsed `Advanced / Diagnostics`.
- Integration setup is now card-based with status, auto setup, copy config, and config-location actions instead of a row of ambiguous CLI buttons.
- Wide editor layouts now keep server and bridge blocks stacked while stretching their internal action rows cleanly.
- Nexus Unity internal logs now default to important Console messages only, with `All` and `Custom` modes for verbose diagnostics.
- The quick pre-push validator now supports `NEXUS_UNITY_HOOK_LIVE=auto|required|off`, retries transient live-smoke failures, and prints validation timing.
- `unity_editor_controller` can run tests and wait for results through bridge-side polling instead of blocking the Unity main thread.
- `unity_ui_automation` now forwards `deep` hierarchy reads and `class_name` queries through the MCP bridge.
- The Python MCP bridge now supports `NEXUS_UNITY_URL`, `NEXUS_UNITY_PORT`, and `NEXUS_UNITY_TIMEOUT_SECONDS`, and avoids writing Python bytecode caches.
- Raw API schemas now document `update_component`'s preferred `properties` payload, keep its legacy `json_data` payload compatible, and expose `invoke_method.arguments` as a valid array schema.
- `create_material` now accepts an optional explicit asset `path`, allowing stress tests and automation to keep generated materials isolated.
- Public docs now identify `unity_write_and_compile` as the supported code-edit macro and treat old `unity_apply_code_change` wording as stale.

### Fixed
- `click_object_in_game` now honors `instance_id` as documented instead of only accepting hierarchy paths.
- Existing Codex and Claude Desktop config files are backed up before Nexus Unity updates their MCP server entries.

### Removed
- Removed orphan `Runtime/Tests.meta` file from the public package.
- Removed the default `runtime_trace.txt` diagnostic write from runtime log capture.

## [1.0.0] - 2026-05-18

### Added
- First public open source release for `com.forkhorizon.nexus.unity`.
- Raw HTTP JSON-RPC API with 111 Unity Editor tools discoverable through `list_tools`.
- Consolidated MCP bridge API with 14 `unity_` manager and macro tools for AI clients.
- Modular Python bridge package under `nexus_bridge/`.
- `unity_write_and_compile` macro for write, wait, and compiler-feedback workflows.
- Editor tests for path security, port behavior, manager routing, raw registry consistency, and bridge contract consistency.
- Release-readiness docs: `SECURITY.md`, `CONTRIBUTING.md`, and `RELEASE.md`.
- `GPL-3.0-only` license.

### Changed
- Public repository target is `https://github.com/ForkHorizon/NexusUnity.git`.
- Public documentation now treats Nexus Unity as a standalone open source package.
- The Unity installer deploys both `nexus_unity_bridge.py` and the required `nexus_bridge/` module to the project root.
- Package version, server version, bridge version, and public docs now use `1.0.0`.
- Package metadata now includes public repository, documentation, changelog, and license URLs.

### Removed
- Removed generated Graphify cache files from the package repo.
- Removed tracked `.jules/`, `.DS_Store`, Python bytecode, and local validation artifacts from public package contents.
- Experimental native bridge artifacts are not included in the public release.

## Pre-public History

Earlier internal builds used `2.x` and `3.x` version numbers while the package was being validated. Public semantic versioning starts at `1.0.0`.
