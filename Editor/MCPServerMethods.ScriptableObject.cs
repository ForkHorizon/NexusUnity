using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using Newtonsoft.Json.Linq;

namespace UnityMCP.Editor
{
    public static partial class MCPServerMethods
    {
        private static void RegisterScriptableObjectMethods()
        {
            NexusEditorLog.Log(NexusLogCategory.Api, "[MCP] Registering ScriptableObject Methods...");
            _methods["read_scriptable_object"] = ReadScriptableObject;
            _methods["update_scriptable_object"] = UpdateScriptableObject;
            _methods["patch_scriptable_object"] = UpdateScriptableObject;
            _methods["create_scriptable_object_asset"] = CreateScriptableObjectAsset;
            _methods["duplicate_scriptable_object_asset"] = DuplicateScriptableObjectAsset;
            _methods["list_fields_for_type"] = ListFieldsForType;
            _methods["diff_scriptable_objects"] = DiffScriptableObjects;
            _methods["diff_scriptable_object_against_defaults"] = DiffScriptableObjectAgainstDefaults;
        }

        private static JToken DiffScriptableObjectAgainstDefaults(JToken p)
        {
            var so = GetScriptableObject(p);
            var defaults = ScriptableObject.CreateInstance(so.GetType());
            
            var sObj = new SerializedObject(so);
            var sDefaults = new SerializedObject(defaults);

            JObject diffs = new JObject();
            // Each side has its own limit, so equal objects are cut at the same places.
            AnswerBudget budget = new AnswerBudget(), defaultBudget = new AnswerBudget();
            SerializedProperty prop = sObj.GetIterator();
            bool enterChildren = true;
            while (prop.Next(enterChildren))
            {
                enterChildren = false;
                if (prop.name == "m_Script") continue;

                SerializedProperty propDefault = sDefaults.FindProperty(prop.name);
                if (propDefault == null) continue;

                if (!SerializedProperty.DataEquals(prop, propDefault))
                {
                    diffs[prop.name] = new JObject
                    {
                        ["current"] = SerializeField(prop, false, budget),
                        ["default"] = SerializeField(propDefault, false, defaultBudget)
                    };
                }
            }

            UnityEngine.Object.DestroyImmediate(defaults);

            return new JObject
            {
                ["status"] = "Success",
                ["type"] = so.GetType().Name,
                ["differences"] = diffs
            };
        }

        private static ScriptableObject GetScriptableObject(JToken p, string pathKey = "path", string idKey = "instance_id")
        {
            if (p[pathKey] != null)
            {
                string path = ValidateAssetPath(p[pathKey].ToString());
                var so = AssetDatabase.LoadAssetAtPath<ScriptableObject>(path);
                if (so == null) throw new Exception(NotAScriptableObjectText(path));
                return so;
            }
            
            EntityId id = ExtractId(p, idKey);
            if (!id.Equals(default(EntityId)))
            {
                var obj = IdToObject(id) as ScriptableObject;
                if (obj == null) throw new Exception($"Object with ID {id} is not a ScriptableObject or not found");
                return obj;
            }

            throw new Exception($"Either '{pathKey}' or '{idKey}' must be provided");
        }

        /// <summary>Says what is at a path where no ScriptableObject could be loaded, and what to use instead.</summary>
        private static string NotAScriptableObjectText(string path)
        {
            if (string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets)))
                return $"ScriptableObject not found at path: {path}";

