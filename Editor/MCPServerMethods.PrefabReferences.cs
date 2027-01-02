// Revert of one override inside or around [SerializeReference] objects, which Unity stores by id and not by field.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.Serialization;

namespace UnityMCP.Editor
{
    public static partial class MCPServerMethods
    {
        private const string ReferenceStart = "managedReferences[";

        /// <summary>One field that holds a [SerializeReference] object.</summary>
        private sealed class ReferenceLink
        {
            public long Holder, Target;
            public string Local, Path;
        }

        /// <summary>Which field holds which [SerializeReference] object of a component. Objects can be shared and form circles.</summary>
        private sealed class ReferenceMap
        {
            /// <summary>Stands for the component itself. No object has this id.</summary>
            public const long Component = ManagedReferenceUtility.RefIdNull;

            private readonly SerializedObject _serialized;
            private readonly Dictionary<long, string> _pathOf = new Dictionary<long, string> { [Component] = string.Empty };
            private readonly Dictionary<long, List<ReferenceLink>> _linksOf = new Dictionary<long, List<ReferenceLink>>();

            public ReferenceMap(SerializedObject serialized)
            {
                _serialized = serialized;
                if (serialized.targetObject is MonoBehaviour) ReadLinks();
            }

            public IEnumerable<long> Ids => _pathOf.Keys.Where(id => id != Component);

            public string FieldOf(long holder, string local)
            {
                if (!_pathOf.TryGetValue(holder, out string path)) return null;
                return path.Length == 0 ? local : path + "." + local;
            }

            public List<ReferenceLink> LinksTo(long id) => _linksOf.Values.SelectMany(links => links).Where(link => link.Target == id).ToList();

            /// <summary>Every object that the first links of one holder lead to, and everything further below.</summary>
            public HashSet<long> ReachableFrom(long holder, Func<ReferenceLink, bool> first, Func<ReferenceLink, bool> further)
            {
                var found = new HashSet<long>();
                var open = new Stack<long>();
                Follow(holder, first);
                while (open.Count > 0) Follow(open.Pop(), further);
                return found;

                void Follow(long id, Func<ReferenceLink, bool> wanted)
                {
                    if (!_linksOf.TryGetValue(id, out List<ReferenceLink> links)) return;
                    foreach (ReferenceLink link in links.Where(wanted))
                        if (found.Add(link.Target)) open.Push(link.Target);
                }
            }

            // Each object is entered once: a circle would never end.
            private void ReadLinks()
            {
                var open = new Stack<(long Id, string Start)>();
                open.Push((Component, string.Empty));
                SerializedProperty current = _serialized.GetIterator();
                bool enter = true;
                while (current.Next(enter))
                {
                    enter = current.propertyType == SerializedPropertyType.Generic && CanHoldReferences(current);
                    if (!IsLiveReference(current)) continue;

                    string path = current.propertyPath;
                    while (!path.StartsWith(open.Peek().Start, StringComparison.Ordinal)) open.Pop();
                    (long holder, string start) = open.Peek();
                    long id = current.managedReferenceId;
                    if (!_linksOf.TryGetValue(holder, out List<ReferenceLink> links)) _linksOf[holder] = links = new List<ReferenceLink>();
                    links.Add(new ReferenceLink { Holder = holder, Target = id, Local = path.Substring(start.Length), Path = path });
                    enter = !_pathOf.ContainsKey(id);
                    if (!enter) continue;
                    _pathOf[id] = path;
                    open.Push((id, path + "."));
                }
            }

            /// <summary>A list of numbers can have a million entries, and none of them holds an object.</summary>
            private static bool CanHoldReferences(SerializedProperty property)
            {
                if (!property.isArray) return true;
                if (property.arraySize == 0) return false;
                SerializedPropertyType entry = property.GetArrayElementAtIndex(0).propertyType;
                return entry == SerializedPropertyType.Generic || entry == SerializedPropertyType.ManagedReference;
            }
        }

        /// <summary>Where a requested path leads on one component, and which objects belong to it alone.</summary>
        private sealed class OverridePath
        {
            public string Requested;
            public long Holder = ReferenceMap.Component;
            public string Local;

            /// <summary>The path through the fields, or null if no field holds the object that the request names by its id.</summary>
            public string Field;

            /// <summary>The objects that a field outside this path leads to. A revert of this path never touches their values.</summary>
            public HashSet<long> Outside = new HashSet<long>();

