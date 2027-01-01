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

        /// <summary>
        /// About how many characters one answer may spend on managed objects that it repeats. Unity lists a hidden
        /// field a second time below the object in front of it, so an object can be written again at every level, and
        /// each level doubles the answer. What is written at its own place, and the first such copy of an object, is
        /// not counted and never cut, so an answer without repeats is not affected, whatever its size.
        /// The value keeps an answer that used to reach hundreds of megabytes near one megabyte.
        /// </summary>
        private const int MaxRepeatedCharacters = 500000;

        /// <summary>What one answer has spent on repeated objects. All fields and components of an answer share it.</summary>
        internal sealed class AnswerBudget
        {
            private readonly long limit;
            private long spent;

            internal AnswerBudget(long limit = MaxRepeatedCharacters) => this.limit = limit;

            internal bool IsUsedUp => spent >= limit;

            internal void Spend(int characters) => spent += characters;
        }

        /// <summary>What is known while one top-level property is written.</summary>
        private sealed class ManagedReferenceWalk
        {
            /// <summary>Managed objects already written out: id -> path of the first place.</summary>
            internal readonly Dictionary<long, string> Shown;
            /// <summary>Paths of the managed objects around the current place.</summary>
            internal readonly List<string> Open;

            private readonly ManagedReferenceWalk top;
            private readonly List<(JObject Target, string Name, JToken Value)> replacements = new List<(JObject, string, JToken)>();
            private readonly AnswerBudget budget;
            private readonly HashSet<long> copied = new HashSet<long>();
            private int openRepeats;
            private bool cut;

            internal ManagedReferenceWalk(AnswerBudget budget)
            {
                this.budget = budget;
                Shown = new Dictionary<long, string>();
                Open = new List<string>();
                top = this;
            }

            /// <summary>A walk of its own for a field that Unity lists at a wrong place. Its depth is that of its real place.</summary>
            internal ManagedReferenceWalk(ManagedReferenceWalk outer, string path)
            {
                Shown = new Dictionary<long, string>(outer.Shown);
                Open = outer.Open.Where(open => path.StartsWith(open + ".", System.StringComparison.Ordinal)).ToList();
                top = outer.top;
            }

            /// <summary>True as soon as one object of the whole answer was written as _same_as or _truncated.</summary>
            internal bool HasCut => top.cut;

            internal void MarkCut() => top.cut = true;

            /// <summary>True if this walk is a copy at a wrong place, and an earlier copy already wrote the object in full.</summary>
            internal bool IsRepeat(long id) => this != top && top.copied.Contains(id);

            internal bool BudgetIsUsedUp => top.budget.IsUsedUp;

            internal void Enter(long id, string path, bool repeat)
            {
                Shown[id] = path;
                Open.Add(path);
                if (this != top) top.copied.Add(id);
                if (repeat) top.openRepeats++;
            }

            internal void Leave(bool repeat)
            {
                Open.RemoveAt(Open.Count - 1);
                if (repeat) top.openRepeats--;
            }

            /// <summary>Counts what was just written, if it is inside a repeated object.</summary>
            internal void Count(SerializedProperty prop, JToken value, bool detailed)
            {
                if (top.openRepeats == 0) return;
                const int shortValue = 16, wrapper = 80;
                int length = prop.name.Length + ((value as JValue)?.Value is string text ? text.Length : shortValue);
                if (value is JObject marker) length += ((string)(marker["_type"] as JValue))?.Length ?? 0;
                if (value is JObject place) length += ((string)(place["_same_as"] as JValue))?.Length ?? 0;
                if (detailed) length += wrapper + prop.type.Length + prop.displayName.Length + prop.tooltip.Length;
                top.budget.Spend(length);
            }

            internal void ReplaceIfNothingIsCut(JObject target, string name, JToken value) => top.replacements.Add((target, name, value));

            internal void Finish()
            {
                if (cut) return;
                foreach (var (target, name, value) in replacements) target[name] = value;
            }
        }

        /// <summary>Writes one top-level property. Every property of the same answer gets the same <paramref name="budget"/>.</summary>
        internal static JToken SerializeField(SerializedProperty prop, bool detailed, AnswerBudget budget)
        {
            var walk = new ManagedReferenceWalk(budget);
            JToken answer = SerializeProperty(prop, detailed, walk);
            walk.Finish();
            return answer;
        }

        private static JToken SerializeProperty(SerializedProperty prop, bool detailed = false, ManagedReferenceWalk walk = null)
        {
            if (walk == null)
            {
                return SerializeField(prop, detailed, new AnswerBudget());
            }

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

            walk.Count(prop, value, detailed);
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

        private static JToken SerializeManagedReference(SerializedProperty prop, bool detailed, ManagedReferenceWalk walk)
        {
            if (prop.managedReferenceValue == null) return JValue.CreateNull();

            JObject result = new JObject();
            result["_type"] = prop.managedReferenceFullTypename;
            long id = prop.managedReferenceId;
            if (walk.Shown.TryGetValue(id, out string firstPath))
            {
                result["_same_as"] = firstPath;
                walk.MarkCut();
                return result;
            }
            if (walk.Open.Count >= MaxManagedReferenceDepth)
            {
                result["_truncated"] = true;
                walk.MarkCut();
                return result;
            }

            bool repeat = walk.IsRepeat(id);
            if (repeat && walk.BudgetIsUsedUp)
            {
                result["_truncated"] = true;
                result["_reason"] = "answer_size";
                walk.MarkCut();
                return result;
            }

            walk.Enter(id, prop.propertyPath, repeat);
            AddChildren(result, prop, detailed, walk);
            walk.Leave(repeat);
            return result;
        }

        private static void AddChildren(JObject target, SerializedProperty prop, bool detailed, ManagedReferenceWalk walk)
        {
            SerializedProperty child = prop.Copy();
            SerializedProperty end = prop.GetEndProperty();
            var own = new HashSet<string>();
            bool enter = true;
            while (child.Next(enter))
            {
                enter = false;
                // EqualContents compares the data, not the path: in a circle a child inside prop can equal the end.
                bool inside = child.depth > prop.depth
                    || child.propertyPath.StartsWith(prop.propertyPath + ".", System.StringComparison.Ordinal);
                if (inside)
                {
                    own.Add(child.name);
                    target[child.name] = SerializeProperty(child, detailed, walk);
                    continue;
                }
                if (SerializedProperty.EqualContents(child, end)) break;

                // The end skips hidden fields, so a hidden field behind prop is listed here too. Its own place comes
                // later, so what this copy shows must not count as written out. If it has the name of a field of prop,
                // it used to replace that field. That answer stays as it was only where nothing is cut.
                if (own.Contains(child.name) && walk.HasCut) continue;
                JToken copy = SerializeProperty(child, detailed, new ManagedReferenceWalk(walk, child.propertyPath));
                if (own.Contains(child.name)) walk.ReplaceIfNothingIsCut(target, child.name, copy);
                else target[child.name] = copy;
            }
        }

        private static JToken SerializeComplexProperty(SerializedProperty prop, bool detailed, ManagedReferenceWalk walk)
        {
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
