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
        /// How many characters of JSON the copies in one answer may hold. Unity lists a hidden field a second time below
        /// the struct or object in front of it, and that copy has copies of its own: each level can double the answer.
        /// Only what stays in the answer counts. What stands at its own place is not counted and never cut. After the limit
        /// the objects that are open in a copy still get their other fields, and each place where Unity lists a field
        /// again costs one marker, so an answer with many such places can be much longer than its own content and this.
        /// </summary>
        private const int MaxCopiedCharacters = 500000;

        /// <summary>
        /// How many steps one answer may take for its copies: looking at a field that Unity lists again, looking for a
        /// repeated object, writing a property of a copy. The time for an answer can grow faster than its length, so
        /// this has a limit of its own. Answers that fit the other limit took up to about 100,000 steps in random graphs
        /// and trees. Long hidden lists can need all of them, because each element lists all elements behind it: one list
        /// of about 2,000 objects, or two lists of 200 small structs.
        /// </summary>
        private const int MaxCopySteps = 2000000;

        /// <summary>A single value in a copy is only cut if it is longer than this. What replaces it is not much shorter.</summary>
        private const int MaxShortValue = 200;

        /// <summary>What the copies of one answer took. All fields and components of an answer share it.</summary>
        internal sealed class AnswerBudget
        {
            private readonly long limit;
            private readonly long maxSteps;

            internal AnswerBudget(long limit = MaxCopiedCharacters, long maxSteps = MaxCopySteps)
            {
                this.limit = limit;
                this.maxSteps = maxSteps;
                StartAgainAt(0);
            }

            /// <summary>Characters that the copies hold.</summary>
            internal long Spent { get; private set; }

            /// <summary>Work for the copies. It only goes up, also when a field is written again.</summary>
            internal long Steps { get; private set; }

            internal bool HasStepsLeft => Steps < maxSteps;

            /// <summary>How many properties were written, copies and own places. Only tests read it, and they set a maximum.</summary>
            internal long Properties { get; private set; }

            /// <summary>Characters written for copies, also those that are forgotten later. Each 100 count as a property for the maximum.</summary>
            private long written;

            internal long MaxProperties { private get; set; } = DefaultMaxProperties;

            /// <summary>The maximum for every answer, also for those that a request makes. Only the test run sets it.</summary>
            internal static long DefaultMaxProperties { private get; set; } = long.MaxValue;

            internal bool IsUsedUp { get; private set; }

            internal bool HasRoomFor(long characters) => Spent + characters <= limit;

            internal void Spend(long characters)
            {
                Spent += characters;
                if (Spent > limit) UseUp();
                written += System.Math.Max(0, characters);
                StopAtMaximum();
            }

            internal void UseUp() => IsUsedUp = true;

            /// <summary>Forgets what a field spent that is written again. Its steps stay counted.</summary>
            internal void StartAgainAt(long spent)
            {
                Spent = spent;
                IsUsedUp = spent > limit || !HasStepsLeft;
            }

            /// <summary>Counts one step. False if there is none left: then all copies end.</summary>
            internal bool Step()
            {
                if (HasStepsLeft) Steps++;
                if (!HasStepsLeft) UseUp();
                return HasStepsLeft;
            }

            internal void CountProperty()
            {
                Properties++;
                StopAtMaximum();
            }

            private void StopAtMaximum()
            {
                if (System.Math.Max(Properties, written / 100) > MaxProperties) throw new System.InvalidOperationException("More properties written than a test allows.");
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
            private readonly SerializedProperty root;
            private readonly string startPath;
            private readonly AnswerBudget budget;
            private readonly HashSet<long> seen = new HashSet<long>();
            private bool? mayReplace;
            private bool hasReplaced;
            private bool sawBehindRoot;
            private bool cut;

            internal ManagedReferenceWalk(SerializedProperty root, AnswerBudget budget, bool? mayReplace = null)
            {
                this.root = root;
                this.budget = budget;
                this.mayReplace = mayReplace;
                startPath = root.propertyPath;
                Shown = new Dictionary<long, string>();
                Open = new List<string>();
                top = this;
            }

            /// <summary>A walk of its own for a field that Unity lists at a wrong place. Its depth is that of its real place.</summary>
            internal ManagedReferenceWalk(ManagedReferenceWalk outer, string path)
            {
                budget = outer.budget;
                // After the limit no object is written in a copy, so nothing is added to Shown.
                Shown = budget.IsUsedUp ? outer.Shown : new Dictionary<long, string>(outer.Shown);
                Open = outer.Open.Where(open => path.StartsWith(open + ".", System.StringComparison.Ordinal)).ToList();
                top = outer.top;
                startPath = path;
            }

            /// <summary>True if this walk writes a copy and a limit of the answer is reached.</summary>
            internal bool MustStop => this != top && budget.IsUsedUp;

            internal bool HasStepsLeft => budget.HasStepsLeft;

            internal bool IsStartOfCopy(SerializedProperty prop) => this != top && prop.propertyPath == startPath;

            /// <summary>Remembers that an object was written as _same_as or _truncated.</summary>
            internal void MarkCut() => top.cut = true;

            internal bool Step() => budget.Step();

            /// <summary>Remembers if Unity listed a field that stands behind the whole property of this answer.</summary>
            internal void Saw(string path) => top.sawBehindRoot |= !path.StartsWith(top.startPath + ".", System.StringComparison.Ordinal);

            /// <summary>
            /// A copy with the name of an own field replaces that field, as it always did, but only in an answer where
            /// nothing is cut. This asks for it before anything is written, so nothing is written for nothing.
            /// </summary>
            internal bool MayReplace()
            {
                if (top.cut || budget.IsUsedUp) return false;
                top.mayReplace ??= !Repeats(top.root, top.seen, 0, budget);
                top.hasReplaced |= top.mayReplace.Value;
                return top.mayReplace.Value;
            }

            /// <summary>
            /// True if an own field was replaced although the answer is cut after all: by a limit, or because an object
            /// is repeated in the hidden fields behind the property. Those are listed too, but have no own place here.
            /// </summary>
            internal bool HasReplacedWrongly()
            {
                if (!hasReplaced || cut) return hasReplaced;
                if (!sawBehindRoot) return false;
                using (SerializedProperty behind = root.Copy(), end = root.GetEndProperty())
                {
                    while (behind.Next(false) && !SerializedProperty.EqualContents(behind, end))
                    {
                        if (Repeats(behind, seen, 0, budget)) return true;
                    }
                }
                return false;
            }

            internal void CountProperty()
            {
                budget.CountProperty();
                if (this != top) budget.Step();
            }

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
        }

        /// <summary>
        /// True if the property has an object twice, one of <paramref name="seen"/>, or more objects inside each other
        /// than an answer shows. Every object is looked at once, at its own place. Also true if no step is left.
        /// </summary>
        private static bool Repeats(SerializedProperty prop, HashSet<long> seen, int depth, AnswerBudget budget)
        {
            if (!budget.Step()) return true;
            if (prop.propertyType == SerializedPropertyType.ManagedReference)
            {
                if (prop.managedReferenceValue == null) return false;
                if (depth >= MaxManagedReferenceDepth || !seen.Add(prop.managedReferenceId)) return true;
                depth++;
            }
            else if (prop.propertyType != SerializedPropertyType.Generic || IsListOfValues(prop)) return false;

            using (SerializedProperty child = prop.Copy())
            {
                for (bool more = child.Next(true); more && IsInside(child, prop); more = child.Next(false))
                {
                    if (Repeats(child, seen, depth, budget)) return true;
                }
            }
            return false;
        }

        private static bool IsListOfValues(SerializedProperty prop)
        {
            if (!prop.isArray) return false;
            if (prop.arraySize == 0) return true;
            using (SerializedProperty first = prop.GetArrayElementAtIndex(0))
                return first.propertyType != SerializedPropertyType.Generic && first.propertyType != SerializedPropertyType.ManagedReference;
        }

        /// <summary>The path is asked too: in a circle a child inside an object can equal the end of the object.</summary>
        private static bool IsInside(SerializedProperty child, SerializedProperty prop) =>
            child.depth > prop.depth || child.propertyPath.StartsWith(prop.propertyPath + ".", System.StringComparison.Ordinal);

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
            long spentBefore = budget.Spent;
            var walk = new ManagedReferenceWalk(prop, budget);
            JToken answer = SerializeProperty(prop, detailed, walk);
            if (!walk.HasReplacedWrongly()) return answer;

            budget.StartAgainAt(spentBefore);
            return SerializeProperty(prop, detailed, new ManagedReferenceWalk(prop, budget, false));
        }

        /// <summary>An object of a file also has its path: it stays right after a restart, the id does not.</summary>
        private static JObject DescribeReference(UnityEngine.Object obj)
        {
            var reference = new JObject { ["instance_id"] = obj.GetRawId(), ["name"] = obj.name, ["type"] = obj.GetType().Name };
            string path = AssetDatabase.GetAssetPath(obj);
            if (path.Length > 0) reference["path"] = path;
            return reference;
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
                    if (obj != null) value = DescribeReference(obj);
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
            return detailed ? WithDetails(prop, value, walk) : value;
        }

        private static JObject WithDetails(SerializedProperty prop, JToken value, ManagedReferenceWalk walk)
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
            var own = new List<string>();
            List<SerializedProperty> copies = CopiesBehind(prop, own, walk);
            bool replace = copies.Any(copy => own.Contains(copy.name)) && walk.MayReplace();

            JToken Copy(SerializedProperty copy, ManagedReferenceWalk copyWalk) => SerializeProperty(copy, detailed, copyWalk);
            using (SerializedProperty child = prop.Copy())
            {
                for (int i = 0; i < own.Count; i++)
                {
                    child.Next(i == 0);
                    SerializedProperty copy = replace ? copies.Find(other => other.name == own[i]) : null;
                    if (copy == null) walk.Place(target, own[i], SerializeProperty(child, detailed, walk));
                    else if (!target.ContainsKey(own[i])) walk.Place(target, own[i], Copy(copy, new ManagedReferenceWalk(walk, copy.propertyPath)));
                }
            }

            foreach (SerializedProperty copy in copies)
            {
                if (!own.Contains(copy.name))
                {
                    var copyWalk = new ManagedReferenceWalk(walk, copy.propertyPath);
                    copyWalk.Place(target, copy.name, Copy(copy, copyWalk));
                }
                copy.Dispose();
            }
        }

        /// <summary>
        /// The end of a property skips hidden fields, so Unity lists hidden fields behind it as if they were inside. Their
        /// own place comes later, so what these copies show does not count as written out. Of several with one name only
        /// the last stays in the answer, so only that one is returned. The elements of a hidden list all have the same
        /// name, and each lists all elements behind it: writing them all would double the work with every element.
        /// <paramref name="own"/> gets the names of the fields that really are inside.
        /// </summary>
        private static List<SerializedProperty> CopiesBehind(SerializedProperty prop, List<string> own, ManagedReferenceWalk walk)
        {
            var copies = new List<SerializedProperty>();
            using (SerializedProperty scan = prop.Copy(), end = prop.GetEndProperty())
            {
                bool more = scan.Next(true);
                for (; more && IsInside(scan, prop); more = scan.Next(false)) own.Add(scan.name);
                if (!more || SerializedProperty.EqualContents(scan, end)) return copies;

                SerializedProperty first = scan.Copy();
                var names = new List<string>();
                var last = new Dictionary<string, int>();
                int count = 0;
                for (; more && !SerializedProperty.EqualContents(scan, end) && walk.Step(); more = scan.Next(false))
                {
                    string name = scan.name;
                    if (!last.ContainsKey(name)) names.Add(name);
                    last[name] = count++;
                }
                copies.Add(first);
                // Without steps the search ends. The first field then stands for all, and is cut.
                if (!walk.HasStepsLeft) return copies;
                if (count == 1)
                {
                    walk.Saw(first.propertyPath);
                    return copies;
                }

                copies.Clear();
                copies.AddRange(new SerializedProperty[names.Count]);
                for (int i = 0; i < count; i++, first.Next(false))
                {
                    string name = first.name;
                    if (last[name] == i) copies[names.IndexOf(name)] = first.Copy();
                    if (i == count - 1) walk.Saw(first.propertyPath);
                }
                first.Dispose();
            }
            return copies;
        }

        private static JToken SerializeComplexProperty(SerializedProperty prop, bool detailed, ManagedReferenceWalk walk)
        {
            if (prop.isArray && prop.propertyType != SerializedPropertyType.String)
            {
                JArray arr = new JArray();
                walk.Count(2);
                for (int i = 0; i < prop.arraySize; i++)
                {
                    using SerializedProperty element = prop.GetArrayElementAtIndex(i);
                    if (i > 0) walk.Count(1);
                    if (walk.MustStop)
                    {
                        // One marker for the rest: one per element could be as long as the list itself.
                        JObject marker = walk.CutForSize(prop.arrayElementType);
                        arr.Add(detailed ? WithDetails(element, marker, walk) : marker);
                        break;
                    }
                    arr.Add(SerializeProperty(element, detailed, walk));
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