            /// <summary>An object has a missing type, and Unity does not show what it holds: nothing is known to belong to one field.</summary>
            public bool Unsure;

            /// <summary>The objects that only this path leads to.</summary>
            public HashSet<long> Own = new HashSet<long>();

            /// <summary>The fields that hold the object, if the request names an object by its id.</summary>
            public List<ReferenceLink> Holders = new List<ReferenceLink>();

            /// <summary>Sorts the objects that the component leads to now. An object that was outside once is never taken as own.</summary>
            public void Divide(ReferenceMap map)
            {
                Outside.UnionWith(Unsure ? map.Ids
                    : map.ReachableFrom(ReferenceMap.Component, link => !Contains(link), link => !Contains(link)));
                Own.UnionWith(map.Ids);
                Own.ExceptWith(Outside);
            }

            public bool Contains(ReferenceLink link) => link.Holder == Holder && IsSameOrBelow(link.Local, Local);

            /// <summary>The path itself, without the objects that it leads to.</summary>
            public bool IsItself(string path) => IsSameOrBelow(path, Requested)
                || (Field != null && IsSameOrBelow(path, Holder == ReferenceMap.Component ? Local : ReferencePath(Holder) + "." + Local));

            public bool IsOwn(string path) => TryReadReference(path, out long id, out _) && Own.Contains(id);

            public bool Covers(PrefabOverride item) => IsItself(item.Path) || IsOwn(item.Path);

            public bool Covers(StoredRow row) => row.OnTarget && (IsItself(row.Path) || IsOwn(row.Path));

            /// <summary>A row of an object that is not held outside this path: the revert may have to drop it.</summary>
            public bool MayDrop(StoredRow row) => row.OnTarget && !Unsure
                && TryReadReference(row.Path, out long id, out _) && !Outside.Contains(id);
        }

        private static bool IsSameOrBelow(string path, string parent) =>
            path == parent || path.StartsWith(parent + ".", StringComparison.Ordinal);

        private static string ReferencePath(long id) => $"{ReferenceStart}{id.ToString(CultureInfo.InvariantCulture)}]";

        /// <summary>Takes "managedReferences[id].name", as the list shows it, apart.</summary>
        private static bool TryReadReference(string path, out long id, out string local)
        {
            id = 0;
            local = string.Empty;
            int end = path.IndexOf(']');
            if (end < 0 || !path.StartsWith(ReferenceStart, StringComparison.Ordinal)) return false;
            if (path.Length > end + 1)
            {
                if (path[end + 1] != '.' || path.Length == end + 2) return false;
                local = path.Substring(end + 2);
            }
            return long.TryParse(path.Substring(ReferenceStart.Length, end - ReferenceStart.Length),
                NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out id);
        }

        private static bool IsLiveReference(SerializedProperty property) => property != null
            && property.propertyType == SerializedPropertyType.ManagedReference
            && property.managedReferenceId != ManagedReferenceUtility.RefIdNull
            && property.managedReferenceId != ManagedReferenceUtility.RefIdUnknown;

        private static OverridePath ResolveOverridePath(SerializedObject serialized, string path)
        {
            var map = new ReferenceMap(serialized);
            // A path through the fields stays as it was sent: another way to the same object can lead through a changed link,
            // which Unity refuses.
            var result = new OverridePath { Requested = path, Field = path };
            if (TryReadReference(path, out long id, out string local))
            {
                if (local.Length == 0) result.Holders = map.LinksTo(id);
                result.Field = local.Length == 0 ? result.Holders.FirstOrDefault()?.Path : map.FieldOf(id, local);
                if (result.Field == null) return result;
            }

            string holder = ParentPath(result.Field);
            while (holder.Length > 0 && !IsLiveReference(serialized.FindProperty(holder))) holder = ParentPath(holder);
            if (holder.Length > 0) result.Holder = serialized.FindProperty(holder).managedReferenceId;
            result.Local = holder.Length > 0 ? result.Field.Substring(holder.Length + 1) : result.Field;

            result.Unsure = serialized.targetObject is MonoBehaviour
                && SerializationUtility.HasManagedReferencesWithMissingTypes(serialized.targetObject);
            result.Divide(map);
            return result;
        }

