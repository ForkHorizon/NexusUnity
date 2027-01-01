using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEditor;
using UnityEngine;
using Newtonsoft.Json.Linq;
using System.Linq;
using UnityEditor.SceneManagement;

namespace UnityMCP.Editor
{
    /// <summary>
    /// Registers JSON-RPC methods that read and mutate Unity Editor state, scene view state, selection, play mode, and test execution.
    /// </summary>
    /// <remarks>
    /// Methods in this group call Unity editor APIs such as Undo/Redo, play-mode controls, menu execution, SceneView focus,
    /// scene listing, prefab stage control, and Test Runner reflection. Some calls require the Unity Test Framework package
    /// and may modify selection, focused views, scene state, or play mode.
    /// </remarks>
    public static partial class MCPServerMethods
    {
        private static void RegisterEditorMethods()
        {
            _methods["undo"] = UndoMethod;
            _methods["redo"] = RedoMethod;
            _methods["toggle_play_mode"] = TogglePlayMode;
            _methods["pause_play_mode"] = PausePlayMode;
            _methods["step_frame"] = StepFrame;
            _methods["execute_menu_item"] = ExecuteMenuItem;
            _methods["lint_project"] = UnityLintProject;
            _methods["set_selection"] = SetSelection;
            _methods["focus_scene_view"] = FocusSceneView;
            _methods["list_scenes"] = ListScenes;
            _methods["get_tags_and_layers"] = GetTagsAndLayers;
            _methods["get_editor_state"] = GetEditorState;
            _methods["get_project_info"] = GetProjectInfo;
            _methods["set_property"] = SetProperty;
            _methods["open_prefab_stage"] = OpenPrefabStage;
            _methods["close_prefab_stage"] = ClosePrefabStage;
            _methods["run_tests"] = RunTests;
            _methods["get_test_results"] = GetTestResults;
        }

        private static JToken RunTests(JToken p)
        {
            try
            {
                string filter = p?["filter"]?.ToString();
                string modeStr = p?["mode"]?.ToString() ?? "EditMode";
                SubmitTests(filter, modeStr);

                return new JObject
                {
                    ["status"] = "Submitted",
                    ["message"] = $"Test run submitted for {modeStr} (filter: {filter ?? "none"})",
                    ["mode"] = modeStr,
                    ["filter"] = filter,
                    ["result_path"] = GetDefaultTestResultsPath(),
                    ["submitted_at_utc"] = DateTime.UtcNow.ToString("o")
                };
            }
            catch (Exception e)
            {
                return new JObject { ["status"] = "Error", ["message"] = $"Failed to run tests: {e.Message}" };
            }
        }

        private static void SubmitTests(string filter, string modeStr)
        {
            var apiType = FindTestRunnerType("TestRunnerApi");
            if (apiType == null) throw new Exception("UnityEditor.TestRunner.Api not found. Is Test Framework package installed?");

            var settingsType = FindTestRunnerType("ExecutionSettings");
            var filterType = FindTestRunnerType("Filter");
            var modeType = FindTestRunnerType("TestMode");
            var api = ScriptableObject.CreateInstance(apiType);
            var filterObject = Activator.CreateInstance(filterType);
            var testNamesField = filterType.GetField("testNames");
            if (!string.IsNullOrEmpty(filter)) testNamesField.SetValue(filterObject, new[] { filter });
            filterType.GetField("testMode").SetValue(filterObject, Enum.Parse(modeType, modeStr, true));
            var settings = Activator.CreateInstance(settingsType, new[] { filterObject });
            apiType.GetMethod("Execute").Invoke(api, new[] { settings });
        }

        private static Type FindTestRunnerType(string typeName)
        {
            string fullName = "UnityEditor.TestTools.TestRunner.Api." + typeName;
            return AppDomain.CurrentDomain.GetAssemblies()
                .SelectMany(assembly => assembly.GetTypes())
                .FirstOrDefault(type => type.FullName == fullName);
        }

        private static JToken OpenPrefabStage(JToken p)
        {
            if (p == null || p["path"] == null) throw new System.Exception("path is required");
            string path = ValidateAssetPath(p["path"].ToString());
            
            var prefabAsset = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (prefabAsset == null) throw new System.Exception($"Prefab not found at {path}");

            AssetDatabase.OpenAsset(prefabAsset);
            var stage = PrefabStageUtility.GetCurrentPrefabStage();
            
            if (stage != null)
            {
                return new JObject { 
                    ["status"] = "Success", 
                    ["message"] = $"Opened Prefab Stage for {prefabAsset.name}",
                    ["stage_path"] = stage.assetPath
                };
            }
            return new JObject { ["status"] = "Failed", ["message"] = "Failed to open Prefab Stage" };
        }

