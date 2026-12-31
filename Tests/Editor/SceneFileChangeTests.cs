// EditMode tests for the refresh when the file of an open scene was changed outside Unity.
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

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