        /// <summary>
        /// The rows as they are stored before the revert, or null for a plain value: it leads to no object, so Unity's own revert is
        /// all that is needed. SetPropertyModifications builds the instance again from its rows, so every change gets a row first.
        /// This is done before the Undo step: a rollback would lose a change without a row too.
        /// </summary>
        private static List<StoredRow> RecordBeforeRevert(GameObject go, SerializedObject serialized, OverridePath wanted, string title)
        {
            if (!LeadsToObjects(serialized, wanted.Field)) return null;
            UnityEngine.Object target = serialized.targetObject;
            Undo.FlushUndoRecordObjects();
            PrefabUtility.RecordPrefabInstancePropertyModifications(target);
            List<StoredRow> stored = ReadStoredRows(go, target);
            if (!stored.Any(wanted.MayDrop)) return stored;

            foreach (UnityEngine.Object item in ObjectsOfInstance(OutermostRoot(go)))
                PrefabUtility.RecordPrefabInstancePropertyModifications(item);
            List<StoredRow> recorded = ReadStoredRows(go, target);
            StoredRow lost = stored.FirstOrDefault(row => row.Unreadable && !recorded.Any(row.IsSameAs));
            if (lost != null) throw new Exception($"Unity changed the override '{lost.Path}' when it stored this instance. {title} was not reverted.");
            return recorded;
        }

        /// <summary>Reverts one path and the objects that belong to it alone. Returns what else the caller should know.</summary>
        private static string RevertPath(
            GameObject go, SerializedObject serialized, OverridePath wanted, List<StoredRow> before, string title)
        {
            UnityEngine.Object target = serialized.targetObject;
            if (before == null) PrefabUtility.RecordPrefabInstancePropertyModifications(target);
            RevertField(serialized, wanted.Field, wanted.Outside);
            // Unity stores the new state at the next flush, which is too late for a check in the same Undo step.
            PrefabUtility.RecordPrefabInstancePropertyModifications(target);
            serialized.Update();
            if (before != null && before.Any(wanted.MayDrop)) DropOwnObjects(go, serialized, wanted, before, title);

            List<PrefabOverride> left = OverridesOf(go, serialized);
            if (left.Any(item => !item.IsDefault && wanted.Covers(item)))
                throw new Exception($"Unity did not revert {title}. It is still an override.");
            if (before == null) return string.Empty;
            string[] computed = RequireSameRows(before, ReadStoredRows(go, target), wanted, serialized, title);

            HashSet<long> linked = new ReferenceMap(serialized).ReachableFrom(wanted.Holder, wanted.Contains, link => true);
            bool othersKept = left.Any(item => !item.IsDefault && TryReadReference(item.Path, out long id, out _)
                && linked.Contains(id) && wanted.Outside.Contains(id));
            return (othersKept ? ". It leads to objects that other fields hold too, and their overrides are still there" : string.Empty)
                + (computed.Length > 0 ? $". {ListPaths(computed)} changed too: the component's own code sets it" : string.Empty);
        }

        private static List<PrefabOverride> OverridesOf(GameObject go, SerializedObject serialized) =>
            ReadOverrides(go).Where(item => item.SceneObject == serialized.targetObject).ToList();

        /// <summary>True if the field, here or in the prefab, is or contains a [SerializeReference] field.</summary>
        private static bool LeadsToObjects(SerializedObject serialized, string field)
        {
            if (HoldsReferences(serialized.FindProperty(field))) return true;
            UnityEngine.Object source = PrefabUtility.GetCorrespondingObjectFromSource(serialized.targetObject);
            if (source == null) return false;
            using (var prefab = new SerializedObject(source)) return HoldsReferences(prefab.FindProperty(field));
        }

        /// <summary>Asks the fields and not the values: a list can be empty now, or its first entry can hold nothing.</summary>
        private static bool HoldsReferences(SerializedProperty property)
        {
            if (property == null || !(property.serializedObject.targetObject is MonoBehaviour)) return false;
            if (property.propertyType == SerializedPropertyType.ManagedReference) return true;
            if (property.propertyType != SerializedPropertyType.Generic) return false;
            // Without an answer it is safe to say yes: that only adds the checks.
            Type type = DeclaredType(property);
            return type == null || HoldsReferences(type, new HashSet<Type>());
        }

        private static bool HoldsReferences(Type type, HashSet<Type> seen)
        {
            type = EntryType(type) ?? type;
            if (type.IsPrimitive || type.IsEnum || type == typeof(string) || typeof(UnityEngine.Object).IsAssignableFrom(type)) return false;
            return seen.Add(type) && FieldsOf(type).Any(field =>
                IsReference(field) || (IsSerialized(field) && HoldsReferences(field.FieldType, seen)));
        }

