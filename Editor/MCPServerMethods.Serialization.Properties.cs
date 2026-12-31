using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Newtonsoft.Json.Linq;

namespace UnityMCP.Editor
{
    public static partial class MCPServerMethods
    {
        private const int MaxManagedReferenceDepth = 20;

        // Managed objects already written out below one top-level property: id -> path of the first place.
        private sealed class ManagedReferenceWalk
        {
            internal readonly Dictionary<long, string> Shown;
            internal int Depth;

            internal ManagedReferenceWalk(ManagedReferenceWalk parent = null)
            {
                Shown = parent == null ? new Dictionary<long, string>() : new Dictionary<long, string>(parent.Shown);
                Depth = parent?.Depth ?? 0;
            }
        }

        private static JToken SerializeProperty(SerializedProperty prop, bool detailed = false, ManagedReferenceWalk walk = null)
        {
            JToken value = JValue.CreateNull();
            switch (prop.propertyType)
            {
                case SerializedPropertyType.Integer: value = prop.intValue; break;
                case SerializedPropertyType.Boolean: value = prop.boolValue; break;
                case SerializedPropertyType.Float: value = prop.floatValue; break;
                case SerializedPropertyType.String: value = prop.stringValue; break;
                case SerializedPropertyType.Color: value = "#" + ColorUtility.ToHtmlStringRGBA(prop.colorValue); break;
                case SerializedPropertyType.Enum: value = prop.enumNames.Length > 0 && prop.enumValueIndex >= 0 && prop.enumValueIndex < prop.enumNames.Length ? prop.enumNames[prop.enumValueIndex] : prop.enumValueIndex.ToString(); break;
                case SerializedPropertyType.Vector2: value = new JObject { ["x"] = prop.vector2Value.x, ["y"] = prop.vector2Value.y }; break;
                case SerializedPropertyType.Vector3: value = new JObject { ["x"] = prop.vector3Value.x, ["y"] = prop.vector3Value.y, ["z"] = prop.vector3Value.z }; break;
                case SerializedPropertyType.Vector4: value = new JObject { ["x"] = prop.vector4Value.x, ["y"] = prop.vector4Value.y, ["z"] = prop.vector4Value.z, ["w"] = prop.vector4Value.w }; break;
                case SerializedPropertyType.Quaternion: value = new JObject { ["x"] = prop.quaternionValue.x, ["y"] = prop.quaternionValue.y, ["z"] = prop.quaternionValue.z, ["w"] = prop.quaternionValue.w }; break;
                case SerializedPropertyType.Rect: value = new JObject { ["x"] = prop.rectValue.x, ["y"] = prop.rectValue.y, ["width"] = prop.rectValue.width, ["height"] = prop.rectValue.height }; break;
                case SerializedPropertyType.Bounds: value = new JObject { ["center"] = new JObject { ["x"] = prop.boundsValue.center.x, ["y"] = prop.boundsValue.center.y, ["z"] = prop.boundsValue.center.z }, ["size"] = new JObject { ["x"] = prop.boundsValue.size.x, ["y"] = prop.boundsValue.size.y, ["z"] = prop.boundsValue.size.z } }; break;
                case SerializedPropertyType.ObjectReference:
                    var obj = prop.objectReferenceValue;
                    if (obj != null) value = new JObject { ["instance_id"] = obj.GetRawId(), ["name"] = obj.name, ["type"] = obj.GetType().Name };
                    break;
                case SerializedPropertyType.ManagedReference:
                    value = SerializeManagedReference(prop, detailed, walk);
                    break;
                default: value = SerializeComplexProperty(prop, detailed, walk); break;
            }

            if (detailed)
            {
                return new JObject
                {
                    ["value"] = value,
                    ["type"] = prop.type,
                    ["propertyType"] = prop.propertyType.ToString(),
                    ["displayName"] = prop.displayName,
                    ["tooltip"] = prop.tooltip
                };
            }
            return value;
        }

        private static JToken SerializeManagedReference(SerializedProperty prop, bool detailed, ManagedReferenceWalk walk = null)
        {
            walk = walk ?? new ManagedReferenceWalk();
            if (prop.managedReferenceValue == null) return JValue.CreateNull();

            JObject result = new JObject();
            result["_type"] = prop.managedReferenceFullTypename;
            long id = prop.managedReferenceId;
            if (walk.Shown.TryGetValue(id, out string firstPath))
            {
                result["_same_as"] = firstPath;
                return result;
            }
            if (walk.Depth >= MaxManagedReferenceDepth)
            {
                result["_truncated"] = true;
                return result;
            }

            walk.Shown[id] = prop.propertyPath;
            walk.Depth++;
            AddChildren(result, prop, detailed, walk);
            walk.Depth--;
            return result;
        }

        private static void AddChildren(JObject target, SerializedProperty prop, bool detailed, ManagedReferenceWalk walk)
        {
            SerializedProperty child = prop.Copy();
            SerializedProperty end = prop.GetEndProperty();
            bool enter = true;
            while (child.Next(enter))
            {
                enter = false;
                // EqualContents compares the data, not the path: in a circle a child inside prop can equal the end.
                bool inside = child.depth > prop.depth
                    || child.propertyPath.StartsWith(prop.propertyPath + ".", System.StringComparison.Ordinal);
                if (!inside && SerializedProperty.EqualContents(child, end)) break;

                // The end skips hidden fields, so a hidden sibling is listed here too. Its own place comes later,
                // so what this copy shows must not count as written out, and it must not replace a real field of the
                // same name in which a repeated object was cut. Other fields are replaced, as they always were.
                if (!inside && HasCut(target[child.name])) continue;
                target[child.name] = SerializeProperty(child, detailed, inside ? walk : new ManagedReferenceWalk(walk));
            }
        }

        private static bool HasCut(JToken value)
        {
            return value is JContainer container && container.DescendantsAndSelf().OfType<JObject>().Any(o =>
                o.Count == 2 && o["_type"] != null && (o["_same_as"] != null || o["_truncated"] != null));
        }

        private static JToken SerializeComplexProperty(SerializedProperty prop, bool detailed, ManagedReferenceWalk walk = null)
        {
            walk = walk ?? new ManagedReferenceWalk();
            if (prop.isArray && prop.propertyType != SerializedPropertyType.String)
            {
                JArray arr = new JArray();
                for (int i = 0; i < prop.arraySize; i++)
                {
                    arr.Add(SerializeProperty(prop.GetArrayElementAtIndex(i), detailed, walk));
                }
                return arr;
            }

            if (prop.propertyType == SerializedPropertyType.Generic)
            {
                JObject dict = new JObject();
                AddChildren(dict, prop, detailed, walk);
                return dict;
            }

            return prop.propertyType.ToString();
        }
    }
}