            Type type = AssetDatabase.GetMainAssetTypeAtPath(path);
            string what = type == null ? "an asset without a main object" : $"a {type.Name}";
            if (AssetImporter.GetAtPath(path) is TextureImporter or ModelImporter or AudioImporter)
                return $"'{path}' is {what}, not a ScriptableObject asset. Nexus cannot change import settings yet: edit '{path}.meta', then call refresh_assets.";
            if (path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
                return $"'{path}' is a prefab, not a ScriptableObject asset. Use explore to get the instance_id of a GameObject in it, then unity_component_manager.";

            bool scriptMissing = path.EndsWith(".asset", StringComparison.OrdinalIgnoreCase) && (type == typeof(DefaultAsset) || type == typeof(MonoBehaviour));
            if (scriptMissing || AssetDatabase.LoadMainAssetAtPath(path) == null)
                return $"'{path}' could not be loaded. Its script may be missing or not compiled.";
            return $"'{path}' is {what}, not a ScriptableObject asset.";
        }

        private static JToken DiffScriptableObjects(JToken p)
        {
            var soA = GetScriptableObject(p, "path_a", "instance_id_a");
            var soB = GetScriptableObject(p, "path_b", "instance_id_b");

            if (soA.GetType() != soB.GetType())
                throw new Exception($"Type mismatch: {soA.GetType().Name} vs {soB.GetType().Name}");

            var sObjA = new SerializedObject(soA);
            var sObjB = new SerializedObject(soB);

            JObject diffs = new JObject();
            AnswerBudget budgetA = new AnswerBudget(), budgetB = new AnswerBudget();
            JArray identical = new JArray();

            SerializedProperty propA = sObjA.GetIterator();
            bool enterChildren = true;
            while (propA.Next(enterChildren))
            {
                enterChildren = false;
                if (propA.name == "m_Script") continue;

                SerializedProperty propB = sObjB.FindProperty(propA.name);
                if (propB == null) continue;

                if (!SerializedProperty.DataEquals(propA, propB))
                {
                    diffs[propA.name] = new JObject
                    {
                        ["a"] = SerializeField(propA, false, budgetA),
                        ["b"] = SerializeField(propB, false, budgetB)
                    };
                }
                else
                {
                    identical.Add(propA.name);
                }
            }

            return new JObject
            {
                ["status"] = "Success",
                ["type"] = soA.GetType().Name,
                ["differences"] = diffs,
                ["identical"] = identical
            };
        }

        private static JToken ReadScriptableObject(JToken p)
        {
            var so = GetScriptableObject(p);
            bool detailed = p["detailed"]?.Value<bool>() ?? false;
            var budget = new AnswerBudget();
            return ReadAssetFields(so, detailed, (prop, d) => SerializeField(prop, d, budget));
        }

        /// <summary>All top-level fields of an asset as the answer of read_scriptable_object. <paramref name="read"/> is replaced in tests.</summary>
        internal static JObject ReadAssetFields(ScriptableObject asset, bool detailed, Func<SerializedProperty, bool, JToken> read)
        {
            JObject result = new JObject();
            JArray errors = new JArray();
            SerializedProperty prop = new SerializedObject(asset).GetIterator();
            bool enterChildren = true;
            while (prop.Next(enterChildren))
            {
                enterChildren = false;
                string field = prop.name;
                try { result[field] = read(prop, detailed); }
                catch (Exception e) { errors.Add(new JObject { ["field"] = field, ["error"] = e.Message }); }
            }

            var answer = new JObject
            {
                ["status"] = errors.Count > 0 ? "Partial" : "Success",
                ["type"] = asset.GetType().Name,
                ["name"] = asset.name
            };
            if (errors.Count > 0) answer["errors"] = errors;
            JObject reserved = new JObject();
            foreach (var entry in answer)
            {
                if (result.TryGetValue(entry.Key, out JToken fieldValue)) reserved[entry.Key] = fieldValue;
                result[entry.Key] = entry.Value;
            }
            if (reserved.Count > 0) result["fields_with_reserved_names"] = reserved;

            string path = AssetDatabase.GetAssetPath(asset);
            if (!string.IsNullOrEmpty(path) && !result.ContainsKey("path")) result["path"] = path;
            return result;
        }