        /// <summary>The type of a field in the script. Null if it is not found, or if it is a list of references itself.</summary>
        private static Type DeclaredType(SerializedProperty property)
        {
            Type type = property.serializedObject.targetObject.GetType();
            string path = string.Empty;
            foreach (string part in property.propertyPath.Replace(".Array.data[", "[").Split('.'))
            {
                int entry = part.IndexOf('[');
                FieldInfo field = FieldsOf(type).FirstOrDefault(item => item.Name == (entry < 0 ? part : part.Substring(0, entry)));
                if (field == null) return null;
                path += (path.Length == 0 ? string.Empty : ".") + part.Replace("[", ".Array.data[");
                // The object can be of a derived type with more fields.
                type = IsReference(field) ? ObjectAt(property.serializedObject, path)?.GetType()
                    : entry < 0 ? field.FieldType : EntryType(field.FieldType);
                if (type == null) return null;
            }
            return type;
        }

        private static object ObjectAt(SerializedObject serialized, string path)
        {
            SerializedProperty property = serialized.FindProperty(path);
            return IsLiveReference(property) ? property.managedReferenceValue : null;
        }

        private static IEnumerable<FieldInfo> FieldsOf(Type type)
        {
            for (; type != null; type = type.BaseType)
                foreach (FieldInfo field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    yield return field;
        }

        private static Type EntryType(Type type) => type.IsArray ? type.GetElementType()
            : type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>) ? type.GetGenericArguments()[0] : null;

        private static bool IsReference(FieldInfo field) => field.IsDefined(typeof(SerializeReference), false);

        private static bool IsSerialized(FieldInfo field) =>
            !field.IsNotSerialized && (field.IsPublic || field.IsDefined(typeof(SerializeField), false));

        /// <summary>
        /// Unity leaves the overrides of objects further below a reverted field. This drops exactly their rows: a revert of every
        /// single value would take a minute for a thousand objects, and Unity refuses it where the objects changed their places.
        /// </summary>
        private static void DropOwnObjects(GameObject go, SerializedObject serialized, OverridePath wanted, List<StoredRow> before, string title)
        {
            // A link that was taken back can lead to further objects, whose overrides are stored already. So every round drops a
            // row from the start, and they run out. A script that makes new objects never ends: it gets three rounds on top.
            const int maxExtraRounds = 3;
            var stored = new HashSet<string>(before.Where(row => row.OnTarget).Select(row => row.Path));
            int extraRounds = 0;
            while (true)
            {
                wanted.Divide(new ReferenceMap(serialized));
                bool IsOwn(PrefabOverride item) => item.SceneObject == serialized.targetObject && wanted.IsOwn(item.Path);
                List<PrefabOverride> rows = ReadOverrides(go);
                string[] own = rows.Where(IsOwn).Select(item => item.Path).ToArray();
                if (own.Length == 0) return;
                if (own.Count(stored.Remove) == 0 && ++extraRounds > maxExtraRounds)
                    throw new Exception($"Objects below {title} get new overrides each time. The component's own code seems to make new objects.");

                RefuseUnreadableRows(before.Where(row => !wanted.Covers(row)), title);
                PrefabUtility.SetPropertyModifications(OutermostRoot(go),
                    rows.Where(item => !IsOwn(item)).Select(item => item.Modification).ToArray());
                PrefabUtility.RecordPrefabInstancePropertyModifications(serialized.targetObject);
                serialized.Update();
            }
        }

        /// <summary>One override as the instance stores it. PropertyModification loses what is missing at the moment.</summary>
        private sealed class StoredRow
        {
            public string Path, Value;
            public long Target, Asset;

            /// <summary>It belongs to the component that is reverted.</summary>
            public bool OnTarget;

            /// <summary>Its object, or the asset that it points to, is missing: Unity would write it back as "none".</summary>
            public bool Unreadable;

            public bool IsSameButForItsValue(StoredRow other) => Path == other.Path && Target == other.Target && Asset == other.Asset;

            public bool IsSameAs(StoredRow other) => IsSameButForItsValue(other) && Value == other.Value;
        }

