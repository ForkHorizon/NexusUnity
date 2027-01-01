using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace UnityMCP.Editor
{
    public static partial class MCPServerMethods
    {
        private const int MaxManagedReferenceDepth = 20;

        /// <summary>
        /// How many characters of JSON the copies in one answer may take. Unity lists a hidden field a second time below
        /// the struct or object in front of it, and that copy has copies of its own: each level can double the answer.
        /// Everything that is written in a copy counts, also if it is dropped later, so this limits the work too. An
        /// answer that writes no more than this is never changed. What stands at its own place is not counted and never
        /// cut. The value keeps an answer that used to reach hundreds of megabytes near half a megabyte more than its
        /// own content.
        /// </summary>
        private const int MaxCopiedCharacters = 500000;

        /// <summary>A single value in a copy is only cut if it is longer than this. What replaces it is not much shorter.</summary>
        private const int MaxShortValue = 200;

        /// <summary>What was written in the copies of one answer. It only goes up. All fields and components of an answer share it.</summary>
        internal sealed class AnswerBudget
        {
            private readonly long limit;

            internal AnswerBudget(long limit = MaxCopiedCharacters)
            {
                this.limit = limit;
                IsUsedUp = limit < 0;
            }

            internal long Spent { get; private set; }

            /// <summary>How many properties were written, copies and own places. Only tests read it, and they set a maximum.</summary>
            internal long Properties { get; private set; }

            internal long MaxProperties { private get; set; } = long.MaxValue;

            internal bool IsUsedUp { get; private set; }

            internal bool HasRoomFor(long characters) => Spent + characters <= limit;

            internal void Spend(long characters)
            {
                Spent += characters;
                if (Spent > limit) UseUp();
            }

            internal void UseUp() => IsUsedUp = true;

            internal void CountProperty()
            {
                if (++Properties > MaxProperties) throw new System.InvalidOperationException("More properties written than a test allows.");
            }
        }

        /// <summary>What is known while one top-level property is written.</summary>
        private sealed class ManagedReferenceWalk
        {
            /// <summary>Managed objects already written out: id -> path of the first place.</summary>
            internal readonly Dictionary<long, string> Shown;
            /// <summary>Paths of the managed objects around the current place.</summary>
            internal readonly List<string> Open;

            private readonly ManagedReferenceWalk top;
            private readonly string copyPath;
            private readonly List<(JObject Target, string Name, JToken Value)> replacements = new List<(JObject, string, JToken)>();
            private readonly AnswerBudget budget;
            private readonly bool isDroppedAfterCut;
            private bool cut;

            internal ManagedReferenceWalk(AnswerBudget budget)
            {
                this.budget = budget;
                Shown = new Dictionary<long, string>();
                Open = new List<string>();
                top = this;
            }

            /// <summary>A walk of its own for a field that Unity lists at a wrong place. Its depth is that of its real place.</summary>
            internal ManagedReferenceWalk(ManagedReferenceWalk outer, string path, bool replacesOwnField)
            {
                budget = outer.budget;
                // After the limit no object is written in a copy, so nothing is added to Shown.
                Shown = budget.IsUsedUp ? outer.Shown : new Dictionary<long, string>(outer.Shown);
                Open = outer.Open.Where(open => path.StartsWith(open + ".", System.StringComparison.Ordinal)).ToList();
                top = outer.top;
                copyPath = path;
                isDroppedAfterCut = outer.isDroppedAfterCut || replacesOwnField;
            }

            /// <summary>True as soon as one object of the whole answer was written as _same_as or _truncated.</summary>
            internal bool HasCut => top.cut;

            /// <summary>True if this walk writes a copy that must end: the limit is reached, or the copy will be dropped.</summary>
            internal bool MustStop => this != top && (budget.IsUsedUp || (isDroppedAfterCut && HasCut));

            internal bool IsStartOfCopy(SerializedProperty prop) => prop.propertyPath == copyPath;

            internal void MarkCut() => top.cut = true;

            internal void CountProperty() => budget.CountProperty();

            /// <summary>Counts JSON that was written, if this walk writes a copy.</summary>
            internal void Count(long characters)
            {
                if (this != top) budget.Spend(characters);
            }

            internal JToken CountValue(SerializedProperty prop, JToken value)
            {
                if (this == top) return value;
                int length = Length(value);
                if (length > MaxShortValue && !budget.HasRoomFor(length))
                {
                    // It ends all copies: reading such a value again in each of them could take minutes.
                    budget.UseUp();
                    return CutForSize(prop.type);
                }
                budget.Spend(length);
                return value;
            }

            internal JObject CutForSize(string type)
            {
                MarkCut();
                var marker = new JObject { ["_type"] = type, ["_truncated"] = true, ["_reason"] = "answer_size" };
                Count(Length(marker));
                return marker;
            }

            internal void Place(JObject target, string name, JToken value)
            {
                Count(name.Length + (target.Count > 0 ? 4 : 3));
                target[name] = value;
            }

            internal void ReplaceIfNothingIsCut(JObject target, string name, JToken value) => top.replacements.Add((target, name, value));

            internal void Finish()
            {
                if (cut) return;
                foreach (var (target, name, value) in replacements) target[name] = value;
            }
        }

        /// <summary>Counts characters instead of keeping them.</summary>
        private sealed class LengthWriter : TextWriter
        {
            internal int Length;

            internal LengthWriter() : base(CultureInfo.InvariantCulture) { }

            public override Encoding Encoding => Encoding.Unicode;

            public override void Write(char value) => Length++;

            public override void Write(char[] buffer, int index, int count) => Length += count;

            public override void Write(string value) => Length += value?.Length ?? 0;
        }

        private static int Length(JToken value)
        {
            var writer = new LengthWriter();
            value.WriteTo(new JsonTextWriter(writer));
            return writer.Length;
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

            walk.CountProperty();
            JToken value = JValue.CreateNull();
            bool countsItself = false;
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
                    countsItself = true;
                    break;
                default:
                    value = SerializeComplexProperty(prop, detailed, walk);
                    countsItself = true;
                    break;
            }

            if (!countsItself) value = walk.CountValue(prop, value);
            if (detailed)
            {
                var details = new JObject
                {
                    ["value"] = null,
                    ["type"] = prop.type,
                    ["propertyType"] = prop.propertyType.ToString(),
                    ["displayName"] = prop.displayName,
                    ["tooltip"] = prop.tooltip
                };
                walk.Count(Length(details) - Length(details["value"]));
                details["value"] = value;
                return details;
            }
            return value;
        }

        private static JToken SerializeManagedReference(SerializedProperty prop, bool detailed, ManagedReferenceWalk walk)
        {
            if (prop.managedReferenceValue == null) return walk.CountValue(prop, JValue.CreateNull());

            JObject result = new JObject();
            result["_type"] = prop.managedReferenceFullTypename;
            long id = prop.managedReferenceId;
            bool isShown = walk.Shown.TryGetValue(id, out string firstPath);
            if (isShown || walk.Open.Count >= MaxManagedReferenceDepth)
            {
                if (isShown) result["_same_as"] = firstPath;
                else result["_truncated"] = true;
                walk.MarkCut();
                walk.Count(Length(result));
                return result;
            }
            if (walk.MustStop) return walk.CutForSize(prop.managedReferenceFullTypename);

            walk.Count(Length(result));
            walk.Shown[id] = prop.propertyPath;
            walk.Open.Add(prop.propertyPath);
            AddChildren(result, prop, detailed, walk);
            walk.Open.RemoveAt(walk.Open.Count - 1);
            return result;
        }

        private static void AddChildren(JObject target, SerializedProperty prop, bool detailed, ManagedReferenceWalk walk)
        {
            SerializedProperty child = prop.Copy();
            var own = new HashSet<string>();
            bool more = child.Next(true);
            // The path is asked too: in a circle a child inside prop can equal the end.
            while (more && (child.depth > prop.depth || child.propertyPath.StartsWith(prop.propertyPath + ".", System.StringComparison.Ordinal)))
            {
                own.Add(child.name);
                walk.Place(target, child.name, SerializeProperty(child, detailed, walk));
                more = child.Next(false);
            }
            if (!more) return;

            // The end skips hidden fields, so a hidden field behind prop is listed here too. Its own place comes
            // later, so what this copy shows must not count as written out. If it has the name of a field of prop,
            // it used to replace that field. That answer stays as it was only where nothing is cut.
            foreach (SerializedProperty misplaced in LastOfEachName(child, prop.GetEndProperty()))
            {
                bool isOwnName = own.Contains(misplaced.name);
                if (isOwnName && walk.HasCut) continue;
                var copyWalk = new ManagedReferenceWalk(walk, misplaced.propertyPath, isOwnName);
                JToken copy = SerializeProperty(misplaced, detailed, copyWalk);
                if (isOwnName) walk.ReplaceIfNothingIsCut(target, misplaced.name, copy);
                else copyWalk.Place(target, misplaced.name, copy);
            }
        }

        /// <summary>
        /// The properties from <paramref name="first"/> up to <paramref name="end"/>. Of several with one name only the
        /// last stays in the answer. The elements of a hidden list all have the same name, and each lists all elements
        /// behind it: writing them all would double the work with every element.
        /// </summary>
        private static SerializedProperty[] LastOfEachName(SerializedProperty first, SerializedProperty end)
        {
            var names = new List<string>();
            var last = new Dictionary<string, int>();
            int count = 0;
            SerializedProperty scan = first.Copy();
            do
            {
                if (SerializedProperty.EqualContents(scan, end)) break;
                string name = scan.name;
                if (!last.ContainsKey(name)) names.Add(name);
                last[name] = count++;
            }
            while (scan.Next(false));

            var result = new SerializedProperty[names.Count];
            scan = first.Copy();
            for (int i = 0; i < count; i++)
            {
                string name = scan.name;
                if (last[name] == i) result[names.IndexOf(name)] = scan.Copy();
                scan.Next(false);
            }
            return result;
        }

        private static JToken SerializeComplexProperty(SerializedProperty prop, bool detailed, ManagedReferenceWalk walk)
        {
            if (prop.isArray && prop.propertyType != SerializedPropertyType.String)
            {
                JArray arr = new JArray();
                walk.Count(2);
                for (int i = 0; i < prop.arraySize; i++)
                {
                    if (i > 0) walk.Count(1);
                    if (walk.MustStop)
                    {
                        // One marker for the rest: one per element could be as long as the list itself.
                        arr.Add(walk.CutForSize(prop.arrayElementType));
                        break;
                    }
                    arr.Add(SerializeProperty(prop.GetArrayElementAtIndex(i), detailed, walk));
                }
                return arr;
            }

            if (prop.propertyType == SerializedPropertyType.Generic)
            {
                if (walk.MustStop && walk.IsStartOfCopy(prop)) return walk.CutForSize(prop.type);
                JObject dict = new JObject();
                walk.Count(2);
                AddChildren(dict, prop, detailed, walk);
                return dict;
            }

            return walk.CountValue(prop, prop.propertyType.ToString());
        }
    }
}