        private static JToken ClosePrefabStage(JToken p)
        {
            var stage = PrefabStageUtility.GetCurrentPrefabStage();
            if (stage == null) return new JObject { ["status"] = "Failed", ["message"] = "No Prefab Stage is currently open" };
            
            StageUtility.GoToMainStage();
            return new JObject { ["status"] = "Success", ["message"] = "Returned to Main Stage" };
        }

        private static JToken ListScenes(JToken p)
        {
            var guids = AssetDatabase.FindAssets("t:Scene");
            return new JObject { ["scenes"] = new JArray(guids.Select(AssetDatabase.GUIDToAssetPath)) };
        }

        private static JToken FocusSceneView(JToken p)
        {
            if (SceneView.lastActiveSceneView != null)
            {
                SceneView.lastActiveSceneView.FrameSelected();
                return new JObject { ["status"] = "Success", ["message"] = "Focused" };
            }
            return new JObject { ["status"] = "Failed", ["message"] = "No active Scene View found" };
        }

        private static JToken UnityLintProject(JToken p)
        {
            // The auditor runs synchronously on the main thread
            string report = ProjectAuditorWrapper.RunAudit(silent: true);
            return NexusJson.Parse(report);
        }

        private static JToken SetSelection(JToken p)
        {
            if (p == null || p["instance_ids"] == null) throw new System.Exception("instance_ids (array) is required");
            var ids = p["instance_ids"] as JArray;
            if (ids == null) throw new System.Exception("instance_ids must be an array");
            
            var objects = ids.Select(token => MCPServerMethods.IdToObject(MCPServerMethods.ExtractIdFromToken(token)))
                             .Where(o => o != null)
                             .ToArray();
            
            Selection.objects = objects;
            return new JObject { ["status"] = "Success", ["message"] = $"Selected {objects.Length} objects" };
        }

        private static JToken UndoMethod(JToken p)
        {
            Undo.PerformUndo();
            return new JObject { ["status"] = "Success", ["message"] = "Undo performed" };
        }

        private static JToken RedoMethod(JToken p)
        {
            Undo.PerformRedo();
            return new JObject { ["status"] = "Success", ["message"] = "Redo performed" };
        }

        /// <summary>Reads a boolean parameter. Missing and JSON null both give null; any other unreadable value throws.</summary>
        internal static bool? ReadOptionalBool(JToken p, string name)
        {
            if (p == null || p.Type == JTokenType.Null) return null;
            JToken token = p[name];
            if (token == null || token.Type == JTokenType.Null) return null;
            return token.ToObject<bool>();
        }

        /// <summary>Describes a Play Mode request. Unity switches after the call, so a change is only ever "requested".</summary>
        internal static JObject BuildPlayToggleResult(bool isPlaying, bool willBePlaying, bool target)
        {
            bool transition = isPlaying != target || willBePlaying != target;
            var result = new JObject
            {
                ["status"] = !transition ? "AlreadyInState" : target ? "Entering" : "Exiting",
                ["requested"] = target,
                ["is_playing"] = isPlaying,
                ["transition"] = transition
            };
            if (transition)
            {
                result["note"] = target
                    ? "Play Mode has been requested, not reached. Call unity_wait(condition=\"play_mode\", state=true)."
                    : "Leaving Play Mode has been requested, not finished. Call unity_wait(condition=\"play_mode\", state=false).";
            }
            return result;
        }

        /// <summary>Asks Unity for the wanted state (null toggles), or throws before <paramref name="setPlaying"/> when Play cannot start.</summary>
        internal static JObject RequestPlayState(
            bool? value, bool isPlaying, bool willBePlaying, bool compileErrors, Action<bool> setPlaying)
        {
            bool target = value ?? !isPlaying;
            JObject result = BuildPlayToggleResult(isPlaying, willBePlaying, target);
            if (target && compileErrors && result["transition"].Value<bool>())
            {
                throw new InvalidOperationException(
                    "Play Mode was NOT started: Unity has compile errors. Fix them, call refresh_assets, then play again.");
            }
            setPlaying(target);
            return result;
        }

        private static JToken TogglePlayMode(JToken p)
        {
            // While a compile runs, the flag may still describe the one before it.
            bool compileErrors = EditorUtility.scriptCompilationFailed && !EditorApplication.isCompiling;
            return RequestPlayState(ReadOptionalBool(p, "value"), EditorApplication.isPlaying,
                EditorApplication.isPlayingOrWillChangePlaymode, compileErrors, play => EditorApplication.isPlaying = play);
        }

        private static JToken ExecuteMenuItem(JToken p)
        {
            if (p == null || p["item_path"] == null) throw new System.Exception("item_path is required (e.g., 'Edit/Select All')");
            EditorApplication.ExecuteMenuItem(p["item_path"].ToString());
            return new JObject { ["status"] = "Success", ["message"] = "Executed" };
        }