        private static List<StoredRow> ReadStoredRows(GameObject go, UnityEngine.Object target)
        {
            UnityEngine.Object source = PrefabUtility.GetCorrespondingObjectFromSource(target);
            var rows = new List<StoredRow>();
            using (var handle = new SerializedObject(PrefabUtility.GetPrefabInstanceHandle(OutermostRoot(go))))
            {
                SerializedProperty list = handle.FindProperty("m_Modification.m_Modifications");
                SerializedProperty row = list.FindPropertyRelative("Array.size");
                for (int left = list.arraySize; left > 0 && row.Next(false); left--)
                {
                    SerializedProperty owner = row.FindPropertyRelative("target"), asset = row.FindPropertyRelative("objectReference");
                    rows.Add(new StoredRow
                    {
                        Path = row.FindPropertyRelative("propertyPath").stringValue,
                        Value = row.FindPropertyRelative("value").stringValue,
                        Target = StoredId(owner),
                        Asset = StoredId(asset),
                        OnTarget = owner.objectReferenceValue == source,
                        Unreadable = IsMissing(owner) || IsMissing(asset)
                    });
                }
            }
            return rows;
        }

        // Unity keeps the id of an object that it cannot load. Without an object it is 0.
        private static long StoredId(SerializedProperty reference) => reference.FindPropertyRelative("m_FileID").longValue;

        private static bool IsMissing(SerializedProperty reference) => reference.objectReferenceValue == null && StoredId(reference) != 0;

        /// <summary>SetPropertyModifications would destroy rows of missing objects.</summary>
        private static void RefuseUnreadableRows(IEnumerable<StoredRow> rows, string title)
        {
            string[] missing = rows.Where(row => row.Unreadable).Select(row => row.Path).Distinct().ToArray();
            if (missing.Length == 0) return;
            throw new Exception("This prefab instance has overrides on a script, an object or an asset that is missing now: "
                + $"{ListPaths(missing)}. Objects further below {title} are overridden too, and Unity would destroy the overrides on "
                + "what is missing together with theirs. Bring back what is missing. If the objects below are still in their places, "
                + "reverting their values one by one before this works too.");
        }

        private static string ListPaths(string[] paths) => string.Join(", ", paths.Take(5).Select(path => $"'{path}'"))
            + (paths.Length > 5 ? $" and {paths.Length - 5} more" : string.Empty);

        /// <summary>
        /// The safety net: every override that does not belong to the path is stored exactly as before, in the same order.
        /// Only a plain value of the same component may differ, because its own code can compute it from the objects. These are returned.
        /// </summary>
        private static string[] RequireSameRows(
            List<StoredRow> before, List<StoredRow> after, OverridePath wanted, SerializedObject serialized, string title)
        {
            List<StoredRow> old = before.Where(row => !wanted.Covers(row)).ToList(), now = after.Where(row => !wanted.Covers(row)).ToList();
            bool IsKept(StoredRow a, StoredRow b) => a.IsSameAs(b) || (a.IsSameButForItsValue(b) && a.OnTarget && IsPlainValue(serialized, a.Path));
            int same = 0;
            while (same < old.Count && same < now.Count && IsKept(old[same], now[same])) same++;
            if (same < old.Count || same < now.Count)
                throw new Exception($"Unity would change the override '{(same < old.Count ? old : now)[same].Path}' together with {title}.");
            return old.Where((row, i) => row.Value != now[i].Value).Select(row => row.Path).Distinct().ToArray();
        }

        /// <summary>The value of a [SerializeReference] field is the id of an object, and no computed value.</summary>
        private static bool IsPlainValue(SerializedObject serialized, string path)
        {
            SerializedProperty property = serialized.FindProperty(path);
            return property != null && property.propertyType != SerializedPropertyType.ManagedReference;
        }

        private static void RevertField(SerializedObject serialized, string field, HashSet<long> outside)
        {
            SerializedProperty property = serialized.FindProperty(field);
            if (property == null) return;
            // Unity drops the overrides of the object that the field holds now, also if another field holds it too.
            if (IsLiveReference(property) && outside.Contains(property.managedReferenceId))
            {
                property.managedReferenceValue = null;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                PrefabUtility.RecordPrefabInstancePropertyModifications(serialized.targetObject);
                serialized.Update();
                property = serialized.FindProperty(field);
            }
            // UserAction could open a dialog and block the Editor.
            PrefabUtility.RevertPropertyOverride(property, InteractionMode.AutomatedAction);
        }
    }
}
