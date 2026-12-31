using System;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace UnityMCP.Editor
{
    /// <summary>
    /// Registers JSON-RPC methods for Unity hierarchy editing and scoped file reads/writes inside the project.
    /// </summary>
    /// <remarks>
    /// Hierarchy operations can duplicate objects, create nested GameObjects, add/remove components, set active/enabled states,
    /// reorder siblings, and register changes with Unity Undo. File operations are constrained by Nexus path validation before
    /// reading or writing project files.
    /// </remarks>
    public static partial class MCPServerMethods
    {
        private static void RegisterHierarchyMethods()
        {
            _methods["duplicate_object"] = DuplicateObject;
            _methods["get_children"] = GetChildren;
            _methods["set_active"] = SetActive;
            _methods["set_enabled"] = SetEnabled;
            _methods["set_sibling_index"] = SetSiblingIndex;
            _methods["create_hierarchy"] = CreateHierarchy;
            _methods["remove_component"] = RemoveComponent;
            _methods["read_file"] = ReadFile;
            _methods["write_file"] = WriteFile;
            _methods["write_files_batch"] = WriteFilesBatch;
        }

        /// <summary>Returns all direct children of a GameObject.</summary>
        private static JToken GetChildren(JToken p)
        {
            if (p?["instance_id"] == null) throw new System.Exception("instance_id required");
            var go = MCPServerMethods.IdToObject(MCPServerMethods.ExtractId(p)) as GameObject;
            if (go == null) throw new System.Exception("Object not found");
            var children = new JArray();
            for (int i = 0; i < go.transform.childCount; i++)
            {
                var child = go.transform.GetChild(i).gameObject;
                children.Add(new JObject { ["name"] = child.name, ["instance_id"] = child.GetRawId(), ["active"] = child.activeSelf });
            }
            return new JObject { ["children"] = children };
        }

        /// <summary>Duplicates a GameObject (Undo-supported).</summary>
        private static JToken DuplicateObject(JToken p)
        {
            if (p?["instance_id"] == null) throw new System.Exception("instance_id required");
            var go = MCPServerMethods.IdToObject(MCPServerMethods.ExtractId(p)) as GameObject;
            if (go == null) throw new System.Exception("Object not found");
            var copy = UnityEngine.Object.Instantiate(go, go.transform.parent);
            copy.name = go.name; // Remove "(Clone)" suffix
            Undo.RegisterCreatedObjectUndo(copy, "Duplicate Object");
            Selection.activeGameObject = copy;
            return new JObject { ["name"] = copy.name, ["instance_id"] = copy.GetRawId() };
        }

        /// <summary>Enables or disables a GameObject explicitly.</summary>
        private static JToken SetActive(JToken p)
        {
            if (p?["instance_id"] == null || p["active"] == null) throw new System.Exception("instance_id and active required");
            var go = MCPServerMethods.IdToObject(MCPServerMethods.ExtractId(p)) as GameObject;
            if (go == null) throw new System.Exception("Object not found");
            Undo.RecordObject(go, "Set Active");
            go.SetActive(p["active"].Value<bool>());
            if (PrefabUtility.IsPartOfPrefabInstance(go)) PrefabUtility.RecordPrefabInstancePropertyModifications(go);
            return new JObject { ["status"] = "Success", ["message"] = "OK" };
        }

        /// <summary>Enables or disables a specific Component.</summary>
        private static JToken SetEnabled(JToken p)
        {
            if (p == null || p.Type != JTokenType.Object)
                throw new System.ArgumentException("Parameters must be a JSON object");

            var pObj = (JObject)p;
            if (pObj.Count != 3 || p["instance_id"] == null || p["component_name"] == null || p["enabled"] == null)
                throw new System.ArgumentException("Strict schema validation failed: exactly instance_id, component_name, and enabled are required, with no extra properties.");

            var go = MCPServerMethods.IdToObject(MCPServerMethods.ExtractId(p)) as GameObject;
            var comp = go?.GetComponent(p["component_name"].ToString()) as Behaviour;
            if (comp == null) throw new System.Exception("Component not found or not a Behaviour");
            Undo.RecordObject(comp, "Set Enabled");
            comp.enabled = p["enabled"].Value<bool>();
            return new JObject { ["status"] = "Success", ["message"] = "OK" };
        }

        /// <summary>Removes a component from an object (Undo-supported).</summary>
        private static JToken RemoveComponent(JToken p)
        {
            if (p?["instance_id"] == null || p["component_name"] == null) throw new System.Exception("instance_id and component_name required");
            var go = MCPServerMethods.IdToObject(MCPServerMethods.ExtractId(p)) as GameObject;
            var comp = go?.GetComponent(p["component_name"].ToString());
            if (comp == null) throw new System.Exception("Component not found");
            Undo.DestroyObjectImmediate(comp);
            return new JObject { ["status"] = "Success", ["message"] = "OK" };
        }

        /// <summary>Changes object order in hierarchy.</summary>
        private static JToken SetSiblingIndex(JToken p)
        {
            if (p?["instance_id"] == null || p["index"] == null) throw new System.Exception("instance_id and index required");
            var go = MCPServerMethods.IdToObject(MCPServerMethods.ExtractId(p)) as GameObject;
            if (go == null) throw new System.Exception("Object not found");
            var indexVal = p["index"];
            int index;
            if (indexVal.Type == JTokenType.String)
            {
                string s = indexVal.ToString().ToLower();
                if (s == "first") index = 0;
                else if (s == "last") index = int.MaxValue;
                else throw new System.Exception("index must be int, 'first', or 'last'");
            }
            else index = indexVal.Value<int>();
            // RecordObject does not see a new order, so the scene would look saved.
            Undo.SetSiblingIndex(go.transform, index, "Set Sibling Index");
            return new JObject { ["status"] = "Success", ["message"] = "OK" };
        }

        /// <summary>Reads text content from a project file.</summary>
        private static JToken ReadFile(JToken p)
        {
            if (p?["path"] == null) throw new System.Exception("path required");
            string path = ValidatePath(p["path"].ToString());
            if (!System.IO.File.Exists(path)) throw new System.Exception("File not found");
            string content = System.IO.File.ReadAllText(path);
            return new JObject { ["content"] = content, ["length"] = content.Length };
        }

        /// <summary>Writes text content to a project file (triggers import).</summary>
        private static JToken WriteFile(JToken p)
        {
            if (p?["path"] == null || p["content"] == null) throw new System.Exception("path and content required");
            string fullPath = ValidatePath(p["path"].ToString());
            bool isScript = IsCSharpScriptPath(fullPath);
            if (isScript) RequireScriptWriteConfirmation(p);

            EnsureParentDirectory(fullPath);
            System.IO.File.WriteAllText(fullPath, p["content"].ToString());

            string root = System.IO.Path.GetFullPath(".");
            string relativePath = fullPath.Substring(root.Length).TrimStart(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar).Replace("\\", "/");

            if (!isScript)
            {
                AssetDatabase.ImportAsset(relativePath);
            }
            else
            {
                TriggerSafeAssetRefresh();
            }

            return new JObject { ["status"] = "Success", ["message"] = "OK" };
        }

        /// <summary>Writes multiple files in a single pass to save AI context.</summary>
        private static JToken WriteFilesBatch(JToken p)
        {
            var files = p?["files"] as JArray;
            if (files == null) throw new System.Exception("files array required");

            bool hasScripts = false;
            string root = System.IO.Path.GetFullPath(".");

            foreach (var f in files)
            {
                if (f["path"] == null || f["content"] == null) continue;
                if (IsCSharpScriptPath(ValidatePath(f["path"].ToString())))
                {
                    hasScripts = true;
                    break;
                }
            }

            if (hasScripts) RequireScriptWriteConfirmation(p);

            foreach (var f in files)
            {
                if (f["path"] == null || f["content"] == null) continue;
                string fullPath = ValidatePath(f["path"].ToString());
                EnsureParentDirectory(fullPath);
                System.IO.File.WriteAllText(fullPath, f["content"].ToString());

                string relativePath = fullPath.Substring(root.Length).TrimStart(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar).Replace("\\", "/");
                
                if (IsCSharpScriptPath(fullPath))
                {
                    hasScripts = true;
                }
                else
                {
                    AssetDatabase.ImportAsset(relativePath);
                }
            }

            if (hasScripts)
            {
                TriggerSafeAssetRefresh();
            }

            return new JObject { ["status"] = "Success", ["message"] = $"Wrote {files.Count} files." };
        }

        private static void EnsureParentDirectory(string fullPath)
        {
            string directory = System.IO.Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory)) System.IO.Directory.CreateDirectory(directory);
        }

        // Set by a call of the refresh route; a script write alone saves nothing. A script reload forgets it.
        private static bool _saveAfterRefresh;

        // True from the moment a refresh is queued until its handler runs.
        private static bool _refreshWaits;

        /// <summary>Whether Unity compiles right now. Tests replace it, because they cannot start a compile.</summary>
        internal static Func<bool> IsCompilingNow = () => EditorApplication.isCompiling;

        // One-shot update callback. A delayCall does not run while Unity is in the background.
        internal static void RunOnNextUpdate(Action action)
        {
            EditorApplication.CallbackFunction handler = null;
            handler = () =>
            {
                EditorApplication.update -= handler;
                action();
            };
            EditorApplication.update += handler;
        }

        static MCPServerMethods()
        {
            AssemblyReloadEvents.beforeAssemblyReload += KeepQueuedRefreshOverReload;
            if (!EditorReadiness.ScriptRefreshQueued) return;
            _refreshWaits = true;
            RunOnNextUpdate(TriggerSafeAssetRefresh);
        }

        // Arms the readiness latch now and refreshes on the next tick, whichever app is in front.
        internal static void TriggerSafeAssetRefresh()
        {
            EditorReadiness.ArmScriptWrite();
            QueueRefresh();
        }

        private static void QueueRefresh()
        {
            _refreshWaits = true;
            RunOnNextUpdate(RunQueuedRefresh);
        }

        // Unity reports the start of a compile late, so the latch can take the compile of an earlier refresh for that
        // of a write that is still queued, and that reload would open it. Arming again makes it wait for the new one.
        internal static void KeepQueuedRefreshOverReload()
        {
            if (_refreshWaits && EditorReadiness.ScriptRefreshQueued) EditorReadiness.ArmScriptWrite();
        }

        internal static void RunQueuedRefresh()
        {
            _refreshWaits = false;
            if (!EditorReadiness.ScriptRefreshQueued) return; // an earlier handler refreshed for this one
            if (IsCompilingNow() && !IsInPlayMode())
            {
                QueueRefresh();
                return;
            }

            // Only a compile that starts after this refresh counts. One seen before it may have failed, so that no
            // reload comes and the latch never opens, or its reload may still come and would open it too early.
            EditorReadiness.ArmScriptWrite();
            JArray scenes = OpenSceneFiles.Refresh(IsInPlayMode(), EditorReadiness.NotifyRefreshInvoked);
            // Nothing was refreshed, so the latch stays armed and a wanted save stays wanted.
            if (OpenSceneFiles.IsRefused(scenes)) return;

            bool save = _saveAfterRefresh;
            _saveAfterRefresh = false;
            if (save) AssetDatabase.SaveAssets();
            if (!EditorReadiness.ScriptRefreshQueued) return;
            _refreshWaits = true;
            RunOnNextUpdate(TriggerSafeAssetRefresh);
        }
    }
}
