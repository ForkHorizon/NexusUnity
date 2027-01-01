using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityMCP.Runtime;

namespace UnityMCP.Editor
{
    /// <summary>
    /// Registers JSON-RPC methods that inspect and modify Unity objects through <see cref="SerializedObject"/> and <see cref="SerializedProperty"/>.
    /// </summary>
    /// <remarks>
    /// These editor-only operations traverse Unity serialization data, serialize object references for MCP clients, enforce
    /// <see cref="ForceDefaultAttribute"/> fields, and can apply modified properties to live objects, affecting scene or asset state.
    /// </remarks>
    public static partial class MCPServerMethods
    {
        private static void RegisterSerializationMethods()
        {
            _methods["enforce_forced_defaults"] = EnforceForcedDefaults;
            _methods["inspect_object"] = InspectObject;
        }

        private static JToken InspectObject(JToken p)
        {
            EntityId id = ExtractId(p);
            var obj = IdToObject(id);
            if (obj == null) throw new Exception($"Object with ID {id} not found");

            bool detailed = p["detailed"]?.Value<bool>() ?? false;
            var so = new SerializedObject(obj);
            
            JObject result = new JObject();
            var budget = new AnswerBudget();
            var prop = so.GetIterator();
            bool enterChildren = true;
            while (prop.Next(enterChildren))
            {
                enterChildren = false;
                result[prop.name] = SerializeField(prop, detailed, budget);
            }

            result["status"] = "Success";
            result["type"] = obj.GetType().Name;
            result["name"] = obj.name;
            result["instance_id"] = obj.GetRawId();
            
            return result;
        }

        private static int UpdateComponentProperties(SerializedObject so, JObject data, JArray errors, Action<SerializedProperty, JToken> write = null)
        {
            int updatedCount = 0;
            var written = new List<KeyValuePair<string, JToken>>();
            foreach (var propPair in data)
            {
                try
                {
                    SerializedProperty prop = FindPropertyFuzzy(so, propPair.Key);
                    if (prop == null) throw new Exception("Property not found");
                    ApplyValueOrRestore(so, prop, propPair.Value, written, write);
                    updatedCount++;
                }
                catch (Exception e) { errors.Add(new JObject { ["field"] = propPair.Key, ["error"] = e.Message }); }
            }
            return updatedCount;
        }

        private static SerializedProperty FindPropertyFuzzy(SerializedObject so, string name)
        {
            var prop = so.FindProperty(name);
            if (prop != null) return prop;

            if (name.Length > 0)
            {
                string mName = "m_" + char.ToUpper(name[0]) + name.Substring(1);
                prop = so.FindProperty(mName);
                if (prop != null) return prop;
                string underscoreName = "_" + char.ToLower(name[0]) + name.Substring(1);
                prop = so.FindProperty(underscoreName);
                if (prop != null) return prop;
            }

            var iterator = so.GetIterator();
            bool enterChildren = true;
            while (iterator.Next(enterChildren))
            {
                enterChildren = false;
                string propName = iterator.name;
                string cleanPropName = propName.StartsWith("m_") ? propName.Substring(2) : propName;
                cleanPropName = cleanPropName.StartsWith("_") ? cleanPropName.Substring(1) : cleanPropName;
                if (string.Equals(cleanPropName, name, StringComparison.OrdinalIgnoreCase)) return so.FindProperty(propName);
            }
            return null;
        }

        private static void ApplyValueToProperty(SerializedProperty prop, JToken value)
        {
            switch (prop.propertyType)
            {
                case SerializedPropertyType.Integer: prop.intValue = ConvertOrFail(prop, value, v => (int)v, "a whole number"); break;
                case SerializedPropertyType.Boolean: prop.boolValue = ConvertOrFail(prop, value, v => (bool)v, "true or false"); break;
                case SerializedPropertyType.Float: prop.floatValue = ConvertOrFail(prop, value, v => (float)v, "a number"); break;
                case SerializedPropertyType.String: prop.stringValue = value is JValue single ? single.ToString(CultureInfo.InvariantCulture) : value.ToString(); break;
                default: ApplyComplexValueToProperty(prop, value); break;
            }
        }

