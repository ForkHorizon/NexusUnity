using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Newtonsoft.Json.Linq;

namespace UnityMCP.Editor
{
    public static partial class MCPServerMethods
    {
        private static JToken CreatePrefab(JToken p)
        {
            if (p == null || p["instance_id"] == null || p["path"] == null) throw new Exception("instance_id and path required");
            var go = MCPServerMethods.IdToObject(MCPServerMethods.ExtractId(p)) as GameObject;
            string path = ValidateAssetPath(p["path"].ToString());
            PrefabUtility.SaveAsPrefabAsset(go, path);
            AssetDatabase.SaveAssets();
            return new JObject { ["status"] = "Success", ["path"] = path };
        }


        private static JToken ApplyPrefabOverrides(JToken p)
        {
            if (p == null || p["instance_id"] == null) throw new Exception("instance_id required");
            var go = MCPServerMethods.IdToObject(MCPServerMethods.ExtractId(p)) as GameObject;
            if (!PrefabUtility.IsPartOfPrefabInstance(go)) throw new Exception("GameObject is not a prefab instance");

            var overrides = GetPrefabOverrides(p);
            PrefabUtility.ApplyPrefabInstance(go, InteractionMode.UserAction);
            AssetDatabase.SaveAssets();

            var result = overrides as JObject;
            result["status"] = "Success";
            result["message"] = "Overrides applied to prefab asset";
            return result;
        }


        private static JToken RevertPrefabOverrides(JToken p)
        {
            if (p == null || p["instance_id"] == null) throw new Exception("instance_id required");
            var go = MCPServerMethods.IdToObject(MCPServerMethods.ExtractId(p)) as GameObject;
            if (!PrefabUtility.IsPartOfPrefabInstance(go)) throw new Exception("GameObject is not a prefab instance");

            var overrides = GetPrefabOverrides(p);
            PrefabUtility.RevertPrefabInstance(go, InteractionMode.AutomatedAction);

            var result = overrides as JObject;
            result["status"] = "Success";
            result["message"] = "Overrides reverted to prefab asset defaults";
            return result;
        }


        private static JToken GetPrefabOverrides(JToken p)
        {
            if (p == null || p["instance_id"] == null) throw new Exception("instance_id required");
            var go = MCPServerMethods.IdToObject(MCPServerMethods.ExtractId(p)) as GameObject;
            if (!PrefabUtility.IsPartOfPrefabInstance(go)) throw new Exception("GameObject is not a prefab instance");

            JArray propertyMods = new JArray();
            var mods = PrefabUtility.GetPropertyModifications(go);
            if (mods != null)
            {
                foreach (var mod in mods)
                {
                    propertyMods.Add(new JObject {
                        ["target_type"] = mod.target?.GetType().Name,
                        ["property_path"] = mod.propertyPath,
                        ["value"] = mod.value
                    });
                }
            }

            JArray addedComps = new JArray();
            var added = PrefabUtility.GetAddedComponents(go);
            if (added != null)
            {
                foreach (var comp in added) addedComps.Add(comp.instanceComponent.GetType().Name);
            }

            JArray removedComps = new JArray();
            var removed = PrefabUtility.GetRemovedComponents(go);
            if (removed != null)
            {
                foreach (var comp in removed) removedComps.Add(comp.assetComponent.GetType().Name);
            }

            return new JObject {
                ["status"] = "Success",
                ["has_overrides"] = PrefabUtility.HasPrefabInstanceAnyOverrides(go, true),
                ["property_modifications"] = propertyMods,
                ["added_components"] = addedComps,
                ["removed_components"] = removedComps
            };
        }


        private static JToken EditPrefabAsset(JToken p)
        {
            if (p == null || p["path"] == null || p["properties"] == null)
                throw new Exception("path and properties are required");

            string path = ValidateAssetPath(p["path"].ToString());
            if (!(p["properties"] is JObject data)) throw new Exception("'properties' must be a JSON object. Nothing was changed.");
            string compName = p["component_name"]?.ToString();

            var go = PrefabUtility.LoadPrefabContents(path);
            if (go == null) throw new Exception($"Could not load prefab at {path}");

            try
            {
                UnityEngine.Object target = ResolvePrefabEditTarget(go, compName);
                SerializedObject so = new SerializedObject(target);
                JArray errors = new JArray();
                int updatedCount = UpdateComponentProperties(so, data, errors, ApplySingleEdit);
                if (updatedCount > 0)
                {
                    so.ApplyModifiedPropertiesWithoutUndo();
                    PrefabUtility.SaveAsPrefabAsset(go, path, out bool saved);
                    if (!saved) throw new Exception($"The prefab '{path}' was not saved; the Unity console has the reason. Nothing was changed.");
                }
                return CreatePrefabEditResult(errors, updatedCount);
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(go);
            }
        }

        private static UnityEngine.Object ResolvePrefabEditTarget(GameObject prefab, string componentName)
        {
            if (string.IsNullOrEmpty(componentName)) return prefab;
            var component = prefab.GetComponent(componentName);
            if (component == null) throw new Exception($"Component {componentName} not found on prefab");
            return component;
        }

        private static JObject CreatePrefabEditResult(JArray errors, int updatedCount)
        {
            return new JObject
            {
                ["status"] = errors.Count == 0 ? "Success" : (updatedCount > 0 ? "Partial" : "Failed"),
                ["updated_count"] = updatedCount,
                ["errors"] = errors,
                ["message"] = updatedCount > 0 ? "Prefab asset updated directly" : "Nothing was changed."
            };
        }

    }
}
