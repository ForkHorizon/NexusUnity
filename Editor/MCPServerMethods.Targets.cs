// Path lookup of scene objects, active or not, shared by find_by_path and the picture tools.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace UnityMCP.Editor
{
    public static partial class MCPServerMethods
    {
        private const int MaxListedTargets = 20;

        /// <summary>Full path of an object from its root, without a leading slash: "Canvas/Shop/Buy".</summary>
        internal static string HierarchyPath(GameObject target)
        {
            var names = new List<string>();
            Transform cursor = target.transform;
            while (cursor != null)
            {
                names.Add(cursor.name);
                cursor = cursor.parent;
            }

            names.Reverse();
            return string.Join("/", names.ToArray());
        }

        /// <summary>
        /// Objects with exactly this full path; one leading slash is ignored.
        /// Looks into the open prefab only if the open scenes have no match.
        /// </summary>
        internal static List<GameObject> FindSceneObjectsByPath(string path)
        {
            return FindInScenesThenPrefab(path, false);
        }

        /// <summary>
        /// Objects whose full path is this text or ends with it, cut at a slash; one leading slash is ignored.
        /// Looks into the open prefab only if the open scenes have no match.
        /// </summary>
        internal static List<GameObject> FindSceneObjectsByPathEnd(string path)
        {
            return FindInScenesThenPrefab(path, true);
        }

        /// <summary>
        /// Returns the one object that the path names, or throws an error that says what exists instead.
        /// A full path wins over the end of a path, and the open scenes win over the open prefab.
        /// </summary>
        internal static GameObject ResolveScenePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path?.Replace("/", ""))) throw new Exception("path required");

            GameObject[] all = Resources.FindObjectsOfTypeAll<GameObject>();
            List<GameObject> matches = LookUpPath(all, path);
            if (matches.Count == 0) throw new Exception(DescribePathMiss(all, path));
            if (matches.Count > 1) throw new Exception(DescribePathMatches(path, matches));
            return matches[0];
        }

        private static List<GameObject> FindInScenesThenPrefab(string path, bool byEnd)
        {
            GameObject[] all = Resources.FindObjectsOfTypeAll<GameObject>();
            List<GameObject> matches = ScanForPath(all, path, byEnd, false);
            return matches.Count > 0 ? matches : ScanForPath(all, path, byEnd, true);
        }

        private static List<GameObject> LookUpPath(GameObject[] all, string path)
        {
            bool fromRoot = path.StartsWith("/", StringComparison.Ordinal);
            foreach (bool inPrefab in new[] { false, true })
            {
                List<GameObject> matches = ScanForPath(all, path, false, inPrefab);
                if (matches.Count == 0 && !fromRoot) matches = ScanForPath(all, path, true, inPrefab);
                if (matches.Count > 0) return matches;
            }

            return new List<GameObject>();
        }

        private static List<GameObject> ScanForPath(GameObject[] all, string path, bool byEnd, bool inPrefab)
        {
            var matches = new List<GameObject>();
            string text = path != null && path.StartsWith("/", StringComparison.Ordinal) ? path.Substring(1) : path;
            if (string.IsNullOrEmpty(text)) return matches;

            PrefabStage stage = inPrefab ? PrefabStageUtility.GetCurrentPrefabStage() : null;
            if (inPrefab && stage == null) return matches;

            foreach (GameObject candidate in all)
            {
                // The name is the cheap test; the full path is built only for objects that pass it.
                if (candidate == null || !text.EndsWith(candidate.name, StringComparison.Ordinal)) continue;
                if (inPrefab ? candidate.scene != stage.scene : !IsInOpenScenes(candidate)) continue;
                string fullPath = HierarchyPath(candidate);
                if (fullPath == text || (byEnd && fullPath.EndsWith("/" + text, StringComparison.Ordinal))) matches.Add(candidate);
            }

            return matches;
        }

        /// <summary>True for objects of loaded scenes, DontDestroyOnLoad included; false for prefab files and preview scenes.</summary>
        private static bool IsInOpenScenes(GameObject target)
        {
            return !EditorUtility.IsPersistent(target)
                && target.scene.IsValid()
                && !EditorSceneManager.IsPreviewSceneObject(target);
        }

        private static string DescribePathMatches(string path, List<GameObject> matches)
        {
            List<string> entries = matches.Select(match =>
            {
                string id = match.GetRawId().ToString(CultureInfo.InvariantCulture);
                return $"{id} ({HierarchyPath(match)}{(match.activeInHierarchy ? "" : ", inactive")})";
            }).ToList();
            return $"{matches.Count} objects match '{path}': instance_id {ListAtMostTwenty(entries)}. Use one of these ids.";
        }

        private static string DescribePathMiss(GameObject[] all, string path)
        {
            string miss = $"No object at '{path}' in the open scenes. ";
            for (int cut = path.LastIndexOf('/'); cut > 0; cut = path.LastIndexOf('/', cut - 1))
            {
                string prefix = path.Substring(0, cut);
                List<GameObject> parents = LookUpPath(all, prefix);
                if (parents.Count == 0) continue;

                List<string> children = VisibleNames(parents.SelectMany(
                    parent => parent.transform.Cast<Transform>().Select(child => child.gameObject)));
                return children.Count == 0
                    ? $"{miss}'{prefix}' exists and has no children."
                    : $"{miss}'{prefix}' exists; its children are: {ListAtMostTwenty(children)}.";
            }

            List<string> roots = VisibleNames(all.Where(
                go => go != null && go.transform.parent == null && IsInOpenScenes(go)));
            roots.Sort(StringComparer.Ordinal);
            return roots.Count == 0
                ? miss + "The open scenes are empty."
                : $"{miss}The scene roots are: {ListAtMostTwenty(roots)}.";
        }

        private static List<string> VisibleNames(IEnumerable<GameObject> objects)
        {
            return objects.Where(go => (go.hideFlags & HideFlags.HideInHierarchy) == 0)
                .Select(go => go.name)
                .Distinct()
                .ToList();
        }

        private static string ListAtMostTwenty(List<string> entries)
        {
            string listed = string.Join(", ", entries.Take(MaxListedTargets));
            int left = entries.Count - MaxListedTargets;
            return left > 0 ? $"{listed}, and {left} more" : listed;
        }
    }
}