        /// <summary>Writes one value. If that fails, <paramref name="so"/> is again as before this value, and the exception goes on.</summary>
        /// <remarks>Right only while nothing of this call has been applied: <paramref name="written"/> holds the earlier values, which are written again.</remarks>
        private static void ApplyValueOrRestore(SerializedObject so, SerializedProperty prop, JToken value, List<KeyValuePair<string, JToken>> written, Action<SerializedProperty, JToken> write = null)
        {
            write ??= ApplyValueToProperty;
            string path = prop.propertyPath;
            try { write(prop, value); }
            catch
            {
                so.Update();
                foreach (var done in written) write(so.FindProperty(done.Key), done.Value);
                throw;
            }
            written.Add(new KeyValuePair<string, JToken>(path, value));
        }

        private static void ApplyComplexValueToProperty(SerializedProperty prop, JToken value)
        {
            if (prop.isArray)
            {
                if (!(value is JArray arr)) throw CannotWrite(prop, $"needs a JSON array, not {Shorten(value)}.");
                prop.arraySize = arr.Count;
                for (int i = 0; i < arr.Count; i++) ApplyValueToProperty(prop.GetArrayElementAtIndex(i), arr[i]);
                return;
            }

            switch (prop.propertyType)
            {
                case SerializedPropertyType.Generic: ApplyNestedObject(prop, value); break;
                case SerializedPropertyType.Vector2:
                case SerializedPropertyType.Vector3:
                case SerializedPropertyType.Vector4:
                case SerializedPropertyType.Rect:
                case SerializedPropertyType.Bounds: ApplyVectorValue(prop, value); break;
                case SerializedPropertyType.Color:
                    if (value.Type != JTokenType.String || !ColorUtility.TryParseHtmlString((string)value, out Color color))
                        throw CannotWrite(prop, $"needs a colour as \"#RRGGBB\", \"#RRGGBBAA\" or a name such as \"red\", not {Shorten(value)}.");
                    prop.colorValue = color;
                    break;
                case SerializedPropertyType.Enum: ApplyEnumValue(prop, value); break;
                case SerializedPropertyType.ObjectReference: ApplyObjectReferenceValue(prop, value); break;
                default: throw CannotWrite(prop, $"is of the type {prop.propertyType}, which cannot be written yet. Change it from C# code.");
            }
        }

        private static void ApplyNestedObject(SerializedProperty prop, JToken value)
        {
            var names = new List<string>();
            foreach (SerializedProperty child in DirectChildren(prop)) names.Add(child.name);

            if (!(value is JObject fields) || fields.Count == 0)
                throw CannotWrite(prop, $"needs a JSON object with some of these fields: {ListNames(names)}.");
            foreach (var field in fields)
                if (!names.Contains(field.Key)) throw CannotWrite(prop, $"has no field '{field.Key}'. Fields: {ListNames(names)}.");

            foreach (SerializedProperty child in DirectChildren(prop))
                if (fields.TryGetValue(child.name, out JToken childValue)) ApplyValueToProperty(child, childValue);
        }

        /// <summary>Steps through the fields of a nested object. The depth ends the loop: EqualContents ends it too early in a [SerializeReference] circle.</summary>
        private static IEnumerable<SerializedProperty> DirectChildren(SerializedProperty prop)
        {
            SerializedProperty child = prop.Copy();
            for (bool enter = true; child.Next(enter) && child.depth > prop.depth; enter = false) yield return child;
        }

