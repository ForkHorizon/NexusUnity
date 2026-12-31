// EditMode tests for the refresh when the file of an open scene was changed outside Unity.
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace UnityMCP.Editor.Tests
{
    public class SceneFileChangeTests
    {
        const string ScenePath = "Assets/NexusSceneProbe.unity";
        const string CopyPath = "Assets/NexusSceneProbeCopy.unity";
        const string TextPath = "Assets/NexusSceneProbe.txt";

        int[] _savedSession;
        string _savedReason;
        JArray _savedReport;
        Scene _activeBefore;

        static Scene Probe => SceneManager.GetSceneByPath(ScenePath);

        [SetUp]
        public void OpenProbeScene()
        {
            EditorReadiness.BeginTestOverride();
            _savedSession = EditorReadiness.CaptureSessionForTests();
            _savedReason = EditorReadiness.CaptureIdleReasonForTests();
            EditorReadiness.ResetForTests();
            _savedReport = OpenSceneFiles.LastReport;
            OpenSceneFiles.StoreReport(new JArray()); // a reload that nobody was told about would be in every new list
            MCPServerMethods.Init();

            _activeBefore = SceneManager.GetActiveScene();
            var probe = new GameObject("NexusProbeA");
            EditorSceneManager.SaveScene(_activeBefore, ScenePath, true);
            Object.DestroyImmediate(probe);
            EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Additive);
        }

        [TearDown]
        public void RemoveProbeScene()
        {
            SceneManager.SetActiveScene(_activeBefore);
            foreach (string path in new[] { ScenePath, CopyPath })
            {
                Scene scene = SceneManager.GetSceneByPath(path);
                if (scene.IsValid()) EditorSceneManager.CloseScene(scene, true);
                AssetDatabase.DeleteAsset(path);
            }

            AssetDatabase.DeleteAsset(TextPath);
            OpenSceneFiles.StoreReport(_savedReport);
            EditorReadiness.RestoreSessionForTests(_savedSession, _savedReason);
            EditorReadiness.EndTestOverride();
            EditorReadiness.PublishFromEditor();
        }

        [Test]
        public void ShellEdit_IsDetected()
        {
            Assert.IsFalse(OpenSceneFiles.ChangedOnDisk(Probe));
            CollectionAssert.IsEmpty(OpenSceneFiles.Report(false));

            ShellEdit();
            Assert.IsTrue(OpenSceneFiles.ChangedOnDisk(Probe));
            AssertOnlyEntry(OpenSceneFiles.Report(false), "will_reload");
        }

        [Test]
        public void OwnSave_IsNotAChange()
        {
            ShellEdit();
            EditorSceneManager.SaveScene(Probe);
            Assert.IsFalse(OpenSceneFiles.ChangedOnDisk(Probe));

            SceneManager.MoveGameObjectToScene(new GameObject("NexusProbeAdded"), Probe);
            EditorSceneManager.SaveScene(Probe);
            StringAssert.Contains("NexusProbeAdded", File.ReadAllText(ScenePath));
            Assert.IsFalse(OpenSceneFiles.ChangedOnDisk(Probe));
        }

        [Test]
        public void CopySave_KeepsTheChange()
        {
            ShellEdit();
            EditorSceneManager.SaveScene(Probe, CopyPath, true);
            Assert.IsTrue(OpenSceneFiles.ChangedOnDisk(Probe), "The file of the scene itself was not written.");
        }

        [Test]
        public void ReloadMethods_ExistInThisUnity()
        {
            Assert.IsTrue(OpenSceneFiles.HasInternalMethods,
                $"Unity {Application.unityVersion} has no ReloadScene or ClearOpenScenesChangedOnDisk: the fallback of B-098 is active.");
        }

        [Test]
        public void Refresh_LoadsACleanScene()
        {
            SceneManager.SetActiveScene(Probe);
            ShellEdit();
            int calls = 0;
            JArray scenes = OpenSceneFiles.Refresh(false, () => calls++);

            AssertOnlyEntry(scenes, "reloaded");
            Assert.AreEqual(1, calls);
            CollectionAssert.Contains(NamesIn(Probe), "NexusProbeB");
            CollectionAssert.DoesNotContain(NamesIn(Probe), "NexusProbeA");
            Assert.AreEqual(ScenePath, SceneManager.GetActiveScene().path);
            Assert.IsFalse(OpenSceneFiles.ChangedOnDisk(Probe));

            const string request = "{\"jsonrpc\":\"2.0\",\"method\":\"is_editor_idle\",\"params\":{},\"id\":1}";
            JObject answer = JObject.Parse(MCPServerMethods.ProcessJsonRpc(request));
            AssertSame(scenes, answer["result"]["scenes"]);
        }

        [Test]
        public void Refresh_KeepsAnUnsavedScene()
        {
            RenameInMemory("NexusUnsaved");
            ShellEdit();
            File.WriteAllText(TextPath, "probe");
            JArray scenes = OpenSceneFiles.Refresh(false);

            AssertOnlyEntry(scenes, "conflict", "unsaved_scene");
            CollectionAssert.Contains(NamesIn(Probe), "NexusUnsaved");
            Assert.IsTrue(Probe.isDirty);
            StringAssert.Contains("NexusProbeB", File.ReadAllText(ScenePath));
            Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<TextAsset>(TextPath), "Everything else is imported.");
            Assert.IsTrue(OpenSceneFiles.ChangedOnDisk(Probe));
        }

        [Test]
        public void Refresh_KeepsAChangeThatUndoHasOnlyRecorded()
        {
            Transform probe = Find("NexusProbeA").transform;
            Undo.RecordObject(probe, "Nexus probe");
            probe.localPosition = new Vector3(1, 2, 3);
            ShellEdit();

            AssertOnlyEntry(OpenSceneFiles.Refresh(false), "conflict", "unsaved_scene");
            Assert.AreEqual(new Vector3(1, 2, 3), Find("NexusProbeA").transform.localPosition);
        }

        [Test]
        public void Refresh_KeepsAChangeThatTakesBackASavedOne()
        {
            GameObject probe = Find("NexusProbeA");
            Undo.RecordObject(probe, "Nexus probe");
            probe.SetActive(false);
            EditorSceneManager.SaveScene(Probe);

            // Without a new undo group at the save, Unity sees no change here and the scene looks saved.
            Undo.RecordObject(probe, "Nexus probe");
            probe.SetActive(true);
            ShellEdit();
            AssertOnlyEntry(OpenSceneFiles.Refresh(false), "conflict", "unsaved_scene");
            Assert.IsTrue(Find("NexusProbeA").activeSelf);
        }

        [Test]
        public void Refresh_DecidesAgainBeforeTheReload()
        {
            ShellEdit();
            JArray scenes = OpenSceneFiles.Refresh(false, () => RenameInMemory("NexusChangedByImport"));
            AssertOnlyEntry(scenes, "conflict", "unsaved_scene");
            CollectionAssert.Contains(NamesIn(Probe), "NexusChangedByImport");
        }

        [Test]
        public void Refresh_LeavesTheOtherSceneAlone()
        {
            EditorSceneManager.SaveScene(Probe, CopyPath, true);
            Scene other = EditorSceneManager.OpenScene(CopyPath, OpenSceneMode.Additive);
            var unsaved = new GameObject("NexusUnsaved");
            SceneManager.MoveGameObjectToScene(unsaved, other);
            EditorSceneManager.MarkSceneDirty(other);
            ShellEdit();

            AssertOnlyEntry(OpenSceneFiles.Refresh(false), "reloaded");
            Assert.IsTrue(unsaved != null, "The object of the other scene is still the same one.");
            Assert.IsTrue(other.isDirty);
        }

        [Test]
        public void EditDuringTheRefresh_IsNotForgotten()
        {
            ShellEdit();
            OpenSceneFiles.Refresh(false, () => ShellEdit("NexusProbeB", "NexusProbeC"));
            Assert.IsTrue(OpenSceneFiles.ChangedOnDisk(Probe));

            OpenSceneFiles.Refresh(false);
            CollectionAssert.Contains(NamesIn(Probe), "NexusProbeC");
            Assert.IsFalse(OpenSceneFiles.ChangedOnDisk(Probe));
        }

        [Test]
        public void EmptyFile_IsNeverLoaded()
        {
            byte[] content = File.ReadAllBytes(ScenePath);
            File.WriteAllText(ScenePath, "");
            JArray scenes = OpenSceneFiles.Report(false);
            File.WriteAllBytes(ScenePath, content);
            AssertOnlyEntry(scenes, "conflict", "file_missing");
        }

        [Test]
        public void RefreshAnswer_IsPartialForAConflict()
        {
            byte[] content = File.ReadAllBytes(ScenePath);
            RenameInMemory("NexusUnsaved");
            ShellEdit();
            JObject answer = MCPServerMethods.RefreshAssets(false);
            Assert.AreEqual("Partial", answer["status"].ToString());
            Assert.IsTrue(answer["is_updating"].Value<bool>());
            AssertOnlyEntry((JArray)answer["scenes"], "conflict", "unsaved_scene");
            StringAssert.Contains("unity_wait", answer["hint"].ToString());
            StringAssert.Contains("scene_manager save", answer["hint"].ToString());

            File.WriteAllBytes(ScenePath, content);
            EditorReadiness.ResetForTests();
            answer = MCPServerMethods.RefreshAssets(false);
            Assert.AreEqual("Refreshing", answer["status"].ToString());
            Assert.IsNull(answer["scenes"]);
        }

        [Test]
        public void QueuedRefresh_LoadsTheSceneAndWaitsForItsOwnCompile()
        {
            ShellEdit();
            System.Func<bool> isCompiling = MCPServerMethods.IsCompilingNow;
            MCPServerMethods.IsCompilingNow = () => false; // a new project can still compile while the tests run
            try
            {
                EditorReadiness.ArmScriptWrite();
                MCPServerMethods.RunQueuedRefresh();
            }
            finally
            {
                MCPServerMethods.IsCompilingNow = isCompiling;
            }

            AssertOnlyEntry(OpenSceneFiles.LastReport, "reloaded");
            Assert.IsFalse(EditorReadiness.ScriptRefreshQueued, "The refresh has run.");
            Assert.IsFalse(EditorReadiness.Published.Ready, "Loading the scene must not open the latch.");
        }

        [Test]
        public void Decide_CoversEveryCase()
        {
            AssertDecision("will_reload", OpenSceneFiles.Decide(true, false, false, true, 1));
            AssertDecision("will_reload", OpenSceneFiles.Decide(true, false, false, true, 2));
            AssertDecision("conflict unsaved_scene", OpenSceneFiles.Decide(true, true, false, true, 1));
            AssertDecision("conflict unsaved_prefab", OpenSceneFiles.Decide(true, false, true, true, 1));
            AssertDecision("conflict unsaved_scene", OpenSceneFiles.Decide(true, true, true, true, 1));
            AssertDecision("conflict file_missing", OpenSceneFiles.Decide(false, false, false, true, 1));
            AssertDecision("conflict file_missing", OpenSceneFiles.Decide(false, true, false, true, 1));

            // Without the two internal methods only one clean scene can be loaded again.
            AssertDecision("will_reload", OpenSceneFiles.Decide(true, false, false, false, 1));
            AssertDecision("refused", OpenSceneFiles.Decide(true, false, false, false, 2));
            AssertDecision("refused", OpenSceneFiles.Decide(true, true, false, false, 1));
            AssertDecision("refused", OpenSceneFiles.Decide(true, false, true, false, 1));
            AssertDecision("refused", OpenSceneFiles.Decide(false, false, false, false, 1));
        }

        [Test]
        public void MissingHash_CountsAsChangedOnlyInEditMode()
        {
            SessionState.EraseString("Nexus.SceneFile." + ScenePath);
            Assert.IsTrue(OpenSceneFiles.ChangedOnDisk(Probe));
            AssertOnlyEntry(OpenSceneFiles.Report(false), "will_reload");
            CollectionAssert.IsEmpty(OpenSceneFiles.Report(true));

            OpenSceneFiles.RememberNewScenes();
            Assert.IsFalse(OpenSceneFiles.ChangedOnDisk(Probe));

            byte[] content = File.ReadAllBytes(ScenePath);
            File.Delete(ScenePath);
            OpenSceneFiles.Remember(Probe);
            File.WriteAllBytes(ScenePath, content);
            OpenSceneFiles.RememberNewScenes();
            Assert.IsTrue(OpenSceneFiles.ChangedOnDisk(Probe), "The word unreadable stays and equals no hash.");
        }

        [Test]
        public void Refresh_InPlayMode_ReloadsNothing()
        {
            ShellEdit();
            JArray scenes = OpenSceneFiles.Refresh(true);
            AssertOnlyEntry(scenes, "not_loaded");
            AssertSame(scenes, OpenSceneFiles.LastReport);
            CollectionAssert.Contains(NamesIn(Probe), "NexusProbeA");
            Assert.IsTrue(OpenSceneFiles.ChangedOnDisk(Probe));
        }

        [Test]
        public void ReloadReport_IsKeptUntilAnAnswerHasDeliveredIt()
        {
            ShellEdit();
            OpenSceneFiles.Refresh(false);
            CollectionAssert.IsEmpty(OpenSceneFiles.Refresh(false), "The second refresh finds nothing.");

            JArray scenes = EditorIdleScenes();
            AssertOnlyEntry(scenes, "reloaded");
            AssertSame(scenes, EditorIdleScenes());
            EditorIdleScenes(scenes);
            CollectionAssert.IsEmpty(EditorIdleScenes(), "Delivered once is enough.");
        }

        [Test]
        public void ReloadReport_SurvivesTheReloadBetweenTwoWrites()
        {
            ShellEdit();
            System.Func<bool> isCompiling = MCPServerMethods.IsCompilingNow;
            MCPServerMethods.IsCompilingNow = () => false; // a new project can still compile while the tests run
            try
            {
                EditorReadiness.ArmScriptWrite();
                MCPServerMethods.RunQueuedRefresh();
                EditorReadiness.NotifyCompilationStarted();
                EditorReadiness.NotifyCompilationFinished(true);
                EditorReadiness.NotifyBeforeReload();
                EditorReadiness.NotifyDomainLoadedForTests();
                EditorReadiness.ArmScriptWrite();
                MCPServerMethods.RunQueuedRefresh();
            }
            finally
            {
                MCPServerMethods.IsCompilingNow = isCompiling;
            }

            AssertOnlyEntry(EditorIdleScenes(), "reloaded");
        }

        [Test]
        public void ConflictAfterAReload_StillSaysThatTheIdsChanged()
        {
            ShellEdit();
            OpenSceneFiles.Refresh(false);
            JArray first = EditorIdleScenes();
            Find("NexusProbeB").name = "NexusUnsaved";
            EditorSceneManager.MarkSceneDirty(Probe);
            ShellEdit("NexusProbeB", "NexusProbeC");
            OpenSceneFiles.Refresh(false);

            EditorIdleScenes(first); // an answer with the older list must not clear the newer entry
            JArray scenes = EditorIdleScenes();
            AssertOnlyEntry(scenes, "conflict", "unsaved_scene");
            Assert.AreEqual(true, (bool?)scenes[0]["ids_changed"]);

            EditorSceneManager.SaveScene(Probe);
            OpenSceneFiles.Refresh(false);
            AssertOnlyEntry(EditorIdleScenes(), "reloaded");
        }

        [Test]
        public void SolvedConflict_IsNotReportedAgain()
        {
            RenameInMemory("NexusUnsaved");
            ShellEdit();
            AssertOnlyEntry(OpenSceneFiles.Refresh(false), "conflict", "unsaved_scene");
            OpenSceneFiles.Refresh(false);
            AssertOnlyEntry(EditorIdleScenes(), "conflict", "unsaved_scene");

            EditorSceneManager.SaveScene(Probe);
            OpenSceneFiles.Refresh(false);
            CollectionAssert.IsEmpty(EditorIdleScenes());
        }

        [TestCase("conflict", "merge conflict markers")]
        [TestCase("garbage", "%YAML")]
        [TestCase("newline", "%YAML")]
        [TestCase("header", "no objects")]
        [TestCase("nul", "NUL")]
        public void BrokenFile_KeepsTheOpenScene(string kind, string cause)
        {
            string good = File.ReadAllText(ScenePath).Replace("NexusProbeA", "NexusProbeB");
            GameObject kept = Find("NexusProbeA");
            File.WriteAllText(ScenePath, Broken(kind, good));
            JToken answer = MCPServerMethods.RefreshAssets(false);
            Assert.AreEqual("Partial", (string)answer["status"]);
            StringAssert.Contains(cause, (string)answer["hint"]);

            for (int round = 0; round < 2; round++) // the same broken file is reported again
            {
                LogAssert.Expect(LogType.Error, new Regex(ScenePath + " was not loaded from disk"));
                JArray scenes = OpenSceneFiles.Refresh(false);
                Assert.AreEqual("reload_failed", (string)scenes.Single()["result"]);
                StringAssert.Contains(cause, (string)scenes[0]["reason"]);
                StringAssert.Contains("refresh again", (string)scenes[0]["reason"]);
                Assert.IsTrue(kept != null, "The open scene must stay.");
                Assert.IsFalse(Probe.isDirty);
            }

            File.WriteAllText(ScenePath, good);
            AssertOnlyEntry(OpenSceneFiles.Refresh(false), "reloaded");
            CollectionAssert.Contains(NamesIn(Probe), "NexusProbeB");
        }

        static string Broken(string kind, string good)
        {
            int middle = good.IndexOf("--- !u!", good.Length / 2, System.StringComparison.Ordinal);
            switch (kind)
            {
                case "conflict": return good.Insert(middle, "<<<<<<< HEAD\n=======\n>>>>>>> other\n");
                case "garbage": return "not a scene\n";
                case "newline": return "\n";
                case "header": return good.Substring(0, good.IndexOf("--- !u!", System.StringComparison.Ordinal));
                default: return good.Insert(middle, "\0");
            }
        }

        [Test]
        public void UnusualButGoodFile_IsLoaded()
        {
            for (int i = 0; i < 2000; i++) SceneManager.MoveGameObjectToScene(new GameObject("NexusMany" + i), Probe);
            const string lines = "Nexus\n=======\n<<<<<<< a\n>>>>>>> b"; // Unity indents or escapes the lines of a text
            SceneManager.MoveGameObjectToScene(new GameObject(lines), Probe);
            EditorSceneManager.SaveScene(Probe);
            int roots = Probe.rootCount;
            const string name = "Nexus ======= <<<<<<< >>>>>>> B";
            string text = File.ReadAllText(ScenePath).Replace("NexusProbeA", name).Replace("\n", "\r\n");
            File.WriteAllText(ScenePath, text, new System.Text.UTF8Encoding(true));

            AssertOnlyEntry(OpenSceneFiles.Refresh(false), "reloaded");
            CollectionAssert.Contains(NamesIn(Probe), name);
            CollectionAssert.Contains(NamesIn(Probe), lines);
            Assert.AreEqual(roots, Probe.rootCount);
            Assert.IsNull(OpenSceneFiles.LastReport[0]["warning"]);
        }

        [Test]
        public void TruncatedFile_IsReportedWithAWarning()
        {
            LogAssert.ignoreFailingMessages = true;
            string good = File.ReadAllText(ScenePath);
            int transform = good.IndexOf("--- !u!4 ", good.IndexOf("NexusProbeA", System.StringComparison.Ordinal), System.StringComparison.Ordinal);
            File.WriteAllText(ScenePath, good.Substring(0, transform));
            AssertOnlyEntry(OpenSceneFiles.Refresh(false), "reloaded");
            OpenSceneFiles.Refresh(false);

            JArray scenes = EditorIdleScenes();
            AssertOnlyEntry(scenes, "reloaded");
            StringAssert.Contains("Do not save", (string)scenes[0]["warning"] ?? "");
            StringAssert.Contains("Problem detected while opening the Scene file", (string)scenes[0]["warning"]);

            File.WriteAllText(ScenePath, good);
            OpenSceneFiles.Refresh(false);
            scenes = EditorIdleScenes();
            AssertOnlyEntry(scenes, "reloaded");
            Assert.IsNull(scenes[0]["warning"], "The complete file is loaded now.");
        }

        [TestCase(true, true, null)]
        [TestCase(false, false, null)]
        [TestCase(false, true, "older Unity version")]
        public void CompleteFile_HasAWarningOnlyWithoutSceneRootsAndWithAnError(bool sceneRoots, bool error, string expected)
        {
            LogAssert.ignoreFailingMessages = true;
            const string prefabPath = "Assets/NexusSceneProbe.prefab";
            var source = new GameObject("NexusInstance");
            PrefabUtility.InstantiatePrefab(PrefabUtility.SaveAsPrefabAsset(source, prefabPath), Probe);
            Object.DestroyImmediate(source);
            EditorSceneManager.SaveScene(Probe);
            string text = File.ReadAllText(ScenePath).Replace("NexusProbeA", "NexusProbeB");
            // An instance of a prefab that does not exist: Unity logs errors, but the file is complete.
            if (error) text = text.Replace(AssetDatabase.AssetPathToGUID(prefabPath), GUID.Generate().ToString());
            if (!sceneRoots) text = text.Substring(0, text.IndexOf("--- !u!1660057539 ", System.StringComparison.Ordinal));
            File.WriteAllText(ScenePath, text);

            int errors = 0;
            Application.LogCallback count = (message, stack, type) => errors += type == LogType.Error ? 1 : 0;
            Application.logMessageReceived += count;
            JArray scenes = OpenSceneFiles.Refresh(false);
            Application.logMessageReceived -= count;
            AssetDatabase.DeleteAsset(prefabPath);

            Assert.AreEqual(error, errors > 0, "errors during the load");
            AssertOnlyEntry(scenes, "reloaded");
            CollectionAssert.Contains(NamesIn(Probe), "NexusProbeB");
            if (expected == null) Assert.IsNull(scenes[0]["warning"]);
            else AssertWarning(scenes, expected);
        }

        [TestCase(10)]
        [TestCase(100)]
        public void FileWithoutAFinalLineBreak_HasAWarning(int percent)
        {
            LogAssert.ignoreFailingMessages = true;
            string good = File.ReadAllText(ScenePath).Replace("NexusProbeA", "NexusProbeB");
            File.WriteAllText(ScenePath, good.Substring(0, good.Length * percent / 100).TrimEnd('\n'));

            JArray scenes = OpenSceneFiles.Refresh(false);
            AssertOnlyEntry(scenes, "reloaded");
            Assert.AreEqual(percent == 100, NamesIn(Probe).Contains("NexusProbeB"));
            AssertWarning(scenes, "does not end with a line break");
        }

        [Test]
        public void FileFilledWithZeros_KeepsTheOpenScene()
        {
            LogAssert.ignoreFailingMessages = true;
            File.WriteAllBytes(ScenePath, new byte[new FileInfo(ScenePath).Length]);

            JArray scenes = OpenSceneFiles.Refresh(false);
            Assert.AreEqual("reload_failed", (string)scenes.Single()["result"]);
            StringAssert.Contains("NUL", (string)scenes[0]["reason"]);
            CollectionAssert.Contains(NamesIn(Probe), "NexusProbeA");
        }

        [Test]
        public void BinaryFile_IsLoaded()
        {
            var source = new GameObject("NexusProbeB");
            UnityEditorInternal.InternalEditorUtility.SaveToSerializedFileAndForget(new Object[] { source, source.transform }, ScenePath, false);
            Object.DestroyImmediate(source);
            Assert.AreEqual(0, File.ReadAllBytes(ScenePath)[0]);

            AssertOnlyEntry(OpenSceneFiles.Refresh(false), "reloaded");
            CollectionAssert.AreEqual(new[] { "NexusProbeB" }, NamesIn(Probe));
        }

        static void AssertWarning(JArray scenes, string cause)
        {
            StringAssert.Contains(cause, (string)scenes[0]["warning"] ?? "");
            StringAssert.Contains("If the file is complete, the scene can be saved", (string)scenes[0]["warning"]);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void SetSiblingIndex_IsAnUnsavedChange(bool isRoot)
        {
            GameObject moved = Find("NexusProbeA");
            if (!isRoot)
            {
                moved = new GameObject("NexusFirst");
                moved.transform.SetParent(Find("NexusProbeA").transform);
                new GameObject("NexusSecond").transform.SetParent(Find("NexusProbeA").transform);
            }

            moved.transform.SetAsFirstSibling();
            EditorSceneManager.SaveScene(Probe);
            Assert.IsFalse(Probe.isDirty);

            var request = new JObject { ["jsonrpc"] = "2.0", ["method"] = "set_sibling_index", ["id"] = 1 };
            request["params"] = new JObject { ["instance_id"] = moved.GetRawId(), ["index"] = "last" };
            StringAssert.Contains("Success", MCPServerMethods.ProcessJsonRpc(request.ToString()));
            int last = (isRoot ? Probe.rootCount : moved.transform.parent.childCount) - 1;
            Assert.AreEqual(last, moved.transform.GetSiblingIndex());
            Assert.IsTrue(Probe.isDirty);

            ShellEdit();
            AssertOnlyEntry(OpenSceneFiles.Refresh(false), "conflict", "unsaved_scene");
            Assert.AreEqual(last, moved.transform.GetSiblingIndex());
        }

        static JArray EditorIdleScenes(JArray delivered = null)
        {
            var request = new JObject { ["jsonrpc"] = "2.0", ["method"] = "is_editor_idle", ["params"] = new JObject(), ["id"] = 1 };
            if (delivered != null) request["params"]["delivered_scenes"] = delivered;
            JObject answer = JObject.Parse(MCPServerMethods.ProcessJsonRpc(request.ToString()));
            Assert.IsNotNull(answer["result"], answer.ToString());
            return (JArray)answer["result"]["scenes"] ?? new JArray();
        }

        static void ShellEdit(string from = "NexusProbeA", string to = "NexusProbeB") =>
            File.WriteAllText(ScenePath, File.ReadAllText(ScenePath).Replace(from, to));

        static void RenameInMemory(string name)
        {
            Find("NexusProbeA").name = name;
            EditorSceneManager.MarkSceneDirty(Probe);
        }

        static GameObject Find(string name) => Probe.GetRootGameObjects().Single(root => root.name == name);

        static string[] NamesIn(Scene scene) => scene.GetRootGameObjects().Select(root => root.name).ToArray();

        static void AssertOnlyEntry(JArray scenes, string result, string reason = null)
        {
            Assert.AreEqual(1, scenes.Count, scenes.ToString());
            Assert.AreEqual(ScenePath, (string)scenes[0]["path"]);
            Assert.AreEqual(result, (string)scenes[0]["result"]);
            Assert.AreEqual(reason, (string)scenes[0]["reason"]);
        }

        static void AssertDecision(string expected, JObject decision) =>
            Assert.AreEqual(expected, $"{decision?["result"]} {decision?["reason"]}".Trim());

        static void AssertSame(JToken expected, JToken actual) =>
            Assert.IsTrue(JToken.DeepEquals(expected, actual), $"expected {expected}, got {actual}");
    }
}
