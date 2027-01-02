// Reads one member path such as sprite.name over fields and properties, and makes JSON of the value.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace UnityMCP.Editor
{
    public static partial class MCPServerMethods
    {
        private const int MaxListItems = 20;
        private const int MaxCloseNames = 3;
        private const int MaxExceptionText = 200;
        private const int MaxWrappers = 4;
        private const BindingFlags DeclaredMembers = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        /// <summary>
        /// Getters that change the object they are asked about or add a component to it, and the member to read instead.
        /// The declaring type is a text, because its package may be absent; an entry holds for all derived types, but not for a
        /// property that hides it with new. Null: refused only while the object has no CanvasRenderer. The getter keeps that
        /// answer (in the Editor GetComponent gives an object for a missing component), so the graphic never finds one that is added later.
        /// </summary>
        private static readonly Dictionary<string, string> BlockedGetters = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["UnityEngine.Renderer.material"] = "sharedMaterial",
            ["UnityEngine.Renderer.materials"] = "sharedMaterials",
            ["UnityEngine.MeshFilter.mesh"] = "sharedMesh",
            ["UnityEngine.Collider.material"] = "sharedMaterial",
            ["UnityEngine.Rendering.Volume.profile"] = "sharedProfile",
            ["UnityEngine.EventSystems.BaseInputModule.input"] = "inputOverride",
            ["UnityEngine.UI.Graphic.canvasRenderer"] = null,
            ["TMPro.TextMeshPro.meshFilter"] = "m_meshFilter",
            ["TMPro.TMP_Text.fontMaterial"] = "fontSharedMaterial",
            ["TMPro.TMP_Text.fontMaterials"] = "fontSharedMaterials",
            ["TMPro.TMP_Text.spriteAnimator"] = "m_spriteAnimator",
            ["TMPro.TMP_SubMesh.meshFilter"] = "m_meshFilter",
            ["TMPro.TMP_SubMesh.material"] = "sharedMaterial",
            ["TMPro.TMP_SubMeshUI.material"] = "sharedMaterial"
        };

        /// <summary>The value of one asked name, and why it is missing or cut. Without a code there is nothing to say.</summary>
        private readonly struct FieldRead
        {
            public readonly JToken Value;
            public readonly string Code;
            public readonly string Message;

            internal FieldRead(JToken value, string code = null, string message = null)
            {
                Value = value ?? JValue.CreateNull();
                Code = code;
                Message = message;
            }
        }

        private static FieldRead ReadMemberPath(object start, string path)
        {
            string[] parts = path.Split('.');
            object current = start;
            for (int i = 0; i < parts.Length; i++)
            {
                string before = string.Join(".", parts, 0, i);
                if (IsNullOrDestroyed(current)) return new FieldRead(null, "null_in_path", $"'{before}' is null, so '{path}' has no value.");

                Type type = current.GetType();
                MemberInfo member = FindReadableMember(type, parts[i]);
                if (member == null) return new FieldRead(null, "unknown_member", UnknownMemberText(type, parts[i]));

                string prefix = i == 0 ? "" : before + ".";
                try
                {
                    string reason = ReasonNotToRead(current, member, prefix);
                    if (reason != null) return new FieldRead(null, "blocked_getter", $"'{prefix}{parts[i]}' was not read: {reason}");
                    current = ReadMember(current, member);
                }
                catch (Exception e) { return GetterFailed(prefix + parts[i], e); }
            }

            try { return ToJsonValue(current, path); }
            catch (Exception e) { return GetterFailed(path, e); }
        }

        /// <summary>
        /// The only place that reads a member. The declared type is checked before the read, and the value after it, because a member of
        /// type object can hold an array of pointers. The getter is invoked itself: PropertyInfo.GetValue ends the Editor for a ref struct.
        /// </summary>
        private static object ReadMember(object target, MemberInfo member)
        {
            var property = member as PropertyInfo;
            Type refused = property?.PropertyType ?? ((FieldInfo)member).FieldType;
            if (!IsUntouchable(refused))
            {
                object value = property != null ? property.GetGetMethod(true).Invoke(target, null) : ((FieldInfo)member).GetValue(target);
                refused = value == null ? null : UntouchableArrayIn(value, MaxWrappers);
                if (refused == null) return value;
            }
            throw new NotSupportedException($"Reflection cannot read a value of the type {refused.Name}.");
        }

        /// <summary>
        /// True if a value of this type, or an item of this array, must never be touched as an object: Mono then takes an address for an
        /// object and ends the Editor. It has no flag for a function pointer: such a type has no base type, like object and interfaces.
        /// </summary>
        private static bool IsUntouchable(Type type)
        {
            while (type.IsArray) type = type.GetElementType();
            bool isFunctionPointer = type.BaseType == null && !type.IsInterface && type != typeof(object);
            return type.IsByRef || type.IsByRefLike || type.IsPointer || isFunctionPointer;
        }

        /// <summary>
        /// The type of an untouchable array that this value is, or whose items it hands out: ArrayList.Adapter(array) and array.GetEnumerator()
        /// keep the array in a field. Null if there is none. A field of type object is not followed, it can hold such an item.
        /// </summary>
        private static Type UntouchableArrayIn(object value, int depth)
        {
            Type type = value.GetType();
            if (type.IsArray) return IsUntouchable(type) ? type : null;
            if (depth == 0 || !(value is IList || value is IEnumerator)) return null;
            for (Type t = type; t != null; t = t.BaseType)
                foreach (FieldInfo field in t.GetFields(DeclaredMembers))
                {
                    if (field.FieldType.IsArray && IsUntouchable(field.FieldType)) return field.FieldType;
                    bool canWrap = typeof(IEnumerable).IsAssignableFrom(field.FieldType) || typeof(IEnumerator).IsAssignableFrom(field.FieldType);
                    object inner = canWrap ? field.GetValue(value) : null;
                    Type found = inner == null ? null : UntouchableArrayIn(inner, depth - 1);
                    if (found != null) return found;
                }
            return null;
        }

        /// <summary>Why this getter must not run on this object, as the end of a sentence; null if it can run.</summary>
        private static string ReasonNotToRead(object target, MemberInfo member, string prefix)
        {
            if (IsResultOfUnfinishedTask(target, member)) return $"the task has not finished, and the Editor would wait for it. Read '{prefix}IsCompleted'.";

            string entry = BlockedGetterOf(member);
            if (entry == null) return null;
            string instead = BlockedGetters[entry];
            if (instead != null) return $"this getter changes the object. Read '{prefix}{instead}'.";
            return ((Component)target).TryGetComponent(out CanvasRenderer _) ? null : "the object has no CanvasRenderer, and the graphic would not find one that is added after this read.";
        }

        /// <summary>Result waits until the task ends, which may need the main thread that is waiting.</summary>
        private static bool IsResultOfUnfinishedTask(object target, MemberInfo member)
        {
            Type owner = member.DeclaringType;
            if (member.Name != nameof(Task<int>.Result) || !(member is PropertyInfo) || !owner.IsGenericType) return false;
            Type definition = owner.GetGenericTypeDefinition();
            if (definition == typeof(Task<>)) return !((Task)target).IsCompleted;
            return definition == typeof(ValueTask<>) && !(bool)owner.GetProperty(nameof(ValueTask<int>.IsCompleted)).GetValue(target);
        }

        private static bool IsNullOrDestroyed(object value) => value is UnityEngine.Object unityObject ? unityObject == null : value == null;

        private static FieldRead GetterFailed(string path, Exception e)
        {
            while (e is TargetInvocationException && e.InnerException != null) e = e.InnerException;
            string text = e.Message ?? "";
            if (text.Length > MaxExceptionText) text = text.Substring(0, MaxExceptionText);
            return new FieldRead(null, "getter_failed", $"The getter of '{path}' threw {e.GetType().Name}: {text}");
        }

        private static MemberInfo FindReadableMember(Type type, string name)
        {
            if (name.Length == 0) return null;
            string rest = name.Substring(1);
            return FindDeclaredMember(type, name)
                ?? FindDeclaredMember(type, "m_" + char.ToUpperInvariant(name[0]) + rest)
                ?? FindDeclaredMember(type, "_" + char.ToLowerInvariant(name[0]) + rest);
        }

        /// <summary>Asks each type of the chain on its own: that finds private members of base types, and a member hidden with new is not ambiguous.</summary>
        private static MemberInfo FindDeclaredMember(Type type, string name)
        {
            for (Type t = type; t != null; t = t.BaseType)
            {
                MemberInfo member = (MemberInfo)t.GetField(name, DeclaredMembers)
                    ?? t.GetProperties(DeclaredMembers).FirstOrDefault(p => p.Name == name && IsReadable(p));
                if (member != null) return member;
            }
            return null;
        }

        private static bool IsReadable(PropertyInfo property) => property.CanRead && property.GetIndexParameters().Length == 0;

        /// <summary>The entry of BlockedGetters for this property or for one that it overrides, or null.</summary>
        private static string BlockedGetterOf(MemberInfo member)
        {
            if (!(member is PropertyInfo property)) return null;
            Type first = property.GetGetMethod(true).GetBaseDefinition().DeclaringType;
            for (Type t = member.DeclaringType; t != null; t = t == first ? null : t.BaseType)
                if (BlockedGetters.ContainsKey(t.FullName + "." + member.Name)) return t.FullName + "." + member.Name;
            return null;
        }

        /// <summary>JSON of a value that a member path found. It never follows the members of a value, so it always ends.</summary>
        private static FieldRead ToJsonValue(object value, string path)
        {
            if (IsNullOrDestroyed(value)) return new FieldRead(null);
            if (TryConvertValue(value, out JToken json)) return new FieldRead(json);
            if (value is IList list) return ListToJson(list, path);

            string example = FirstPublicMember(value.GetType());
            string advice = example == null ? "" : $" Name one of its members, for example '{path}.{example}'.";
            return new FieldRead(null, "not_a_value", $"'{path}' is an object of type {value.GetType().Name}.{advice}");
        }

        private static FieldRead ListToJson(IList list, string path)
        {
            var items = new JArray();
            foreach (object item in list)
            {
                if (items.Count == MaxListItems) break;
                JToken json = JValue.CreateNull();
                if (!IsNullOrDestroyed(item) && !TryConvertValue(item, out json))
                    return new FieldRead(null, "not_a_value", $"'{path}' is a list that cannot be shown: item {items.Count} is an object of type {item.GetType().Name}.");
                items.Add(json);
            }

            int count = list.Count;
            return count > MaxListItems
                ? new FieldRead(items, "list_cut", $"'{path}' has {count} items; the first {MaxListItems} are shown.")
                : new FieldRead(items);
        }

        /// <summary>False for a list and for an object that has no form of its own. The value is not null.</summary>
        private static bool TryConvertValue(object value, out JToken json)
        {
            json = value is UnityEngine.Object unityObject
                ? new JObject { ["instance_id"] = unityObject.GetRawId(), ["name"] = unityObject.name, ["type"] = unityObject.GetType().Name }
                : PlainToJson(value) ?? UnityStructToJson(value);
            if (json == null && !(value is IList) && value is IFormattable formattable) json = formattable.ToString(null, CultureInfo.InvariantCulture);
            return json != null;
        }

        private static JToken PlainToJson(object value)
        {
            switch (value)
            {
                case Enum _:
                case char _: return value.ToString();
                case string text: return text;
                case bool flag: return flag;
                case float number: return number;
                case double number: return number;
                case decimal number: return number;
                case ulong number: return number;
                case sbyte _:
                case byte _:
                case short _:
                case ushort _:
                case int _:
                case uint _:
                case long _: return Convert.ToInt64(value, CultureInfo.InvariantCulture);
                default: return null;
            }
        }

        private static JToken UnityStructToJson(object value)
        {
            switch (value)
            {
                case Color color: return "#" + ColorUtility.ToHtmlStringRGBA(color);
                case Color32 color: return "#" + ColorUtility.ToHtmlStringRGBA(color);
                case Vector2 v: return new JObject { ["x"] = v.x, ["y"] = v.y };
                case Vector3 v: return VectorToJson(v);
                case Vector4 v: return new JObject { ["x"] = v.x, ["y"] = v.y, ["z"] = v.z, ["w"] = v.w };
                case Vector2Int v: return new JObject { ["x"] = v.x, ["y"] = v.y };
                case Vector3Int v: return VectorToJson(v);
                case Quaternion q: return new JObject { ["x"] = q.x, ["y"] = q.y, ["z"] = q.z, ["w"] = q.w };
                case Rect r: return new JObject { ["x"] = r.x, ["y"] = r.y, ["width"] = r.width, ["height"] = r.height };
                case RectInt r: return new JObject { ["x"] = r.x, ["y"] = r.y, ["width"] = r.width, ["height"] = r.height };
                case Bounds b: return new JObject { ["center"] = VectorToJson(b.center), ["size"] = VectorToJson(b.size) };
                case BoundsInt b: return new JObject { ["position"] = VectorToJson(b.position), ["size"] = VectorToJson(b.size) };
                case LayerMask mask: return mask.value;
                default: return null;
            }
        }

        private static JObject VectorToJson(Vector3 v) => new JObject { ["x"] = v.x, ["y"] = v.y, ["z"] = v.z };

        private static JObject VectorToJson(Vector3Int v) => new JObject { ["x"] = v.x, ["y"] = v.y, ["z"] = v.z };

        private static string FirstPublicMember(Type type)
        {
            const BindingFlags shared = BindingFlags.Instance | BindingFlags.Public;
            IEnumerable<MemberInfo> properties = type.GetProperties(shared).Where(p => IsReadable(p) && BlockedGetterOf(p) == null);
            return type.GetFields(shared).Concat(properties)
                .Where(member => !IsObsolete(member))
                .Select(member => member.Name)
                .OrderBy(name => name, StringComparer.Ordinal)
                .FirstOrDefault();
        }

        private static bool IsObsolete(MemberInfo member) => member.IsDefined(typeof(ObsoleteAttribute), false);

        private static string UnknownMemberText(Type type, string name)
        {
            List<string> close = CloseMemberNames(type, name);
            string advice = close.Count > 0 ? $"Close names: {string.Join(", ", close)}." : "get_schema lists the serialized fields.";
            return $"'{name}' is not a member of {type.Name}. {advice}";
        }

        private static List<string> CloseMemberNames(Type type, string name)
        {
            string asked = BareName(name);
            return ReadableMemberNames(type)
                .Select(candidate => (candidate, distance: NameDistance(asked, BareName(candidate))))
                .Where(entry => entry.distance >= 0)
                .OrderBy(entry => entry.distance)
                .ThenBy(entry => entry.candidate, StringComparer.Ordinal)
                .Take(MaxCloseNames)
                .Select(entry => entry.candidate)
                .ToList();
        }

        /// <summary>Names that a path can hold: no compiler-made names, and none with a dot, as explicit interface members have.</summary>
        private static IEnumerable<string> ReadableMemberNames(Type type)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            for (Type t = type; t != null; t = t.BaseType)
            {
                IEnumerable<MemberInfo> members = t.GetFields(DeclaredMembers).Concat<MemberInfo>(t.GetProperties(DeclaredMembers).Where(IsReadable));
                names.UnionWith(members.Where(member => !IsObsolete(member)).Select(member => member.Name));
            }
            return names.Where(name => name.IndexOf('<') < 0 && name.IndexOf('.') < 0);
        }

        private static string BareName(string name)
        {
            int skip = name.StartsWith("m_", StringComparison.Ordinal) ? 2 : name.StartsWith("_", StringComparison.Ordinal) ? 1 : 0;
            return name.Substring(skip).ToLowerInvariant();
        }

        /// <summary>The group of a close name: 0 equal, 1 one holds the other, 2 a few letters differ; -1 if it is not close.</summary>
        private static int NameDistance(string asked, string candidate)
        {
            if (asked == candidate) return 0;
            (string shorter, string longer) = asked.Length < candidate.Length ? (asked, candidate) : (candidate, asked);
            if (shorter.Length >= 3 && longer.Contains(shorter)) return 1;
            if (longer.Length - shorter.Length > 2) return -1;
            int distance = EditDistance(asked, candidate);
            return distance <= 2 && distance * 2 < asked.Length ? 2 : -1;
        }

        /// <summary>How many letters must be added, removed or replaced to get from one text to the other.</summary>
        private static int EditDistance(string a, string b)
        {
            var previous = Enumerable.Range(0, b.Length + 1).ToArray();
            for (int i = 1; i <= a.Length; i++)
            {
                var row = new int[b.Length + 1];
                row[0] = i;
                for (int j = 1; j <= b.Length; j++)
                {
                    int replaced = previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1);
                    row[j] = Math.Min(replaced, Math.Min(previous[j], row[j - 1]) + 1);
                }
                previous = row;
            }
            return previous[b.Length];
        }
    }
}