        private static void ApplyVectorValue(SerializedProperty prop, JToken value)
        {
            const string xy = "an object with the keys x, y";
            float Number(JToken from, string key, float old) => (float)(from[key] ?? old);

            switch (prop.propertyType)
            {
                case SerializedPropertyType.Vector2:
                    Vector2 v2 = prop.vector2Value;
                    RequireKeys(prop, value, xy, "x", "y");
                    prop.vector2Value = ConvertOrFail(prop, value, v => new Vector2(Number(v, "x", v2.x), Number(v, "y", v2.y)), xy);
                    break;
                case SerializedPropertyType.Vector3:
                    const string xyz = xy + ", z, or an array of 3 numbers";
                    if (value.Type != JTokenType.Array) RequireKeys(prop, value, xyz, "x", "y", "z");
                    prop.vector3Value = ConvertOrFail(prop, value, v => ParseVector3(v, prop.vector3Value), xyz);
                    break;
                case SerializedPropertyType.Vector4:
                    const string xyzw = xy + ", z, w";
                    Vector4 v4 = prop.vector4Value;
                    RequireKeys(prop, value, xyzw, "x", "y", "z", "w");
                    prop.vector4Value = ConvertOrFail(prop, value, v => new Vector4(Number(v, "x", v4.x), Number(v, "y", v4.y), Number(v, "z", v4.z), Number(v, "w", v4.w)), xyzw);
                    break;
                case SerializedPropertyType.Rect:
                    const string sides = xy + ", width, height";
                    Rect r = prop.rectValue;
                    RequireKeys(prop, value, sides, "x", "y", "width", "height");
                    prop.rectValue = ConvertOrFail(prop, value, v => new Rect(Number(v, "x", r.x), Number(v, "y", r.y), Number(v, "width", r.width), Number(v, "height", r.height)), sides);
                    break;
                case SerializedPropertyType.Bounds:
                    const string centre = "its centre as an object with the keys x, y, z (its size, and the form {center, size}, cannot be written yet)";
                    RequireKeys(prop, value, centre, "x", "y", "z");
                    prop.boundsValue = new Bounds(ConvertOrFail(prop, value, v => ParseVector3(v, prop.boundsValue.center), centre), prop.boundsValue.size);
                    break;
            }
        }

        private static void ApplyObjectReferenceValue(SerializedProperty prop, JToken value)
        {
            JToken id = value is JObject ? value["instance_id"] : value;
            bool clears = id != null && (id.Type == JTokenType.Null
                || (id.Type == JTokenType.Integer || (id.Type == JTokenType.String && value is JObject)) && id.ToString() == "0");
            if (clears) { prop.objectReferenceValue = null; return; }

            UnityEngine.Object found;
            if (value is JObject && id != null || value.Type == JTokenType.Integer) found = FindReferenceById(prop, id);
            else if (value.Type == JTokenType.String) found = FindReferenceByPath(prop, value);
            else if (value is JObject && value["guid"] != null && value["file_id"] != null) found = FindReferenceByGuid(prop, value["guid"], value["file_id"]);
            else throw CannotWrite(prop, $"needs a reference: an instance_id as a number, an asset path, {{\"instance_id\"}}, {{\"guid\", \"file_id\"}} or null, not {Shorten(value)}.");

            // Unity decides whether the object fits: it stores null for one of a wrong type,
            // and a fitting component of a GameObject that is sent to a component field.
            prop.objectReferenceValue = found;
            UnityEngine.Object stored = prop.objectReferenceValue;
            bool fits = stored == found || (stored is Component part && part != null && part.gameObject == found);
            if (!fits) throw CannotWrite(prop, WrongTypeText(prop, found));
        }

        private static UnityEngine.Object FindReferenceById(SerializedProperty prop, JToken id)
        {
            UnityEngine.Object found = IdToObject(ExtractIdFromToken(id));
            if (found != null) return found;
            throw CannotWrite(prop, $": no object has the instance_id {Shorten(id)}. Ids change when a scene is opened again; look the object up again.");
        }

