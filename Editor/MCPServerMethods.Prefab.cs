using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Newtonsoft.Json;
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
            RefuseOtherArguments(p, "apply_prefab_overrides", "instance_id");
            var go = ResolvePrefabInstance(p);
            RequireSceneInstance(go);
            RequireOutermostRoot(go, string.Empty);

            PrefabUtility.ApplyPrefabInstance(go, InteractionMode.UserAction);
            AssetDatabase.SaveAssets();
            return DescribeOverrides(go, "Overrides applied to prefab asset");
        }


        private static JToken RevertPrefabOverrides(JToken p)
        {
            RefuseOtherArguments(p, "revert_prefab_overrides", "instance_id", "component_name", "property_path", "property_name");
            var go = ResolvePrefabInstance(p);
            RequireSceneInstance(go);

            // A JSON null is a token here, not a C# null: a key that is there never leads to a revert of everything.
            JToken path = p["property_path"] ?? p["property_name"];
            JToken component = p["component_name"];
            if (path != null && (path.Type != JTokenType.String || string.IsNullOrWhiteSpace(path.ToString())))
                throw new Exception("property_path must be a non-empty text, as in list_overrides. Nothing was changed.");
            if (component != null && component.Type != JTokenType.String && component.Type != JTokenType.Null)
                throw new Exception("component_name must be a text, a target_type of list_overrides. Nothing was changed.");
            if (path != null) return RevertOneOverride(go, path.ToString(), component?.ToString());
            if (component != null)
                throw new Exception("component_name needs property_path. Without property_path the whole prefab instance is reverted. Nothing was changed.");

            RequireOutermostRoot(go, $" For one override of '{go.name}' add property_path.");
            RunAsOneUndoStep(() => PrefabUtility.RevertPrefabInstance(go, InteractionMode.UserAction));
            return DescribeOverrides(go, "Overrides reverted to prefab asset defaults");
        }


        private static JToken GetPrefabOverrides(JToken p) => DescribeOverrides(ResolvePrefabInstance(p), null);


        /// <summary>One stored value of a prefab instance, with the scene object that has it (null if that object is gone).</summary>
        private sealed class PrefabOverride
        {
            public UnityEngine.Object SceneObject;
            public PropertyModification Modification;
            public bool IsDefault;

            public GameObject Owner => SceneObject is Component component ? component.gameObject : SceneObject as GameObject;

            public string Path => Modification.propertyPath;

            public bool IsOn(string typeName) => string.IsNullOrWhiteSpace(typeName)
                || SceneObject.GetType().Name == typeName || SceneObject.GetType().FullName == typeName;
        }

        private static void RequireInstanceId(JToken p)
        {
            JToken id = (p as JObject)?["instance_id"];
            if (id == null || id.Type == JTokenType.Null) throw new Exception("instance_id required");
        }

        /// <summary>An ignored argument would turn "this one" into "everything", so apply and revert refuse it.</summary>
        private static void RefuseOtherArguments(JToken p, string method, params string[] known)
        {
            RequireInstanceId(p);
            string[] others = ((JObject)p).Properties()
                .Where(argument => argument.Value.Type != JTokenType.Null && !known.Contains(argument.Name))
                .Select(argument => $"'{argument.Name}'").ToArray();
            if (others.Length == 0) return;
            // property_name is accepted as another name for property_path, but not advertised.
            string takes = string.Join(", ", known.Where(name => name != "property_name"));
            throw new Exception($"{method} does not take {string.Join(", ", others)}. It takes: {takes}. Nothing was changed.");
        }

        private static GameObject ResolvePrefabInstance(JToken p)
        {
            RequireInstanceId(p);
            var go = IdToObject(ExtractId(p)) as GameObject;
            if (go == null) throw new Exception($"GameObject {p["instance_id"].ToString(Formatting.None)} not found. Nothing was changed.");
            if (!PrefabUtility.IsPartOfPrefabInstance(go))
                throw new Exception($"GameObject '{go.name}' is not a prefab instance. Nothing was changed.");
            return go;
        }

        private static void RequireSceneInstance(GameObject go)
        {
            if (!PrefabUtility.IsPartOfNonAssetPrefabInstance(go))
                throw new Exception($"'{go.name}' is inside a prefab file, not in a scene. Nothing was changed.");
            if (PrefabUtility.IsPrefabAssetMissing(go))
                throw new Exception($"The prefab file of '{go.name}' is missing. Nothing was changed.");
        }

        /// <summary>Unity applies and reverts the whole outermost instance, also for the id of a child.</summary>
        private static void RequireOutermostRoot(GameObject go, string hint)
        {
            GameObject root = PrefabUtility.GetOutermostPrefabInstanceRoot(go);
            if (root == go) return;
            throw new Exception($"'{go.name}' is only a part of the prefab instance '{root.name}' "
                + $"(instance_id {root.GetRawId().ToString(CultureInfo.InvariantCulture)}), and this call acts on the whole instance. "
                + $"Send that id if you want this.{hint} Nothing was changed.");
        }

        /// <summary>Runs a revert as an Undo step of its own, and takes back what was done so far if Unity throws.</summary>
        private static void RunAsOneUndoStep(Action revert)
        {
            // A change that still waits for its flush belongs to the step before this one.
            Undo.FlushUndoRecordObjects();
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            try
            {
                revert();
            }
            catch (Exception e)
            {
                Undo.RevertAllDownToGroup(group);
                throw new Exception($"{e.Message} Nothing was changed.", e);
            }
            Undo.IncrementCurrentGroup();
        }

        private static JToken RevertOneOverride(GameObject go, string path, string componentName)
        {
            UnityEngine.Object target = FindOverrideTarget(go, path, componentName);
            string type = target.GetType().Name;
            string rest = string.Empty;
            using (var serialized = new SerializedObject(target))
            {
                OverridePath wanted = ResolveOverridePath(serialized, path);
                if (wanted.Field == null || serialized.FindProperty(wanted.Field) == null)
                    throw new Exception(ExplainNoProperty(path, type, wanted.Field));
                RefuseSharedObject(wanted, type);
                RefusePartOfRotation(serialized, wanted.Field, path);
                if (AnimationMode.InAnimationMode())
                    throw new Exception("A single override cannot be reverted in Animation Mode. "
                        + "Close the preview of the Animation window first. Nothing was changed.");
                string title = $"'{path}' of {type} on '{go.name}'";
                List<StoredRow> before = RecordBeforeRevert(go, serialized, wanted, title);
                RunAsOneUndoStep(() =>
                {
                    Undo.RegisterCompleteObjectUndo(target, "Revert Prefab Override");
                    rest = RevertPath(go, serialized, wanted, before, title);
                });
            }
            return DescribeOverrides(go, $"Reverted '{path}' of {type} on '{go.name}'{rest}");
        }

        /// <summary>The one object whose override is meant; any doubt is an error, because a guess could drop a wanted change.</summary>
        private static UnityEngine.Object FindOverrideTarget(GameObject go, string path, string componentName)
        {
            List<PrefabOverride> own = ReadOverrides(go).Where(item => item.Owner == go).ToList();
            var fitting = new List<PrefabOverride>();
            foreach (var group in own.Where(item => item.IsOn(componentName)).GroupBy(item => item.SceneObject))
            {
                using (var serialized = new SerializedObject(group.Key))
                    fitting.AddRange(group.Where(ResolveOverridePath(serialized, path).Covers));
            }

            UnityEngine.Object[] targets = fitting.Where(item => !item.IsDefault).Select(item => item.SceneObject).Distinct().ToArray();
            if (targets.Length != 1) throw new Exception(ExplainNoSingleTarget(go, path, componentName, own, fitting));
            RefuseSizeOfChangedList(path, own.Where(item => item.SceneObject == targets[0]).ToList(), fitting);
            return targets[0];
        }

        private static void RefuseSizeOfChangedList(string path, List<PrefabOverride> ofTarget, List<PrefabOverride> fitting)
        {
            const string sizeEnd = ".Array.size";
            if (!path.EndsWith(sizeEnd, StringComparison.Ordinal)) return;
            // The stored path is another one than the requested path for a list inside a [SerializeReference] object.
            IEnumerable<string> lists = fitting.Select(item => item.Path.Substring(0, item.Path.Length - sizeEnd.Length));
            if (!lists.Any(list => ofTarget.Any(item => item.Path.StartsWith(list + ".Array.data[", StringComparison.Ordinal)))) return;
            throw new Exception($"'{path}' is the size of a list, and entries of this list are overridden too. "
                + $"Reverting only the size could drop them. Revert '{path.Substring(0, path.Length - sizeEnd.Length)}' "
                + "to take back the whole list. Nothing was changed.");
        }

        /// <summary>An id names an object. If several fields hold it, nobody knows which of them should be reverted.</summary>
        private static void RefuseSharedObject(OverridePath wanted, string type)
        {
            if (wanted.Holders.Count < 2) return;
            throw new Exception($"'{wanted.Requested}' is an object that several fields of {type} hold: "
                + $"{string.Join(", ", wanted.Holders.Take(10).Select(link => link.Path))}. "
                + "Revert one of these fields, or one value of the object. Nothing was changed.");
        }

        /// <summary>Unity normalises a quaternion, so a revert of one part would change the other three.</summary>
        private static void RefusePartOfRotation(SerializedObject serialized, string field, string path)
        {
            string whole = ParentPath(field);
            if (whole.Length == 0 || serialized.FindProperty(whole)?.propertyType != SerializedPropertyType.Quaternion) return;
            throw new Exception($"'{path}' is one of the four parts of a rotation, and they depend on each other. "
                + $"Reverting only one would change the others. Revert '{ParentPath(path)}' to take back the whole rotation. Nothing was changed.");
        }

        private static string ExplainNoProperty(string path, string type, string field)
        {
            if (field == null)
                return $"'{path}' is stored as an override, but no field of {type} holds this object now. "
                    + "Revert the field that holds the reference, if list_overrides shows it. Nothing was changed.";
            return $"'{path}' is stored as an override, but {type} has no such property. "
                + "Only a revert without property_path removes it. Nothing was changed.";
        }

        private static string ParentPath(string path)
        {
            int dot = path.LastIndexOf('.');
            return dot < 0 ? string.Empty : path.Substring(0, dot);
        }

        private static string ExplainNoSingleTarget(GameObject go, string path, string componentName,
            List<PrefabOverride> own, List<PrefabOverride> fitting)
        {
            UnityEngine.Object[] targets = fitting.Where(item => !item.IsDefault).Select(item => item.SceneObject).Distinct().ToArray();
            if (targets.Length > 1)
            {
                Type[] types = targets.Select(target => target.GetType()).Distinct().ToArray();
                if (types.Length == 1)
                    return $"'{path}' is overridden on {targets.Length} components of the type {types[0].Name} on '{go.name}', "
                        + "and this call cannot tell them apart. Nothing was changed.";
                bool sameShortName = types.Select(type => type.Name).Distinct().Count() < types.Length;
                string names = string.Join(", ", types.Select(type => sameShortName ? type.FullName : type.Name));
                return $"'{path}' is overridden on several components of '{go.name}': {names}. Add component_name. Nothing was changed.";
            }

            if (fitting.Count > 0)
                return $"'{path}' on '{go.name}' is a default override: it belongs to the instance, and a revert leaves it as it is. "
                    + "Set the value instead. Nothing was changed.";

            const int limit = 10;
            string on = string.IsNullOrWhiteSpace(componentName) ? string.Empty : $" on {componentName}";
            string[] others = own.Where(item => !item.IsDefault)
                .Select(item => $"{item.SceneObject.GetType().Name} {item.Path}").ToArray();
            if (others.Length == 0)
                return $"'{go.name}' has no override '{path}'{on}. It has none. "
                    + "Use list_overrides, and the instance_id of its row. Nothing was changed.";
            string more = others.Length > limit ? $" and {others.Length - limit} more" : string.Empty;
            return $"'{go.name}' has no override '{path}'{on}. It has: {string.Join(", ", others.Take(limit))}{more}. Nothing was changed.";
        }

        /// <summary>Every stored value of the whole outermost instance. Unity names the object in the prefab file, not in the scene.</summary>
        private static List<PrefabOverride> ReadOverrides(GameObject go)
        {
            GameObject root = OutermostRoot(go);
            var instanceOf = new Dictionary<UnityEngine.Object, UnityEngine.Object>();
            foreach (UnityEngine.Object item in ObjectsOfInstance(root))
            {
                var source = PrefabUtility.GetCorrespondingObjectFromSource(item);
                if (source != null) instanceOf[source] = item;
            }

            var modifications = PrefabUtility.GetPropertyModifications(root) ?? Array.Empty<PropertyModification>();
            return modifications.Select(modification => new PrefabOverride
            {
                SceneObject = modification.target != null && instanceOf.TryGetValue(modification.target, out var item) ? item : null,
                Modification = modification,
                IsDefault = PrefabUtility.IsDefaultOverride(modification)
            }).ToList();
        }

        // Another instance of the same prefab can hang below this one, and its objects have the same source.
        private static IEnumerable<UnityEngine.Object> ObjectsOfInstance(GameObject root) =>
            root.GetComponentsInChildren<Transform>(true).Where(part => PrefabUtility.GetOutermostPrefabInstanceRoot(part) == root)
                .SelectMany(part => part.GetComponents<Component>().Where(c => c != null).Append<UnityEngine.Object>(part.gameObject));

        private static GameObject OutermostRoot(GameObject go)
        {
            GameObject root = PrefabUtility.GetOutermostPrefabInstanceRoot(go);
            return root != null ? root : go;
        }

        /// <summary>The answer of all three override methods: the state of the whole outermost instance as it is now.</summary>
        private static JObject DescribeOverrides(GameObject go, string message)
        {
            GameObject root = OutermostRoot(go);
            List<PrefabOverride> overrides = ReadOverrides(root);
            var lists = new JObject
            {
                ["property_modifications"] = new JArray(overrides.Where(item => !item.IsDefault).Select(DescribeOverride)),
                ["added_components"] = new JArray(PrefabUtility.GetAddedComponents(root).Select(item => TypeName(item.instanceComponent))),
                ["removed_components"] = new JArray(PrefabUtility.GetRemovedComponents(root).Select(item => TypeName(item.assetComponent))),
                ["added_game_objects"] = new JArray(PrefabUtility.GetAddedGameObjects(root).Select(item => item.instanceGameObject.name)),
                ["removed_game_objects"] = new JArray(PrefabUtility.GetRemovedGameObjects(root).Select(item => item.assetGameObject.name))
            };

            var result = new JObject { ["status"] = "Success" };
            if (message != null) result["message"] = message;
            result["has_overrides"] = lists.PropertyValues().Any(list => list.HasValues);
            result.Merge(lists);
            result["default_overrides"] = overrides.Count(item => item.IsDefault);
            return result;
        }

        private static JObject DescribeOverride(PrefabOverride item)
        {
            PropertyModification modification = item.Modification;
            GameObject owner = item.Owner;
            return new JObject
            {
                ["instance_id"] = owner != null ? new JValue(owner.GetRawId()) : JValue.CreateNull(),
                ["object"] = owner != null ? owner.name : null,
                ["target_type"] = TypeName(item.SceneObject != null ? item.SceneObject : modification.target),
                ["property_path"] = item.Path,
                // For a reference Unity's text is empty.
                ["value"] = modification.objectReference != null ? modification.objectReference.name : modification.value
            };
        }

        private static string TypeName(UnityEngine.Object item) => item != null ? item.GetType().Name : null;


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