        private static JToken UpdateScriptableObject(JToken p)
        {
            JArray errors = new JArray();
            SerializedObject changed;
            int updatedCount;
            try { changed = WriteIntoSerializedObject(p, errors, out updatedCount); }
            catch (Exception e) { throw new Exception(e.Message.TrimEnd('.') + ". Nothing was changed."); }

            var so = (ScriptableObject)changed.targetObject;
            string path = AssetDatabase.GetAssetPath(so);
            if (updatedCount > 0)
            {
                try { ApplyAndSave(changed, so, path); }
                catch (Exception e) { throw new Exception($"The asset may be changed in memory, but it was not saved: {e.Message}"); }
            }

            string status = updatedCount == 0 ? "Failed" : errors.Count > 0 ? "Partial" : "Success";
            var answer = new JObject { ["status"] = status, ["updated_count"] = updatedCount, ["errors"] = errors };
            if (!string.IsNullOrEmpty(path)) answer["path"] = path;
            if (updatedCount == 0) answer["message"] = "Nothing was changed.";
            return answer;
        }

        /// <summary>Everything before the write: finds the asset, checks its file and fills a SerializedObject that is not applied yet.</summary>
        private static SerializedObject WriteIntoSerializedObject(JToken p, JArray errors, out int updatedCount)
        {
            var so = GetScriptableObject(p);
            if (!(p["properties"] is JObject data)) throw new Exception("'properties' object required");

            string path = AssetDatabase.GetAssetPath(so);
            if (!string.IsNullOrEmpty(path))
            {
                PrepareAssetFile(so, path);
                so = GetScriptableObject(p); // the import can replace the object
            }

            var serializedObj = new SerializedObject(so);
            Undo.RecordObject(so, "Update ScriptableObject");
            updatedCount = UpdateComponentProperties(serializedObj, data, errors);
            return serializedObj;
        }

        /// <summary>Refuses a file that cannot take the change, and takes in an edit that was made to it outside Unity.</summary>
        private static void PrepareAssetFile(ScriptableObject so, string path)
        {
            // A prefab counts as foreign, but its file is where Unity stores the objects inside it.
            if (AssetDatabase.IsForeignAsset(so) && !path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
                throw new Exception($"'{path}' is imported from a source file; a change to the asset would be lost at the next import. Edit the source file.");
            string file = FileUtil.GetPhysicalPath(path);
            if (!File.Exists(file)) throw new Exception($"The file of '{path}' is gone from the disk. Refresh the project and look again.");
            if ((File.GetAttributes(file) & FileAttributes.ReadOnly) != 0 || !AssetDatabase.IsOpenForEdit(path))
                throw new Exception($"'{path}' is write-protected: the file is read-only, not checked out in version control, or part of a read-only package.");
            if (AssetDatabase.LoadAllAssetsAtPath(path).Any(o => o != null && EditorUtility.IsDirty(o))) return;
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport); // no ForceUpdate: only a changed file is imported
        }

        /// <summary>Saves only the file of this object, also when the new value equals the old one, so that a renamed field reaches the file.</summary>
        private static void ApplyAndSave(SerializedObject changed, ScriptableObject so, string path)
        {
            changed.ApplyModifiedProperties();
            if (string.IsNullOrEmpty(path)) return;

            string file = FileUtil.GetPhysicalPath(path);
            string newState = EditorJsonUtility.ToJson(so); // a failed save of a prefab puts the old values back into the objects inside it
            if (SaveReachesFile(so, file)) return;
            // On a disk with coarse file times (up to 2 s) a good save can look like none. Later it cannot.
            if (!EditorUtility.IsDirty(so))
            {
                System.Threading.Thread.Sleep(2100);
                EditorJsonUtility.FromJsonOverwrite(newState, so);
                if (SaveReachesFile(so, file)) return;
            }
            EditorJsonUtility.FromJsonOverwrite(newState, so);
            EditorUtility.SetDirty(so);
            throw new Exception("Unity did not write the file. The new values are in memory and count as unsaved, so the next save of the project "
                + "tries to write them. The Console may say why; after that is solved, call update again.");
        }