        private static UnityEngine.Object FindReferenceByPath(SerializedProperty prop, JToken value)
        {
            string path = (string)value;
            if (long.TryParse(path, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                throw CannotWrite(prop, $": {Shorten(value)} is a text. Send the id as a number.");
            UnityEngine.Object found = path.Length == 0 ? null : AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(path);
            if (found != null) return found;
            throw CannotWrite(prop, $": no asset at {Shorten(value)}. Send null to clear the reference.");
        }

        private static UnityEngine.Object FindReferenceByGuid(SerializedProperty prop, JToken guid, JToken fileId)
        {
            string path = AssetDatabase.GUIDToAssetPath(guid.ToString());
            if (string.IsNullOrEmpty(path)) throw CannotWrite(prop, $": no asset has the guid {Shorten(guid)}.");

            bool canBeWhole = fileId.Type == JTokenType.Integer || fileId.Type == JTokenType.String;
            if (!canBeWhole || !long.TryParse(((JValue)fileId).ToString(CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out long wanted))
                throw CannotWrite(prop, $": file_id must be a whole number, not {Shorten(fileId)}.");

            foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(path))
                if (asset != null && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(asset, out _, out long id) && id == wanted) return asset;
            throw CannotWrite(prop, $": '{path}' has no object with the file_id {Shorten(fileId)}. unity_asset_manager explore lists them.");
        }

        /// <summary>Says which type a reference needs. The name in prop.type is only for people: it can differ from the C# name.</summary>
        private static string WrongTypeText(SerializedProperty prop, UnityEngine.Object found)
        {
            string need = prop.type.Replace("PPtr<", "").TrimStart('$').TrimEnd('>');
            string text = $"needs a {need}, not the {found.GetType().Name} '{found.name}'.";
            if (EditorUtility.IsPersistent(found)) return text + " unity_asset_manager explore lists the sub-assets of a file.";
            return found is GameObject ? text + " Send the instance_id of its component." : text;
        }

        private static void ApplyEnumValue(SerializedProperty prop, JToken value)
        {
            if (value.Type == JTokenType.Integer) { ApplyEnumNumber(prop, value); return; }
            int index = value.Type == JTokenType.String ? Array.IndexOf(prop.enumDisplayNames, (string)value) : -1;
            if (index < 0) throw CannotWrite(prop, $"has no value {Shorten(value)}. Valid: {ListNames(prop.enumDisplayNames)}.");
            prop.enumValueIndex = index;
        }

        private static void ApplyEnumNumber(SerializedProperty prop, JToken value)
        {
            // Unity stores nothing for a position outside the list and only logs an error, so check before the write.
            string[] names = prop.enumDisplayNames;
            bool inList = long.TryParse(value.ToString(Formatting.None), NumberStyles.Integer, CultureInfo.InvariantCulture, out long number) && number >= 0 && number < names.Length;
            if (!inList) throw CannotWrite(prop, $"has no entry {Shorten(value)}. A number is the position in the list, from 0. Valid: {ListNames(names)}.");
            prop.enumValueIndex = (int)number;
        }

        /// <summary>The error for a value that does not fit: the path of the property, then <paramref name="text"/>, which may begin with a colon.</summary>
        private static Exception CannotWrite(SerializedProperty prop, string text)
        {
            string gap = text.StartsWith(":", StringComparison.Ordinal) ? "" : " ";
            return new Exception($"'{prop.propertyPath}'{gap}{text}");
        }

        private static string Shorten(JToken value)
        {
            string text = value.ToString(Formatting.None);
            return text.Length > 60 ? text.Substring(0, 57) + "..." : text;
        }

        private static string ListNames(IReadOnlyCollection<string> names)
        {
            const int most = 40;
            string text = string.Join(", ", names.Take(most));
            return names.Count > most ? $"{text} and {names.Count - most} more" : text;
        }

        private static T ConvertOrFail<T>(SerializedProperty prop, JToken value, Func<JToken, T> convert, string need)
        {
            try { return convert(value); }
            catch (Exception e) when (e is FormatException || e is OverflowException || e is ArgumentException || e is InvalidCastException)
            {
                throw CannotWrite(prop, $"needs {need}, not {Shorten(value)}.");
            }
        }

        private static void RequireKeys(SerializedProperty prop, JToken value, string need, params string[] keys)
        {
            if (value is JObject given && given.Count > 0 && given.Properties().All(p => keys.Contains(p.Name))) return;
            throw CannotWrite(prop, $"needs {need}, not {Shorten(value)}.");
        }

        private static JToken EnforceForcedDefaults(JToken p)
        {
            if (p == null || p["instance_id"] == null) throw new Exception("instance_id required");
            var go = MCPServerMethods.IdToObject(MCPServerMethods.ExtractId(p)) as GameObject;
            if (go == null) throw new Exception("Object not found");

            int count = 0;
            foreach (var comp in go.GetComponents<MonoBehaviour>())
            {
                if (comp == null) continue;
                count += EnforceOnComponent(comp);
            }
            return $"Enforced {count} default values on {go.name}";
        }

        private static int EnforceOnComponent(MonoBehaviour comp)
        {
            int enforcedCount = 0;
            var fields = comp.GetType().GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            SerializedObject so = new SerializedObject(comp);
            foreach (var field in fields)
            {
                var attr = field.GetCustomAttribute<ForceDefaultAttribute>();
                if (attr == null) continue;
                var prop = so.FindProperty(field.Name);
                if (prop == null) continue;
                Undo.RecordObject(comp, "Enforce Default");
                if (attr.DefaultValue != null) { ApplyValueToProperty(prop, attr.DefaultValue); enforcedCount++; }
            }
            so.ApplyModifiedProperties();
            return enforcedCount;
        }

        private static void ApplyValueToProperty(SerializedProperty prop, object value)
        {
            if (value is bool b) prop.boolValue = b;
            else if (value is int i) prop.intValue = i;
            else if (value is float f) prop.floatValue = f;
            else if (value is string s) prop.stringValue = s;
            else if (value is Vector3 v) prop.vector3Value = v;
        }

        /// <summary>Writes one value for set_property and edit_prefab_asset. A whole number for an enum, mask, array size or character stays the raw number.</summary>
        private static void ApplySingleEdit(SerializedProperty prop, JToken value)
        {
            bool raw = prop.propertyType is SerializedPropertyType.Enum or SerializedPropertyType.LayerMask
                or SerializedPropertyType.RenderingLayerMask or SerializedPropertyType.ArraySize or SerializedPropertyType.Character;
            try
            {
                if (raw && value.Type == JTokenType.Integer) ApplyRawNumber(prop, ToRawNumber(prop, value));
                else ApplyValueToProperty(prop, value);
            }
            catch (Exception) when (LosesReferenceOnSave(prop, value, out _, out _))
            {
                // Unity itself refuses a scene object in an asset, and the converter then blames the type. The check below names the reason.
            }
            if (LosesReferenceOnSave(prop, value, out SerializedProperty at, out string name))
                throw CannotWrite(at, $"is saved in a file, but '{name}' is an object of a scene or was never saved. Unity would store null.");
        }

        private static int ToRawNumber(SerializedProperty prop, JToken value)
        {
            try { return (int)value; }
            catch (OverflowException) { throw CannotWrite(prop, $"needs a whole number from {int.MinValue} to {int.MaxValue}, not {Shorten(value)}."); }
        }

        private static void ApplyRawNumber(SerializedProperty prop, int number)
        {
            bool fits = number >= 0 || prop.propertyType != SerializedPropertyType.ArraySize;
            if (fits) prop.intValue = number;
            // Unity cuts a number that is too large for the field, for example for a character.
            if (!fits || prop.intValue != number) throw CannotWrite(prop, $"cannot hold the number {number}.");
        }

        /// <summary>True if the edited object lives in a file and <paramref name="value"/> puts in an object that is in no file; <paramref name="at"/> is the field.</summary>
        /// <remarks>Call it after the write, also after one that failed: an array has its new size by then.</remarks>
        private static bool LosesReferenceOnSave(SerializedProperty prop, JToken value, out SerializedProperty at, out string name)
        {
            at = prop;
            name = null;
            if (prop.propertyType == SerializedPropertyType.ObjectReference)
            {
                JToken id = value is JObject ? value["instance_id"] : value.Type == JTokenType.Integer ? value : null;
                UnityEngine.Object held = IdToObject(ExtractIdFromToken(id));
                if (held == null || !IsOutsideTheFileOf(prop.serializedObject.targetObject, held)) return false;
                name = held.name;
                return true;
            }
            if (prop.propertyType != SerializedPropertyType.Generic) return false;

            if (prop.isArray && value is JArray items)
            {
                for (int i = 0; i < items.Count && i < prop.arraySize; i++)
                    if (LosesReferenceOnSave(prop.GetArrayElementAtIndex(i), items[i], out at, out name)) return true;
            }
            else if (value is JObject fields)
            {
                foreach (SerializedProperty child in DirectChildren(prop))
                    if (fields.TryGetValue(child.name, out JToken sent) && LosesReferenceOnSave(child, sent, out at, out name)) return true;
            }
            return false;
        }

        private static bool IsOutsideTheFileOf(UnityEngine.Object edited, UnityEngine.Object held)
        {
            if (EditorUtility.IsPersistent(held)) return false;
            if (EditorUtility.IsPersistent(edited)) return true;
            var scene = SceneOf(edited);
            return scene.IsValid() && EditorSceneManager.IsPreviewScene(scene) && SceneOf(held) != scene;
        }

        private static UnityEngine.SceneManagement.Scene SceneOf(UnityEngine.Object obj)
        {
            GameObject go = obj is Component part ? part.gameObject : obj as GameObject;
            return go != null ? go.scene : default;
        }
    }
}
