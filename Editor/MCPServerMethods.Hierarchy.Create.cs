using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace UnityMCP.Editor
{
    public static partial class MCPServerMethods
    {
        /// <summary>Creates a full hierarchy of objects and components in one call.</summary>
        private static JToken CreateHierarchy(JToken p)
        {
            var parent = p["parent_id"] != null ? MCPServerMethods.IdToObject(MCPServerMethods.ExtractId(p, "parent_id")) as GameObject : null;
            var tree = p["tree"];
            if (tree == null) throw new System.Exception("tree required");

            var errors = new JArray();
            GameObject root = CreateHierarchyRecursive(tree, parent?.transform, errors);
            var answer = new JObject { ["status"] = errors.Count == 0 ? "Success" : "Partial", ["data"] = SerializeGameObject(root) };
            if (errors.Count > 0) answer["errors"] = errors;
            return answer;
        }

        private static GameObject CreateHierarchyRecursive(JToken node, Transform parent, JArray errors)
        {
            string name = node["name"]?.ToString() ?? "New GameObject";
            GameObject go = new GameObject(name);
            Undo.RegisterCreatedObjectUndo(go, "Create Hierarchy");
            if (parent != null)
            {
                go.transform.SetParent(parent, false);
                go.layer = parent.gameObject.layer;
            }

            AddComponentsToHierarchyObject(go, node["components"] as JArray);
            ApplyPropertiesToHierarchyObject(go, node["properties"] as JObject, errors);
            AddChildrenToHierarchyObject(go, node["children"] as JArray, errors);

            return go;
        }

        private static void AddComponentsToHierarchyObject(GameObject go, JArray components)
        {
            if (components == null) return;
            foreach (var c in components)
            {
                Type type = FindComponentType(c.ToString());
                if (type != null) Undo.AddComponent(go, type);
            }
        }

        private static void ApplyPropertiesToHierarchyObject(GameObject go, JObject properties, JArray errors)
        {
            if (properties == null) return;

            var componentsList = UnityEngine.Pool.ListPool<Component>.Get();
            try
            {
                go.GetComponents(componentsList);

                foreach (var compPair in properties)
                {
                    Component comp = FindMatchingComponent(componentsList, compPair.Key);
                    if (comp == null) continue;

                    var data = compPair.Value as JObject;
                    if (data == null) continue;

                    ApplyPropertiesToNewComponent(comp, compPair.Key, data, errors);
                }
            }
            finally
            {
                UnityEngine.Pool.ListPool<Component>.Release(componentsList);
            }
        }

        /// <summary>Writes the values of one component. A value that cannot be written becomes an entry in <paramref name="errors"/>.</summary>
        private static void ApplyPropertiesToNewComponent(Component comp, string sentName, JObject data, JArray errors)
        {
            var so = new SerializedObject(comp);
            var written = new List<KeyValuePair<string, JToken>>();
            foreach (var propPair in data)
            {
                SerializedProperty sp = so.FindProperty(propPair.Key);
                if (sp == null) continue;
                try { ApplyValueOrRestore(so, sp, propPair.Value, written); }
                catch (Exception e)
                {
                    errors.Add(new JObject { ["object"] = comp.gameObject.name, ["component"] = sentName, ["field"] = propPair.Key, ["error"] = e.Message });
                }
            }
            so.ApplyModifiedProperties();
        }

        private static Component FindMatchingComponent(List<Component> components, string targetName)
        {
            foreach (var c in components)
            {
                if (c == null) continue;
                var type = c.GetType();
                string typeName = GetTypeName(type);
                if (typeName == targetName || type.FullName == targetName)
                {
                    return c;
                }
            }
            return null;
        }

        private static void AddChildrenToHierarchyObject(GameObject go, JArray children, JArray errors)
        {
            if (children == null) return;
            foreach (var childNode in children)
            {
                CreateHierarchyRecursive(childNode, go.transform, errors);
            }
        }
    }
}