        /// <summary>Saves the object. Unity clears the dirty mark also when it could not write, so only a new file time proves the save.</summary>
        private static bool SaveReachesFile(ScriptableObject so, string file)
        {
            DateTime before = File.GetLastWriteTimeUtc(file);
            EditorUtility.SetDirty(so);
            AssetDatabase.SaveAssetIfDirty(so);
            return !EditorUtility.IsDirty(so) && File.Exists(file) && File.GetLastWriteTimeUtc(file) != before;
        }

        private static JToken CreateScriptableObjectAsset(JToken p)
        {
            if (p["type"] == null || p["path"] == null) throw new Exception("'type' and 'path' required");
            string typeName = p["type"].ToString();
            string path = ValidateAssetPath(p["path"].ToString());

            Type type = FindScriptableObjectType(typeName);
            if (type == null) throw new Exception($"Type '{typeName}' not found or is not a valid instantiable ScriptableObject");

            var instance = ScriptableObject.CreateInstance(type);
            AssetDatabase.CreateAsset(instance, path);
            AssetDatabase.SaveAssets();

            return new JObject 
            { 
                ["status"] = "Success", 
                ["path"] = path, 
                ["instance_id"] = instance.GetRawId() 
            };
        }

        private static JToken DuplicateScriptableObjectAsset(JToken p)
        {
            if (p["source_path"] == null || p["dest_path"] == null) throw new Exception("'source_path' and 'dest_path' required");
            string source = ValidateAssetPath(p["source_path"].ToString());
            string dest = ValidateAssetPath(p["dest_path"].ToString());

            if (!AssetDatabase.CopyAsset(source, dest)) throw new Exception("Failed to copy asset");
            AssetDatabase.SaveAssets();

            var newAsset = AssetDatabase.LoadAssetAtPath<ScriptableObject>(dest);
            return new JObject 
            { 
                ["status"] = "Success", 
                ["path"] = dest, 
                ["instance_id"] = newAsset != null ? newAsset.GetRawId() : 0 
            };
        }

        private static JToken ListFieldsForType(JToken p)
        {
            if (p["type"] == null) throw new Exception("'type' required");
            string typeName = p["type"].ToString();

            Type type = FindScriptableObjectType(typeName) ?? FindComponentType(typeName);
            if (type == null) throw new Exception($"Type '{typeName}' not found or is not an inspectable Component/ScriptableObject");

            JArray result = new JArray();
            
            // For ScriptableObjects and Components, we use SerializedObject to get serializable fields
            if (typeof(ScriptableObject).IsAssignableFrom(type))
            {
                if (type.IsAbstract) throw new Exception($"Type '{typeName}' is abstract and cannot be instantiated");
                var temp = ScriptableObject.CreateInstance(type);
                var so = new SerializedObject(temp);
                var prop = so.GetIterator();
                bool enterChildren = true;
                while (prop.Next(enterChildren))
                {
                    enterChildren = false;
                    result.Add(new JObject 
                    { 
                        ["name"] = prop.name, 
                        ["type"] = prop.propertyType.ToString(), 
                        ["displayName"] = prop.displayName,
                        ["tooltip"] = prop.tooltip
                    });
                }
                UnityEngine.Object.DestroyImmediate(temp);
            }
            else
            {
                // Generic reflection for non-Unity objects if needed, 
                // but usually users want this for Unity serializable types.
                var fields = type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                foreach (var f in fields)
                {
                    if (f.IsPublic || f.GetCustomAttribute<SerializeField>() != null)
                    {
                        result.Add(new JObject { ["name"] = f.Name, ["type"] = f.FieldType.Name });
                    }
                }
            }

            return new JObject { ["type"] = typeName, ["fields"] = result };
        }
    }
}
// Force Recompile Wed Apr  1 17:06:22 CEST 2026