        private static JToken GetTagsAndLayers(JToken p)
        {
            return new JObject
            {
                ["tags"] = new JArray(UnityEditorInternal.InternalEditorUtility.tags),
                ["layers"] = new JArray(UnityEditorInternal.InternalEditorUtility.layers)
            };
        }

        private static JToken SetProperty(JToken p)
        {
            JObject args = p as JObject;
            string name = args?["property_name"]?.ToString();
            if (args?["instance_id"] == null || args["value"] == null || string.IsNullOrEmpty(name))
                throw new Exception("set_property needs instance_id, property_name and value. Nothing was changed.");

            JToken value = args["value"];
            string componentName = args["component_name"]?.ToString();
            if (!string.IsNullOrEmpty(componentName))
            {
                return UpdateComponent(new JObject
                {
                    ["instance_id"] = args["instance_id"],
                    ["component_name"] = componentName,
                    ["properties"] = new JObject { [name] = value }
                });
            }
            if (value.Type == JTokenType.Null)
                throw new Exception("set_property needs a value. To clear a reference, send null together with component_name, or use update_properties. Nothing was changed.");

            var obj = IdToObject(ExtractId(args));
            if (obj == null) throw new Exception("Object not found. Nothing was changed.");

            var so = new SerializedObject(obj);
            // Exact names on a GameObject: a loose one would hit m_Icon or m_Layer when a component was meant.
            SerializedProperty prop = obj is GameObject ? so.FindProperty(name) : FindPropertyFuzzy(so, name);
            if (prop == null) throw new Exception(PropertyNotFoundText(so, name) + " Nothing was changed.");

            Undo.RecordObject(obj, $"Set {name}");
            try { ApplySingleEdit(prop, value); }
            catch (Exception e) { throw new Exception(e.Message + " Nothing was changed."); }

            so.ApplyModifiedProperties();
            return new JObject { ["status"] = "Success", ["message"] = "Property updated" };
        }

        /// <summary>Says that the edited object has no such field, and for a GameObject which of its components have it.</summary>
        private static string PropertyNotFoundText(SerializedObject so, string name)
        {
            UnityEngine.Object obj = so.targetObject;
            if (!(obj is GameObject go)) return $"Property '{name}' not found on {obj.GetType().Name} '{obj.name}'.";

            var owners = new List<string>();
            foreach (Component component in go.GetComponents<Component>())
            {
                if (component == null) continue; // its script is missing
                SerializedProperty hit = FindPropertyFuzzy(new SerializedObject(component), name);
                string type = component.GetType().Name;
                if (hit != null && so.FindProperty(hit.propertyPath) == null && !owners.Contains(type)) owners.Add(type);
            }

            string id = go.GetRawId().ToString(CultureInfo.InvariantCulture);
            string text = $"Property '{name}' is not a field of GameObject '{go.name}' (instance_id {id})";
            if (owners.Count > 0)
                return $"{text}. These components have it: {string.Join(", ", owners)}. Send the call again with component_name \"{owners[0]}\", or use update_properties.";

            SerializedProperty similar = FindPropertyFuzzy(so, name);
            string hint = similar != null ? $" The GameObject has '{similar.propertyPath}'." : "";
            return $"{text}, and no component of it has one with that name.{hint}";
        }

        /// <summary>Returns current editor state flags.</summary>
        private static JToken GetEditorState(JToken p)
        {
            return new JObject
            {
                ["is_playing"] = EditorApplication.isPlaying,
                ["is_paused"] = EditorApplication.isPaused,
                ["is_compiling"] = EditorApplication.isCompiling,
                ["is_updating"] = EditorApplication.isUpdating,
                ["active_scene"] = UnityEditor.SceneManagement.EditorSceneManager.GetActiveScene().path,
                ["platform"] = EditorUserBuildSettings.activeBuildTarget.ToString()
            };
        }

        /// <summary>Pauses or unpauses Play Mode.</summary>
        private static JToken PausePlayMode(JToken p)
        {
            EditorApplication.isPaused = ReadOptionalBool(p, "value") ?? !EditorApplication.isPaused;
            return new JObject { ["is_paused"] = EditorApplication.isPaused };
        }

        /// <summary>Advances one frame while paused.</summary>
        private static JToken StepFrame(JToken p)
        {
            EditorApplication.Step();
            return new JObject { ["status"] = "Success", ["message"] = "OK" };
        }

        /// <summary>Returns basic project metadata.</summary>
        private static JToken GetProjectInfo(JToken p)
        {
            return new JObject
            {
                ["project_path"] = Application.dataPath.Replace("/Assets", ""),
                ["unity_version"] = Application.unityVersion,
                ["platform"] = EditorUserBuildSettings.activeBuildTarget.ToString(),
                ["product_name"] = Application.productName,
                ["company_name"] = Application.companyName
            };
        }
    }
}
