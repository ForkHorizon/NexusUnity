// Finds the object that a reference field needs, by id, asset path or GUID. It never guesses: if several objects fit, the error lists them.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace UnityMCP.Editor
{
    public static partial class MCPServerMethods
    {
        private const int MaxListedObjects = 20;
        private const int MaxListedTypes = 10;
        private const string SendFileId = "Send {\"guid\", \"file_id\"} of one of them; unity_asset_manager explore lists them.";

        private static void ApplyObjectReferenceValue(SerializedProperty prop, JToken value)
        {
            // Assigned again, because the object that the search tried last can be another one.
            prop.objectReferenceValue = FindReference(prop, value);
        }

        /// <summary>The object that <paramref name="value"/> names and that fits the field, or null to clear the field. Everything else is an exception.</summary>
        private static UnityEngine.Object FindReference(SerializedProperty prop, JToken value)
        {
            if (value.Type == JTokenType.Null) return null;
            if (value is JObject form) return FindReferenceByKeys(prop, form);

            // A GUID can consist of digits only, so it is checked before the ids.
            string text = value.Type == JTokenType.String ? (string)value : null;
            if (text != null && text.Length == 32 && text.All(Uri.IsHexDigit)) return FindInFile(prop, PathOfGuid(value), null, null, NoAssetHasGuid(value));
            if (IsWholeNumber(value)) return FindReferenceById(prop, value);
            if (text != null) return FindInFile(prop, text, null, null, NoAssetAt(value));
            throw NeedsReference(prop, value);
        }

        private static UnityEngine.Object FindReferenceByKeys(SerializedProperty prop, JObject form)
        {
            JToken path = form["path"], guid = form["guid"], name = form["name"];
            bool isByGuid = IsFilledText(guid);
            string file = isByGuid ? PathOfGuid(guid) : IsFilledText(path) ? (string)path : null;
            bool hasId = form.TryGetValue("instance_id", out JToken id);
            if (hasId)
            {
                if (!(isByGuid || IsAssetPath(file)) || !IsOutdated(id, form, file)) return FindReferenceById(prop, id);
                if (name?.Type == JTokenType.Null) name = null;
            }
            if (isByGuid && form.TryGetValue("file_id", out JToken fileId)) return FindReferenceByFileId(prop, guid, fileId);

            // Next to an id the other keys are not checked.
            bool isKnown = hasId || ((path == null) != (guid == null) && form.Properties().All(p => p.Name is "path" or "guid" or "name" or "type"));
            if (!isKnown || file == null || (name != null && !IsFilledText(name))) throw NeedsReference(prop, form);
            string type = IsFilledText(form["type"]) ? (string)form["type"] : null;
            return FindInFile(prop, file, (string)name, type, isByGuid ? NoAssetHasGuid(guid) : NoAssetAt(path));
        }

        /// <summary>False for the path of an object in a scene: tools that return such an object call it "path" too.</summary>
        private static bool IsAssetPath(string path) => path != null
            && (Regex.IsMatch(path, @"\A(Assets|Packages)/", RegexOptions.IgnoreCase) || AssetDatabase.AssetPathToGUID(path).Length > 0);

        /// <summary>After a restart of the Editor an id can belong to no object or to another one. The file, name and type that were sent stay right.</summary>
        private static bool IsOutdated(JToken id, JObject form, string file)
        {
            if (IsZeroOrNull(id) || !IsWholeNumber(id)) return false;
            UnityEngine.Object found = ObjectWithId(id);
            if (found == null) return true;
            JToken name = form["name"], type = form["type"];
            bool isNamed = name == null || name.Type == JTokenType.Null || (name.Type == JTokenType.String && (string)name == found.name);
            bool isOfType = !IsFilledText(type) || (string)type == found.GetType().Name;
            if (AssetDatabase.GetAssetPath(found) == file) return !isNamed || !isOfType;
            GameObject holder = HolderOf(found);
            return holder == null || HierarchyPath(holder) != file;
        }

        private static bool IsZeroOrNull(JToken id) =>
            id.Type == JTokenType.Null || (IsWholeNumber(id) && TryReadWhole(id, out long number) && number == 0);

        private static UnityEngine.Object FindReferenceById(SerializedProperty prop, JToken id)
        {
            if (IsZeroOrNull(id)) return null;
            UnityEngine.Object found = ObjectWithId(id);
            if (found == null)
                throw CannotWrite(prop, $": no object has the instance_id {Shorten(id)}. Ids change when a scene is opened again; look the object up again.");
            return FitObjectWithId(prop, found);
        }

        private static UnityEngine.Object ObjectWithId(JToken id)
        {
            if (!IsWholeNumber(id) || !TryReadWhole(id, out long number)) return null;
            UnityEngine.Object found = IdToObject(ExtractIdFromToken(new JValue(number.ToString(CultureInfo.InvariantCulture))));
            // The protocol cuts a longer number to the id of another object.
            return found != null && found.GetRawId() == number ? found : null;
        }

        private static UnityEngine.Object FitObjectWithId(SerializedProperty prop, UnityEngine.Object found)
        {
            // First, because Unity refuses such an object of every type, and then no candidate would seem to fit.
            FailIfLostOnSave(prop, found);
            if (!Fits(prop, found) && AssetDatabase.IsMainAsset(found))
            {
                string path = AssetDatabase.GetAssetPath(found);
                return FindInFile(prop, path, null, null, NoAssetAt(path));
            }
            return FitOrFindComponent(prop, found);
        }

        private static UnityEngine.Object FindReferenceByFileId(SerializedProperty prop, JToken guid, JToken fileId)
        {
            string path = PathOfGuid(guid);
            List<UnityEngine.Object> all = ObjectsInFile(path, LoadMainObject(path));
            if (all.Count == 0) throw CannotWrite(prop, NoAssetHasGuid(guid));

            bool canBeWhole = fileId.Type == JTokenType.Integer || fileId.Type == JTokenType.String;
            if (!canBeWhole || !TryReadWhole(fileId, out long wanted))
                throw CannotWrite(prop, $": file_id must be a whole number, not {Shorten(fileId)}.");

            foreach (var asset in all)
                if (AssetDatabase.TryGetGUIDAndLocalFileIdentifier(asset, out _, out long id) && id == wanted) return FitOrFindComponent(prop, asset);
            throw CannotWrite(prop, $": '{path}' has no object with the file_id {Shorten(fileId)}. unity_asset_manager explore lists them.");
        }

        /// <summary>Returns the object itself, its GameObject, or the one component of it that fits. An object in a file never leads to its GameObject.</summary>
        private static UnityEngine.Object FitOrFindComponent(SerializedProperty prop, UnityEngine.Object found)
        {
            if (Fits(prop, found)) return found;
            bool isInFile = EditorUtility.IsPersistent(found);
            var holder = found as GameObject;
            if (found is Component part && !isInFile) holder = part.gameObject;
            if (holder == null) throw CannotWrite(prop, WrongTypeText(prop, found));
            if (holder != found && Fits(prop, holder)) return holder;

            UnityEngine.Object component = OnlyComponentThatFits(prop, holder);
            if (component != null) return component;
            if (isInFile) throw CannotWrite(prop, WrongTypeText(prop, found));
            string[] has = ComponentsOf(holder).Select(c => c.GetType().Name).Distinct().ToArray();
            throw CannotWrite(prop, $"needs a {NeededType(prop)}; the GameObject '{holder.name}' has: {ListNames(has, MaxListedObjects)}.");
        }

        /// <summary>The component that fits, or null if there is none. Several are an exception that lists them.</summary>
        private static Component OnlyComponentThatFits(SerializedProperty prop, GameObject holder)
        {
            List<Component> hits = ComponentsOf(holder).Where(c => Fits(prop, c)).ToList();
            if (hits.Count < 2) return hits.FirstOrDefault();
            string[] ids = hits.Select(c => $"{c.GetType().Name} (instance_id {c.GetRawId().ToString(CultureInfo.InvariantCulture)})").ToArray();
            throw CannotWrite(prop, $"needs a {NeededType(prop)}; the GameObject '{holder.name}' has {hits.Count} that fit: {ListNames(ids, MaxListedObjects)}. "
                + "Send the instance_id of one of them.");
        }

        /// <summary>All components. One whose script is missing is left out.</summary>
        private static IEnumerable<Component> ComponentsOf(GameObject holder) => holder.GetComponents<Component>().Where(c => c != null);

        /// <summary>The one object of the file that fits. Without a name the main object and the root of a prefab come first.</summary>
        /// <param name="type">The C# name of a type. It only picks between several objects with the same name.</param>
        private static UnityEngine.Object FindInFile(SerializedProperty prop, string path, string name, string type, string missing)
        {
            UnityEngine.Object main = LoadMainObject(path);
            var root = main as GameObject;
            if (name == null)
            {
                if (Fits(prop, main)) return main;
                UnityEngine.Object component = root == null ? null : OnlyComponentThatFits(prop, root);
                if (component != null) return component;
            }

            List<UnityEngine.Object> all = ObjectsInFile(path, main);
            if (all.Count == 0) throw CannotWrite(prop, missing);
            List<UnityEngine.Object> fitting = all.Where(o => Fits(prop, o)).ToList();
            List<UnityEngine.Object> hits = fitting;
            if (name != null) hits = fitting.Where(o => o.name == name).ToList();
            else if (root != null) hits = fitting.Where(o => !(o is GameObject || o is Component)).ToList();

            if (hits.Count == 1) return hits[0];
            List<UnityEngine.Object> typed = hits.Where(o => name != null && o.GetType().Name == type).ToList();
            if (typed.Count == 1) return typed[0];
            if (hits.Count > 0) throw CannotWrite(prop, SeveralText(prop, path, name, hits));
            throw CannotWrite(prop, fitting.Count > 0 ? OtherNamesText(prop, path, name, fitting) : NothingFitsText(prop, path, all));
        }

        private static string SeveralText(SerializedProperty prop, string path, string name, List<UnityEngine.Object> hits)
        {
            string file = $"needs a {NeededType(prop)}; '{path}' has {hits.Count.ToString(CultureInfo.InvariantCulture)}";
            if (name != null) return $"{file} with the name {Shorten(new JValue(name))}: {ListNames(TypesAndFileIds(hits), MaxListedObjects)}. {SendFileId}";
            string[] names = SortedNames(hits);
            return $"{file} that fit: {ListNames(names, MaxListedObjects)}. {SendPathAndName(path, names)}";
        }

        private static string[] TypesAndFileIds(List<UnityEngine.Object> objects) => objects.Select(o =>
        {
            AssetDatabase.TryGetGUIDAndLocalFileIdentifier(o, out _, out long id);
            return $"{o.GetType().Name} (file_id {id.ToString(CultureInfo.InvariantCulture)})";
        }).OrderBy(t => t, StringComparer.Ordinal).ToArray();

        /// <summary>Objects of the file fit, but none that was asked for: another name was sent, or they are on children of the prefab.</summary>
        private static string OtherNamesText(SerializedProperty prop, string path, string name, List<UnityEngine.Object> fitting)
        {
            string need = NeededType(prop);
            string[] names = SortedNames(fitting);
            string list = ListNames(names, MaxListedObjects);
            if (name != null) return $": '{path}' has no {need} with the name {Shorten(new JValue(name))}. It has: {list}.";
            return $"needs a {need}; the root of '{path}' has none, but these children have one: {list}. {SendPathAndName(path, names)}";
        }

        private static string NothingFitsText(SerializedProperty prop, string path, List<UnityEngine.Object> all)
        {
            string need = NeededType(prop);
            string[] types = all.Select(o => o.GetType().Name).Distinct().OrderBy(t => t, StringComparer.Ordinal).ToArray();
            string text = $"needs a {need}; '{path}' has only: {ListNames(types, MaxListedTypes)}.";
            bool isPlainTexture = AssetImporter.GetAtPath(path) is TextureImporter importer && importer.textureType != TextureImporterType.Sprite;
            if (need != nameof(Sprite) || !isPlainTexture) return text;
            return $"{text} The texture is not imported as a sprite. Nexus cannot change import settings: in '{path}.meta' set textureType to 8 "
                + "and spriteMode to 1, call refresh_assets, then send the value again.";
        }

        /// <summary>An object without a name cannot be asked for by name.</summary>
        private static string SendPathAndName(string path, string[] names)
        {
            string first = names.FirstOrDefault(n => n.Length > 0);
            return first == null ? SendFileId : $"Send {{\"path\": {JsonConvert.ToString(path)}, \"name\": {JsonConvert.ToString(first)}}}.";
        }

        private static string[] SortedNames(List<UnityEngine.Object> objects) =>
            objects.Select(o => o.name).Distinct().OrderBy(n => n, StringComparer.Ordinal).ToArray();

        private static UnityEngine.Object LoadMainObject(string path) => string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadMainAssetAtPath(path);

        /// <summary>The main object first, then the others without Unity's own helper clips.</summary>
        private static List<UnityEngine.Object> ObjectsInFile(string path, UnityEngine.Object main)
        {
            var all = new List<UnityEngine.Object>();
            if (main != null) all.Add(main);
            // For a scene Unity writes an error into the log here.
            if (string.IsNullOrEmpty(path) || path.EndsWith(".unity", StringComparison.OrdinalIgnoreCase)) return all;
            all.AddRange(AssetDatabase.LoadAllAssetsAtPath(path)
                .Where(o => o != null && o != main && !o.name.StartsWith("__preview__", StringComparison.Ordinal)));
            return all;
        }

        /// <summary>Tries a candidate. Leaves it assigned if Unity accepts it.</summary>
        /// <remarks>Unity stores null for a wrong type, and a component of a GameObject that is sent to a component field: both do not fit.</remarks>
        private static bool Fits(SerializedProperty prop, UnityEngine.Object candidate)
        {
            if (candidate == null) return false;
            prop.objectReferenceValue = candidate;
            return prop.objectReferenceValue == candidate;
        }

        private static void FailIfLostOnSave(SerializedProperty prop, UnityEngine.Object found)
        {
            if (WouldBeLostOnSave(prop.serializedObject.targetObject, found))
                throw CannotWrite(prop, $"is saved in a file, but '{found.name}' is an object of a scene or was never saved. Unity would store null.");
        }

        private static bool WouldBeLostOnSave(UnityEngine.Object target, UnityEngine.Object found)
        {
            if (EditorUtility.IsPersistent(found)) return false;
            if (EditorUtility.IsPersistent(target)) return true;
            Scene home = SceneOf(target);
            return home.IsValid() && EditorSceneManager.IsPreviewScene(home) && SceneOf(found) != home;
        }

        private static Scene SceneOf(UnityEngine.Object obj)
        {
            GameObject go = HolderOf(obj);
            return go != null ? go.scene : default;
        }

        private static GameObject HolderOf(UnityEngine.Object obj) => obj is Component part ? part.gameObject : obj as GameObject;

        private static bool IsFilledText(JToken value) => value?.Type == JTokenType.String && ((string)value).Length > 0;

        private static bool IsWholeNumber(JToken value) =>
            value.Type == JTokenType.Integer || (value.Type == JTokenType.String && Regex.IsMatch((string)value, @"\A-?[0-9]+\z"));

        private static bool TryReadWhole(JToken value, out long number) =>
            long.TryParse(((JValue)value).ToString(CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out number);

        private static string PathOfGuid(JToken guid) => AssetDatabase.GUIDToAssetPath(((string)guid).ToLowerInvariant());

        private static string NoAssetAt(JToken path) => $": no asset at {Shorten(path)}. Send null to clear the reference.";

        private static string NoAssetHasGuid(JToken guid) => $": no asset has the guid {Shorten(guid)}.";

        private static Exception NeedsReference(SerializedProperty prop, JToken value) => CannotWrite(prop,
            "needs a reference: an instance_id, an asset path, a GUID, {\"path\", \"name\"}, {\"guid\", \"name\"}, {\"guid\", \"file_id\"} or null, "
            + $"not {Shorten(value)}.");

        /// <summary>The name in prop.type is only for people: it can differ from the C# name.</summary>
        private static string NeededType(SerializedProperty prop) => prop.type.Replace("PPtr<", "").TrimStart('$').TrimEnd('>');

        private static string WrongTypeText(SerializedProperty prop, UnityEngine.Object found)
        {
            string text = $"needs a {NeededType(prop)}, not the {found.GetType().Name} '{found.name}'.";
            return EditorUtility.IsPersistent(found) ? text + " unity_asset_manager explore lists the sub-assets of a file." : text;
        }
    }
}
