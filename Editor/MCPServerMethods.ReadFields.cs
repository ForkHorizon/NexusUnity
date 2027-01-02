// Answers component_values: named fields of one component, or one row per component of a whole subtree.
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace UnityMCP.Editor
{
    public static partial class MCPServerMethods
    {
        private const string FieldNotesKey = "$notes";
        private const int DefaultSubtreeRows = 100;
        private const int MaxSubtreeRows = 500;
        private const int MaxSubtreeCharacters = 20000;

        private static string[] AskedNames(JArray fields)
        {
            if (fields == null || fields.Count == 0) throw new Exception("fields array is required");
            return fields.Select(field => field.ToString()).Distinct().ToArray();
        }

        private static JObject ReadComponent(Component component, string[] names)
        {
            var result = new JObject();
            var notes = new JObject();
            var budget = new AnswerBudget();
            using (var so = new SerializedObject(component))
            {
                foreach (string name in names)
                {
                    FieldRead read = ReadField(component, so, name, budget);
                    result[name] = read.Value;
                    if (read.Code != null) notes[name] = NoteToJson(read);
                }
            }

            // Last, so that an asked name that equals the key cannot replace the notes.
            if (notes.Count > 0) result[FieldNotesKey] = notes;
            return result;
        }

        private static JObject NoteToJson(FieldRead read) => new JObject { ["code"] = read.Code, ["message"] = read.Message };

        /// <summary>One name of one component: the serialized field if there is one, otherwise the member path.</summary>
        private static FieldRead ReadField(Component component, SerializedObject so, string name, AnswerBudget budget)
        {
            try
            {
                SerializedProperty prop = FindPropertyFuzzy(so, name);
                if (prop != null) return new FieldRead(SerializeField(prop, false, budget));
            }
            catch (Exception e) { return new FieldRead(null, "unreadable", $"Unity could not convert '{name}': {e.Message}"); }
            return ReadMemberPath(component, name);
        }

        private static JToken ReadSubtree(JToken p, JArray fields)
        {
            string[] names = AskedNames(fields);
            var start = IdToObject(ExtractId(p)) as GameObject;
            if (start == null) throw new Exception($"GameObject {p["instance_id"]} not found. Nothing was read.");
            string typeName = p["component_name"]?.ToString();
            Type type = FindType(typeName);
            if (type == null || !typeof(Component).IsAssignableFrom(type) || type.ContainsGenericParameters)
                throw new Exception($"Component type '{typeName}' not found. Nothing was read.");
            long maxRows = Math.Min(MaxSubtreeRows, Math.Max(1, p["max_results"]?.Value<long?>() ?? DefaultSubtreeRows));

            // A missing script gives a null entry when the type is Component.
            List<Component> found = start.GetComponentsInChildren(type, true).Where(component => component != null).ToList();
            string root = HierarchyPath(start);
            string shortName = typeName.Substring(typeName.LastIndexOf('.') + 1);
            var budget = new AnswerBudget();
            var rows = new JArray();
            var notes = new JObject();
            int characters = 2;
            foreach (Component component in found)
            {
                if (rows.Count >= maxRows || characters > MaxSubtreeCharacters) break;
                JObject row = DescribeRow(component, root, shortName);
                row["values"] = ReadRowValues(component, names, budget, notes);
                characters += Length(row) + (rows.Count > 0 ? 1 : 0);
                rows.Add(row);
            }

            var answer = new JObject { ["status"] = "Success", ["root"] = root, ["fields"] = new JArray(names), ["total"] = found.Count, ["rows"] = rows };
            if (notes.Count > 0) answer["field_notes"] = notes;
            if (rows.Count < found.Count) AddSubtreeHint(answer, rows.Count, characters > MaxSubtreeCharacters);
            return answer;
        }

        private static JObject DescribeRow(Component component, string root, string askedType)
        {
            GameObject target = component.gameObject;
            string path = HierarchyPath(target);
            var row = new JObject { ["child"] = path.Length > root.Length ? path.Substring(root.Length + 1) : "", ["instance_id"] = target.GetRawId() };
            if (!IsSwitchedOn(target)) row["active"] = false;
            string type = component.GetType().Name;
            if (type != askedType) row["type"] = type;
            return row;
        }

        /// <summary>In a prefab file activeInHierarchy is always false, so there the object and its parents are asked one by one.</summary>
        private static bool IsSwitchedOn(GameObject target)
        {
            if (!EditorUtility.IsPersistent(target)) return target.activeInHierarchy;
            for (Transform cursor = target.transform; cursor != null; cursor = cursor.parent)
                if (!cursor.gameObject.activeSelf) return false;
            return true;
        }

        private static JArray ReadRowValues(Component component, string[] names, AnswerBudget budget, JObject notes)
        {
            var values = new JArray();
            using var so = new SerializedObject(component);
            foreach (string name in names)
            {
                FieldRead read = ReadField(component, so, name, budget);
                values.Add(read.Value);
                if (read.Code == null) continue;
                if (notes[name] is JObject note) note["rows"] = (int)note["rows"] + 1;
                else
                {
                    note = NoteToJson(read);
                    note["rows"] = 1;
                    notes[name] = note;
                }
            }
            return values;
        }

        private static void AddSubtreeHint(JObject answer, int returned, bool isLong)
        {
            string shown = $"Showing {returned} of {answer["total"]}";
            answer["truncated"] = true;
            answer["returned"] = returned;
            answer["hint"] = isLong
                ? $"{shown}, because the answer is long. Name fewer fields or start at a child object."
                : $"{shown}. Raise max_results (at most {MaxSubtreeRows}) or start at a child object.";
        }
    }
}
