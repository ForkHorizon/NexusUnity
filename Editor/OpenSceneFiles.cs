// Takes in the files of open scenes that were changed outside Unity, without Unity's blocking "reload?" dialog.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace UnityMCP.Editor
{
    /// <summary>
    /// Compares the files of the open scenes with a hash from the time when they were opened or saved, and refreshes the
    /// asset database so that a changed scene is loaded again or reported, and unsaved changes are never discarded.
    /// </summary>
    /// <remarks>
    /// Unity notes each open scene that it imports and asks at its next tick whether to reload it. So the reload and the
    /// clearing of that list happen in the same main-thread call as the refresh. All members need the main thread.
    /// </remarks>
    internal static class OpenSceneFiles
    {
        private const string HashKey = "Nexus.SceneFile.";
        private const string ReportKey = "Nexus.SceneFileReport";
        private const string Unreadable = "unreadable";
        private static readonly string[] ConflictMarkers = { "<<<<<<<", "=======", ">>>>>>>" };
        private const string SceneRootsEntry = "--- !u!1660057539 "; // current Unity versions write it as the last one
        private const string NulBytes = "the file has NUL bytes";
        private const string EmptyFileHash = "D41D8CD98F00B204E9800998ECF8427E";

        private const string WillReload = "will_reload";
        private const string Reloaded = "reloaded";
        private const string ReloadFailed = "reload_failed";
        private const string Conflict = "conflict";
        private const string NotLoaded = "not_loaded";
        private const string Refused = "refused";

        private const BindingFlags Any = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
        private static readonly MethodInfo ReloadMethod =
            typeof(EditorSceneManager).GetMethod("ReloadScene", Any, null, new[] { typeof(Scene) }, null);
        private static readonly MethodInfo ClearMethod =
            typeof(EditorSceneManager).GetMethod("ClearOpenScenesChangedOnDisk", Any, null, Type.EmptyTypes, null);

        // The reason of an entry, or its result if it has none, and what the hint of the refresh answer says about it.
        private static readonly (string Word, string Sentence)[] Sentences =
        {
            (WillReload, "The scenes marked will_reload are loaded from disk again: all object ids in them become new, so read them again."),
            ("unsaved_scene", "A scene has unsaved changes and its file was changed too. The Editor keeps its version, the file was not loaded. "
                + "scene_manager save and scene_manager open both overwrite the edit on disk. To keep the Editor version: scene_manager save. "
                + "To keep the version on disk (the unsaved changes are then lost): copy the scene file to a place outside Assets, call "
                + "scene_manager save, put the copy back, refresh again. scene_manager save writes only the active scene, and with path it "
                + "writes the active scene over that file: if the changed scene is not the active one, save it in Unity."),
            ("unsaved_prefab", "A prefab is open with unsaved changes. Save or close it, then refresh again."),
            ("file_missing", "The file of an open scene is gone or empty, and the Editor has the only copy. If it is the active scene, "
                + "scene_manager save writes it again."),
            (NotLoaded, "Unity does not reload scenes in Play Mode. Stop Play Mode, then refresh again."),
            (Refused, "Nothing was refreshed: this Unity version offers no safe way to load the changed scene. Save it or open another "
                + "one, then refresh again.")
        };

        /// <summary>Whether this Unity version has both internal methods that the reload needs.</summary>
        internal static bool HasInternalMethods => ReloadMethod != null && ClearMethod != null;

        /// <summary>
        /// What the last refresh did with the changed scenes, and the reloads before it that no answer has delivered yet.
        /// It survives a script reload.
        /// </summary>
        internal static JArray LastReport =>
            (JArray)NexusJson.Parse(SessionState.GetString(ReportKey, "{\"scenes\":[]}"))["scenes"];

        internal static void StoreReport(JArray scenes) =>
            SessionState.SetString(ReportKey, new JObject { ["scenes"] = scenes.DeepClone() }.ToString(Formatting.None));

        /// <summary>Forgets the entries that an answer has carried to an agent. With two agents the first one takes them.</summary>
        internal static void MarkDelivered(JArray delivered) =>
            StoreReport(new JArray(LastReport.Where(entry => !delivered.Any(other => JToken.DeepEquals(entry, other)))));

        // Only a reload would get lost: a scene that is still not loaded is found and listed again by every refresh, and
        // an old conflict that is solved must not come back.
        private static void AddToReport(JArray scenes)
        {
            var report = (JArray)scenes.DeepClone();
            foreach (JToken old in LastReport.Where(entry => (string)entry["result"] == Reloaded || entry["ids_changed"] != null))
            {
                JToken now = report.FirstOrDefault(entry => (string)entry["path"] == (string)old["path"]);
                if ((string)now?["result"] == Reloaded) continue;
                if (now == null) report.Add(now = new JObject { ["path"] = old["path"], ["result"] = Reloaded });
                else now["ids_changed"] = true;
                if (old["warning"] != null) now["warning"] = old["warning"];
            }

            StoreReport(report);
        }

        /// <summary>Takes the file as it is now for the version that the Editor has.</summary>
        internal static void Remember(Scene scene)
        {
            if (!string.IsNullOrEmpty(scene.path)) SetRemembered(scene.path, HashOf(scene.path) ?? Unreadable);
        }

        /// <summary>Remembers the loaded scenes that were opened before anybody listened.</summary>
        internal static void RememberNewScenes()
        {
            foreach (Scene scene in LoadedScenes().Where(scene => Remembered(scene.path).Length == 0)) Remember(scene);
        }

        internal static bool ChangedOnDisk(Scene scene)
        {
            string hash = HashOf(scene.path);
            return hash == null || hash != Remembered(scene.path);
        }

        /// <summary>What a refresh in Edit Mode does with a changed scene: <c>result</c>, and <c>reason</c> for a conflict.</summary>
        internal static JObject Decide(bool fileExists, bool unsaved, bool unsavedPrefab, bool internals, int openScenes)
        {
            string conflict = !fileExists ? "file_missing" : unsaved ? "unsaved_scene" : unsavedPrefab ? "unsaved_prefab" : null;
            // The public way to load a scene again closes all others.
            if (!internals && (conflict != null || openScenes != 1)) return new JObject { ["result"] = Refused };
            if (conflict != null) return new JObject { ["result"] = Conflict, ["reason"] = conflict };
            return new JObject { ["result"] = WillReload };
        }

        /// <summary>What a refresh would do now, one entry for each open scene whose file was changed.</summary>
        internal static JArray Report(bool isPlaying)
        {
            // Unity marks a scene as unsaved for a recorded change only at the next flush.
            if (!isPlaying) Undo.FlushUndoRecordObjects();
            var report = new JArray();
            foreach (Scene scene in LoadedScenes().Where(ChangedOnDisk))
            {
                // Without a hash the game has loaded the scene itself.
                if (isPlaying && Remembered(scene.path).Length == 0) continue;
                var entry = new JObject { ["path"] = scene.path };
                entry.Merge(isPlaying ? new JObject { ["result"] = NotLoaded } : DecideNow(scene));
                report.Add(entry);
            }

            return report;
        }

        /// <summary>Refreshes the asset database, loads the changed scenes that have nothing to lose, and stores what it did.</summary>
        /// <param name="isPlaying">True while Play Mode runs, starts or stops: then no scene is loaded.</param>
        /// <param name="beforeRefresh">Called directly before the refresh, and not at all if the refresh is refused.</param>
        internal static JArray Refresh(bool isPlaying, Action beforeRefresh = null)
        {
            JArray scenes = Report(isPlaying);
            if (IsRefused(scenes))
            {
                AddToReport(scenes);
                LogError("Nothing was refreshed: this Unity version offers no safe way to load a changed scene: "
                    + string.Join(", ", scenes.Select(entry => (string)entry["path"])));
                return scenes;
            }

            // Taken before the refresh, so that an edit that comes in from now on counts as a change next time.
            string[] hashes = scenes.Select(entry => HashOf((string)entry["path"]) ?? Unreadable).ToArray();
            try
            {
                beforeRefresh?.Invoke();
                AssetDatabase.Refresh();
                for (int i = 0; i < scenes.Count; i++)
                    if ((string)scenes[i]["result"] == WillReload) Reload((JObject)scenes[i], hashes[i]);
            }
            finally
            {
                foreach (JToken entry in scenes.Where(entry => (string)entry["result"] == WillReload)) entry["result"] = ReloadFailed;
                foreach (JToken entry in scenes.Where(entry => (string)entry["result"] == ReloadFailed && entry["reason"] != null))
                    LogReloadFailed((string)entry["path"], (string)entry["reason"]);
                AddToReport(scenes);
                if (HasInternalMethods && !EditorApplication.isPlaying) ClearMethod.Invoke(null, null);
            }

            return scenes;
        }

        internal static bool IsRefused(JArray scenes) => scenes.Any(entry => (string)entry["result"] == Refused);

        /// <summary>Adds the changed scenes to the answer of a refresh; without one the answer stays as it is.</summary>
        internal static JObject AddTo(JObject answer, JArray scenes)
        {
            if (scenes.Count == 0) return answer;
            answer["scenes"] = scenes;
            bool leftUnread = scenes.Any(entry => new[] { Conflict, NotLoaded, ReloadFailed }.Contains((string)entry["result"]));
            if (leftUnread && ((string)answer["status"] == "Refreshing" || (string)answer["status"] == "Success"))
                answer["status"] = "Partial";

            string[] words = scenes.Select(entry => (string)(entry["reason"] ?? entry["result"])).ToArray();
            IEnumerable<string> hints = Sentences.Where(row => words.Contains(row.Word)).Select(row => row.Sentence)
                .Concat(scenes.Where(entry => (string)entry["result"] == ReloadFailed).Select(entry => (string)entry["reason"]));
            if (answer["hint"] != null) hints = hints.Prepend((string)answer["hint"]);
            answer["hint"] = string.Join(" ", hints);
            return answer;
        }

        private static JObject DecideNow(Scene scene)
        {
            string hash = HashOf(scene.path);
            PrefabStage prefab = PrefabStageUtility.GetCurrentPrefabStage();
            JObject decision = Decide(hash != null && hash != EmptyFileHash, scene.isDirty, prefab != null && prefab.scene.isDirty,
                HasInternalMethods, SceneManager.sceneCount);
            string problem = (string)decision["result"] == WillReload ? ProblemIn(scene.path) : null;
            if (problem == null) return decision;
            // Without the internal methods nothing could stop Unity's dialog for a scene that is not loaded.
            if (!HasInternalMethods) return new JObject { ["result"] = Refused };
            return new JObject
            {
                ["result"] = ReloadFailed,
                ["reason"] = $"The Editor keeps its version, because {problem}. Repair the file, then refresh again. Saving the scene overwrites the file."
            };
        }

        // Unity loads a file that it cannot parse as an empty scene and says that it worked, so the next save would
        // destroy the file. Null if nothing is wrong.
        private static string ProblemIn(string path)
        {
            try
            {
                using (FileStream file = OpenFile(path))
                using (var reader = new StreamReader(file, Encoding.UTF8, false))
                {
                    // A binary scene starts with zeros too, but its header has the format version in bytes 8 to 11.
                    var head = new byte[64];
                    if (file.Read(head, 0, head.Length) > 0 && head[0] == 0)
                        return head.Any(value => value != 0) ? null : NulBytes;
                    file.Position = 0;
                    string line = reader.ReadLine();
                    if (line == null || !line.StartsWith("%YAML", StringComparison.Ordinal)) return "the file does not start with %YAML";
                    bool hasObjects = false;
                    for (; line != null; line = reader.ReadLine())
                    {
                        if (line.IndexOf('\0') >= 0) return NulBytes;
                        if (line.Length > 0 && "<=>".IndexOf(line[0]) >= 0
                            && ConflictMarkers.Any(marker => line.StartsWith(marker, StringComparison.Ordinal)))
                            return "the file has merge conflict markers";
                        hasObjects |= line.StartsWith("--- !u!", StringComparison.Ordinal);
                    }

                    return hasObjects ? null : "the file has no objects";
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return "the file cannot be read";
            }
        }

        // An error alone says nothing: scripts and missing prefabs log errors for a complete file too. Null if all is well.
        private static string CutWarning(string path, string firstError)
        {
            string cause = null;
            try
            {
                using (FileStream file = OpenFile(path))
                {
                    if (file.ReadByte() == 0) return null; // a binary scene
                    file.Seek(-1, SeekOrigin.End);
                    if (file.ReadByte() != '\n')
                        cause = "The file does not end with a line break, so it may have been cut while another program was still writing it.";
                }

                if (cause == null && firstError != null
                    && !File.ReadLines(FileUtil.GetPhysicalPath(path)).Last(line => line.StartsWith("--- !u!", StringComparison.Ordinal))
                        .StartsWith(SceneRootsEntry, StringComparison.Ordinal))
                    cause = "The end of the scene is missing in the file, or the file is from an older Unity version.";
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is InvalidOperationException)
            {
                cause = "The file changed again while it was loaded.";
            }

            if (cause == null) return null;
            if (firstError != null) cause += $" Unity logged while it loaded the file: \"{firstError}\"";
            return cause + " Do not save the scene while the file is still being written: wait, then refresh again. "
                + "If the file is complete, the scene can be saved.";
        }

        // The import before this ran code of the project, so everything is read and decided once more.
        private static void Reload(JObject entry, string hash)
        {
            string path = (string)entry["path"];
            Undo.FlushUndoRecordObjects();
            Scene scene = SceneManager.GetSceneByPath(path);
            if (!scene.IsValid() || !scene.isLoaded)
            {
                LogReloadFailed(path, "it is not open any more");
                return;
            }

            JObject decision = MCPServerMethods.IsInPlayMode() ? new JObject { ["result"] = NotLoaded } : DecideNow(scene);
            if ((string)decision["result"] == Refused)
            {
                LogReloadFailed(path, "it changed during the refresh");
                return;
            }

            entry.Merge(decision);
            if ((string)decision["result"] != WillReload) return;

            bool wasActive = SceneManager.GetActiveScene() == scene;
            string remembered = Remembered(path);
            string firstError = null;
            void NoteError(string message, string stackTrace, LogType type)
            {
                if (type != LogType.Log && type != LogType.Warning) firstError = firstError ?? message.Split('\n')[0];
            }

            Application.logMessageReceived += NoteError;
            bool loaded = LoadFromDisk(scene, path);
            Application.logMessageReceived -= NoteError;
            // The event sceneOpened has stored a newer hash.
            SetRemembered(path, loaded ? hash : remembered);
            if (!loaded) return;

            entry["result"] = Reloaded;
            string warning = CutWarning(path, firstError);
            if (warning != null) entry["warning"] = warning;
            scene = SceneManager.GetSceneByPath(path);
            if (wasActive && SceneManager.GetActiveScene() != scene) SceneManager.SetActiveScene(scene);
        }

        private static bool LoadFromDisk(Scene scene, string path)
        {
            try
            {
                bool loaded = HasInternalMethods
                    ? (bool)ReloadMethod.Invoke(null, new object[] { scene })
                    : EditorSceneManager.OpenScene(path, OpenSceneMode.Single).IsValid();
                if (!loaded) LogReloadFailed(path, "Unity refused to load it");
                return loaded;
            }
            catch (Exception e)
            {
                LogReloadFailed(path, ((e as TargetInvocationException)?.InnerException ?? e).ToString());
                return false;
            }
        }

        private static IEnumerable<Scene> LoadedScenes() =>
            Enumerable.Range(0, SceneManager.sceneCount).Select(SceneManager.GetSceneAt)
                .Where(scene => scene.isLoaded && !string.IsNullOrEmpty(scene.path)).ToArray();

        private static string Remembered(string path) => SessionState.GetString(HashKey + path, "");

        private static void SetRemembered(string path, string hash) => SessionState.SetString(HashKey + path, hash);

        private static FileStream OpenFile(string path) =>
            new FileStream(FileUtil.GetPhysicalPath(path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

        // Null if the file is missing or cannot be read.
        private static string HashOf(string path)
        {
            try
            {
                using (FileStream file = OpenFile(path))
                using (MD5 md5 = MD5.Create())
                    return BitConverter.ToString(md5.ComputeHash(file)).Replace("-", "");
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return null;
            }
        }

        private static void LogReloadFailed(string path, string why) => LogError($"The scene {path} was not loaded from disk: {why}");

        private static void LogError(string message) => NexusEditorLog.Error(NexusLogCategory.Api, "[MCP] " + message);
    }
}
