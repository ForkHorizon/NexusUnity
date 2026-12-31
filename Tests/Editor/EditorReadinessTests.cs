// EditMode tests for the Editor readiness predicate and its epochs.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;

namespace UnityMCP.Editor.Tests
{
    public class EditorReadinessTests
    {
        int[] _savedSession;
        string _savedReason;
        Func<bool> _savedIsCompiling;

        [SetUp]
        public void SetUp()
        {
            EditorReadiness.BeginTestOverride();
            _savedSession = EditorReadiness.CaptureSessionForTests();
            _savedReason = EditorReadiness.CaptureIdleReasonForTests();
            EditorReadiness.ResetForTests();
            _savedIsCompiling = MCPServerMethods.IsCompilingNow;
            MCPServerMethods.IsCompilingNow = () => false; // a new project can still compile while the tests run
        }

        [TearDown]
        public void TearDown()
        {
            MCPServerMethods.IsCompilingNow = _savedIsCompiling;
            EditorReadiness.RestoreSessionForTests(_savedSession, _savedReason);
            EditorReadiness.EndTestOverride();
            EditorReadiness.PublishFromEditor();
        }

        [Test]
        public void AlreadyReady_WhenNothingIsPending()
        {
            EditorReadiness.Snapshot snap = EditorReadiness.Published;
            Assert.IsTrue(snap.Ready);
            Assert.AreEqual(EditorReadiness.ReasonAlreadyReady, snap.Reason);
            Assert.IsFalse(snap.Reconnect);
            Assert.AreEqual("idle", EditorReadiness.BusyReason(snap));
            Assert.AreEqual(true, EditorReadiness.BuildEditorIdle(snap)["is_idle"].Value<bool>());
        }

        [Test]
        public void CompileEpoch_IncrementsWhenCompilationFinishes()
        {
            EditorReadiness.NotifyCompilationStarted();
            Assert.IsFalse(EditorReadiness.Published.Ready);
            Assert.AreEqual(EditorReadiness.ReasonCompiling, EditorReadiness.Published.Reason);
            Assert.AreEqual(0, EditorReadiness.Published.CompileEpoch);

            EditorReadiness.NotifyCompilationFinished(false);
            Assert.AreEqual(1, EditorReadiness.Published.CompileEpoch);
            Assert.IsTrue(EditorReadiness.Published.Ready);
            Assert.AreEqual("idle", EditorReadiness.BusyReason(EditorReadiness.Published));
        }

        [Test]
        public void ReloadEpoch_IncrementsOnceWhenArmedReloadIsConsumed()
        {
            EditorReadiness.NotifyBeforeReload();
            Assert.IsFalse(EditorReadiness.Published.Ready);
            Assert.AreEqual(EditorReadiness.ReasonDomainReload, EditorReadiness.Published.Reason);
            Assert.IsTrue(EditorReadiness.Published.Reconnect);
            Assert.AreEqual(0, EditorReadiness.Published.ReloadEpoch);

            EditorReadiness.NotifyDomainLoadedForTests();
            Assert.AreEqual(1, EditorReadiness.Published.ReloadEpoch);
            Assert.IsFalse(EditorReadiness.Published.Reconnect);

            EditorReadiness.NotifyDomainLoadedForTests();
            Assert.AreEqual(1, EditorReadiness.Published.ReloadEpoch);
        }

        [Test]
        public void Epochs_PersistAcrossSimulatedDomainReset()
        {
            EditorReadiness.NotifyCompilationFinished(false);
            EditorReadiness.NotifyBeforeReload();
            EditorReadiness.NotifyDomainLoadedForTests();
            int compile = EditorReadiness.Published.CompileEpoch;
            int reload = EditorReadiness.Published.ReloadEpoch;

            EditorReadiness.ForgetPublishedForTests();
            Assert.AreEqual(0, EditorReadiness.Published.CompileEpoch);
            Assert.AreEqual(0, EditorReadiness.Published.ReloadEpoch);

            EditorReadiness.RebuildFromSessionForTests();
            Assert.AreEqual(compile, EditorReadiness.Published.CompileEpoch);
            Assert.AreEqual(reload, EditorReadiness.Published.ReloadEpoch);
        }

        [Test]
        public void ScriptWrite_IsNotReadyBeforeCompileStarts()
        {
            EditorReadiness.ArmScriptWrite();
            for (int i = 0; i < 10; i++) EditorReadiness.DriveTickForTests(false, false, false);

            EditorReadiness.Snapshot snap = EditorReadiness.Published;
            Assert.IsFalse(snap.Ready);
            Assert.AreEqual(EditorReadiness.ReasonScriptWrite, snap.Reason);
            JObject wait = EditorReadiness.BuildWaitPayload(snap, 0.099, false);
            Assert.AreEqual("Timeout", wait["status"].ToString());
            Assert.IsFalse(wait["ready"].Value<bool>());
            Assert.AreEqual("importing", EditorReadiness.BusyReason(snap));
            Assert.AreEqual(false, EditorReadiness.BuildEditorIdle(snap)["is_idle"].Value<bool>());
        }

        [Test]
        public void PendingRefresh_IsNotReadyUntilRefreshSettles()
        {
            EditorReadiness.ArmPendingRefreshForTests();
            Assert.AreEqual(EditorReadiness.ReasonPendingRefresh, EditorReadiness.Published.Reason);

            EditorReadiness.NotifyRefreshInvoked();
            EditorReadiness.DriveTickForTests(false, true, false);
            Assert.AreEqual(EditorReadiness.ReasonImporting, EditorReadiness.Published.Reason);
            Assert.IsFalse(EditorReadiness.Published.Ready, "Importing is not ready.");

            EditorReadiness.DriveTickForTests(false, false, false);
            Assert.IsFalse(EditorReadiness.Published.Ready, "One quiet tick does not settle a pending refresh.");
            EditorReadiness.DriveTickForTests(false, false, false);
            Assert.IsTrue(EditorReadiness.Published.Ready);
            Assert.AreEqual(EditorReadiness.ReasonAlreadyReady, EditorReadiness.Published.Reason);
        }

        [Test]
        public void PlayTransition_IsNotReady()
        {
            EditorReadiness.DriveTickForTests(false, false, true);
            Assert.IsFalse(EditorReadiness.Published.Ready);
            Assert.AreEqual(EditorReadiness.ReasonPlayTransition, EditorReadiness.Published.Reason);
            Assert.AreEqual("play_mode_transition", EditorReadiness.BusyReason(EditorReadiness.Published));
        }

        [Test]
        public void ScriptWrite_NoOpRefresh_BecomesAlreadyReadyWithoutEpochAdvance()
        {
            EditorReadiness.ArmScriptWrite();
            EditorReadiness.NotifyRefreshInvoked();
            EditorReadiness.DriveTickForTests(false, false, false);
            EditorReadiness.DriveTickForTests(false, false, false);

            EditorReadiness.Snapshot snap = EditorReadiness.Published;
            Assert.IsTrue(snap.Ready);
            Assert.AreEqual(EditorReadiness.ReasonAlreadyReady, snap.Reason);
            Assert.AreEqual(0, snap.CompileEpoch);
            Assert.AreEqual(0, snap.ReloadEpoch);
            Assert.AreEqual("Ready", EditorReadiness.BuildWaitPayload(snap, 0.04, false)["status"].ToString());
        }

        [Test]
        public void ScriptWrite_FailedCompile_SettlesWithoutReload()
        {
            EditorReadiness.ArmScriptWrite();
            EditorReadiness.NotifyRefreshInvoked();
            EditorReadiness.NotifyCompilationStarted();
            EditorReadiness.NotifyCompilationFinished(false);
            Assert.IsFalse(EditorReadiness.Published.Ready, "A failed compile must not report ready on the finished callback.");

            EditorReadiness.DriveTickForTests(false, false, false);
            Assert.IsFalse(EditorReadiness.Published.Ready);
            EditorReadiness.DriveTickForTests(false, false, false);

            Assert.IsTrue(EditorReadiness.Published.Ready);
            Assert.AreEqual(EditorReadiness.ReasonReady, EditorReadiness.Published.Reason);
            Assert.AreEqual(1, EditorReadiness.Published.CompileEpoch);
            Assert.AreEqual(0, EditorReadiness.Published.ReloadEpoch);
        }

        [Test]
        public void ScriptWrite_SuccessfulCompile_StaysBlockedUntilReload()
        {
            EditorReadiness.ArmScriptWrite();
            EditorReadiness.NotifyRefreshInvoked();
            EditorReadiness.NotifyCompilationStarted();
            EditorReadiness.NotifyCompilationFinished(true);
            for (int i = 0; i < 10; i++) EditorReadiness.DriveTickForTests(false, false, false);

            Assert.IsFalse(EditorReadiness.Published.Ready);
            Assert.AreEqual(EditorReadiness.ReasonScriptWrite, EditorReadiness.Published.Reason);
            Assert.AreEqual(1, EditorReadiness.Published.CompileEpoch);
            Assert.AreEqual(0, EditorReadiness.Published.ReloadEpoch);

            EditorReadiness.NotifyBeforeReload();
            EditorReadiness.NotifyDomainLoadedForTests();
            Assert.IsTrue(EditorReadiness.Published.Ready);
            Assert.AreEqual(1, EditorReadiness.Published.ReloadEpoch);
            Assert.AreEqual(EditorReadiness.ReasonReady, EditorReadiness.Published.Reason);
        }

        [Test]
        public void ScriptWrite_ReloadWithoutCompile_DoesNotReportReady()
        {
            EditorReadiness.ArmScriptWrite();
            EditorReadiness.NotifyBeforeReload();
            EditorReadiness.NotifyDomainLoadedForTests();
            EditorReadiness.DriveTickForTests(false, false, false);

            Assert.IsFalse(EditorReadiness.Published.Ready);
            Assert.AreEqual(1, EditorReadiness.Published.ReloadEpoch);
            Assert.IsTrue(EditorReadiness.ScriptRefreshQueued);
        }

        [Test]
        public void ScriptWrite_ReportsReadyOnlyAfterCompileAndReload()
        {
            EditorReadiness.ArmScriptWrite();
            EditorReadiness.NotifyRefreshInvoked();
            EditorReadiness.NotifyCompilationStarted();
            EditorReadiness.NotifyCompilationFinished(true);
            EditorReadiness.NotifyBeforeReload();
            Assert.AreEqual("Reloading", EditorReadiness.BuildWaitPayload(EditorReadiness.Published, 0.2, false)["status"].ToString());

            EditorReadiness.NotifyDomainLoadedForTests();
            EditorReadiness.DriveTickForTests(false, false, false);

            EditorReadiness.Snapshot snap = EditorReadiness.Published;
            Assert.IsTrue(snap.Ready);
            Assert.AreEqual(EditorReadiness.ReasonReady, snap.Reason);
            Assert.AreEqual(1, snap.CompileEpoch);
            Assert.AreEqual(1, snap.ReloadEpoch);
            Assert.AreEqual(true, EditorReadiness.BuildEditorIdle(snap)["ready"].Value<bool>());
            Assert.AreEqual("idle", EditorReadiness.BusyReason(snap));
        }

        [Test]
        public void ScriptWrite_OverlappingArm_DoesNotTreatOldCompileAsNoOp()
        {
            EditorReadiness.ArmScriptWrite();
            EditorReadiness.NotifyRefreshInvoked();
            EditorReadiness.NotifyCompilationStarted();

            EditorReadiness.ArmScriptWrite();
            EditorReadiness.NotifyRefreshInvoked();
            EditorReadiness.NotifyCompilationFinished(true);
            for (int i = 0; i < 5; i++) EditorReadiness.DriveTickForTests(false, false, false);
            Assert.IsFalse(EditorReadiness.Published.Ready, "A compile that started before the latest write must not settle it.");

            EditorReadiness.NotifyBeforeReload();
            EditorReadiness.NotifyDomainLoadedForTests();
            Assert.IsFalse(EditorReadiness.Published.Ready);
            Assert.IsTrue(EditorReadiness.ScriptRefreshQueued);

            EditorReadiness.NotifyRefreshInvoked();
            EditorReadiness.NotifyCompilationStarted();
            EditorReadiness.NotifyCompilationFinished(true);
            EditorReadiness.NotifyBeforeReload();
            EditorReadiness.NotifyDomainLoadedForTests();

            Assert.IsTrue(EditorReadiness.Published.Ready);
            Assert.AreEqual(EditorReadiness.ReasonReady, EditorReadiness.Published.Reason);
            Assert.AreEqual(2, EditorReadiness.Published.CompileEpoch);
            Assert.AreEqual(2, EditorReadiness.Published.ReloadEpoch);
        }

        [Test]
        public void ScriptWrite_FailedCompile_ProbeSettlesOnTheFollowingTick()
        {
            EditorReadiness.ArmScriptWrite();
            EditorReadiness.NotifyRefreshInvoked();
            EditorReadiness.NotifyCompilationStarted();
            EditorReadiness.NotifyCompilationFinished(true);
            Assert.IsFalse(EditorReadiness.Published.Ready);

            EditorReadiness.ApplyFailureProbeForTests(true);
            EditorReadiness.DriveTickForTests(false, false, false);
            Assert.IsFalse(EditorReadiness.Published.Ready);
            EditorReadiness.DriveTickForTests(false, false, false);

            Assert.IsTrue(EditorReadiness.Published.Ready);
            Assert.AreEqual(EditorReadiness.ReasonReady, EditorReadiness.Published.Reason);
            Assert.AreEqual(1, EditorReadiness.Published.CompileEpoch);
            Assert.AreEqual(0, EditorReadiness.Published.ReloadEpoch);
        }

        [Test]
        public void ScriptWrite_SuccessFlag_DoesNotSettleWithoutReload()
        {
            EditorReadiness.ArmScriptWrite();
            EditorReadiness.NotifyRefreshInvoked();
            EditorReadiness.NotifyCompilationStarted();
            EditorReadiness.NotifyCompilationFinished(true);
            EditorReadiness.ApplyFailureProbeForTests(false);
            for (int i = 0; i < 4; i++) EditorReadiness.DriveTickForTests(false, false, false);

            Assert.IsFalse(EditorReadiness.Published.Ready);
            Assert.AreEqual(1, EditorReadiness.Published.CompileEpoch);
            Assert.AreEqual(0, EditorReadiness.Published.ReloadEpoch);
        }

        [Test]
        public void ScriptWrite_PlayTransition_DoesNotCountAsQuiet()
        {
            EditorReadiness.ArmScriptWrite();
            EditorReadiness.NotifyRefreshInvoked();
            for (int i = 0; i < 5; i++) EditorReadiness.DriveTickForTests(false, false, true);
            Assert.IsFalse(EditorReadiness.Published.Ready);

            EditorReadiness.DriveTickForTests(false, false, false);
            Assert.IsFalse(EditorReadiness.Published.Ready, "Play-mode frames must not count toward the no-op settle.");
            Assert.AreEqual(EditorReadiness.ReasonScriptWrite, EditorReadiness.Published.Reason);
        }

        [Test]
        public void StatusAndWait_ShareTheSameReadyFlag()
        {
            EditorReadiness.ArmScriptWrite();
            EditorReadiness.Snapshot snap = EditorReadiness.Published;
            JObject idle = EditorReadiness.BuildEditorIdle(snap);
            JObject wait = EditorReadiness.BuildWaitPayload(snap, 1, false);
            Assert.AreEqual(idle["ready"].Value<bool>(), snap.Ready);
            Assert.AreEqual(wait["ready"].Value<bool>(), snap.Ready);
            Assert.AreEqual(idle["reason"].ToString(), snap.Reason);
            Assert.AreEqual(wait["reason"].ToString(), snap.Reason);
            Assert.AreEqual(idle["epoch"]["compile"].Value<int>(), wait["epoch"]["compile"].Value<int>());
            Assert.AreEqual(idle["epoch"]["reload"].Value<int>(), wait["epoch"]["reload"].Value<int>());
        }

        [Test]
        public void QueuedRefresh_RunsOnUpdateNotDelayCall()
        {
            int calls = 0;
            RunLastUpdateEntry(() => calls++, entry => entry.DynamicInvoke(), () => calls);
            Assert.AreEqual(1, calls);

            RunLastUpdateEntry(() => throw new InvalidOperationException("probe"),
                entry => Assert.Throws<TargetInvocationException>(() => entry.DynamicInvoke()), () => 0);

            // A test cannot run the static constructor again, so the two callers are checked in the source.
            string source = File.ReadAllText(Path.Combine(TestPaths.PackageRoot, "Editor/MCPServerMethods.Hierarchy.cs"));
            string[] parts = source.Split(new[] { "RunOnNextUpdate(TriggerSafeAssetRefresh)" }, StringSplitOptions.None);
            Assert.AreEqual(2, parts.Length - 1, "After a reload and after a refresh, a queued refresh runs on update.");
            StringAssert.DoesNotContain("delayCall +=", source);
        }

        // Queues the action, checks where it was registered, and runs its entry before any other handler can be added.
        static void RunLastUpdateEntry(Action action, Action<Delegate> run, Func<int> callsSoFar)
        {
            int updates = Entries(EditorApplication.update).Length;
            int delayed = Entries(EditorApplication.delayCall).Length;
            MCPServerMethods.RunOnNextUpdate(action);

            Delegate[] entries = Entries(EditorApplication.update);
            Assert.AreEqual(updates + 1, entries.Length);
            Assert.AreEqual(delayed, Entries(EditorApplication.delayCall).Length);
            Assert.AreEqual(0, callsSoFar(), "The action must wait for the tick.");

            run(entries[entries.Length - 1]);
            Assert.AreEqual(updates, Entries(EditorApplication.update).Length, "The handler must remove itself.");
        }

        static Delegate[] Entries(Delegate list) => list?.GetInvocationList() ?? Array.Empty<Delegate>();

        const string ProbePath = "Assets/NexusRefreshProbe.txt";

        [Test]
        public void Refresh_IsNotReadyBeforeRefreshRuns()
        {
            JObject answer = MCPServerMethods.RefreshAssets(false);
            Assert.AreEqual("Refreshing", answer["status"].ToString());
            Assert.IsTrue(answer["is_updating"].Value<bool>());
            Assert.IsNotEmpty(answer["hint"].ToString());
            Assert.IsNull(answer["compiler_errors"], "Nothing is compiled yet, so the answer must not look like \"no errors\".");

            for (int i = 0; i < 10; i++) EditorReadiness.DriveTickForTests(false, false, false);
            Assert.IsFalse(EditorReadiness.Published.Ready);
            Assert.AreEqual(EditorReadiness.ReasonScriptWrite, EditorReadiness.Published.Reason);
            Assert.AreEqual("Refreshing", MCPServerMethods.RefreshAssets(false)["status"].ToString());

            Entries(EditorApplication.update).Last().DynamicInvoke();
            Assert.IsFalse(EditorReadiness.ScriptRefreshQueued, "The refresh has run.");
            Assert.IsFalse(EditorReadiness.Published.Ready);

            EditorReadiness.DriveTickForTests(false, false, false);
            EditorReadiness.DriveTickForTests(false, false, false);
            Assert.IsTrue(EditorReadiness.Published.Ready);
            Assert.AreEqual(EditorReadiness.ReasonAlreadyReady, EditorReadiness.Published.Reason);
        }

        [Test]
        public void Refresh_DoesNotReimportUnchangedAssets()
        {
            try
            {
                ImportProbeFile();
                EditorReadiness.ArmScriptWrite();
                MCPServerMethods.RunQueuedRefresh();
                CollectionAssert.DoesNotContain(RefreshImportLog.Imported, ProbePath);

                File.AppendAllText(ProbePath, " changed");
                EditorReadiness.ArmScriptWrite();
                MCPServerMethods.RunQueuedRefresh();
                CollectionAssert.Contains(RefreshImportLog.Imported, ProbePath);
            }
            finally
            {
                AssetDatabase.DeleteAsset(ProbePath);
            }

            AssertNoEditorSourceContains("AssetDatabase.Refresh(ImportAssetOptions");
        }

        [Test]
        public void TwoQueuedRefreshes_RunOnce()
        {
            try
            {
                ImportProbeFile();
                int before = Entries(EditorApplication.update).Length;
                MCPServerMethods.TriggerSafeAssetRefresh();
                MCPServerMethods.TriggerSafeAssetRefresh();
                Delegate[] entries = Entries(EditorApplication.update);
                // Every other entry belongs to somebody else, so stop here if the count is wrong.
                Assert.AreEqual(before + 2, entries.Length);

                File.AppendAllText(ProbePath, " first");
                entries[before].DynamicInvoke();
                CollectionAssert.Contains(RefreshImportLog.Imported, ProbePath);

                RefreshImportLog.Imported.Clear();
                File.AppendAllText(ProbePath, " and second");
                entries[before + 1].DynamicInvoke();
                CollectionAssert.DoesNotContain(RefreshImportLog.Imported, ProbePath);
                Assert.IsFalse(EditorReadiness.ScriptRefreshQueued);
            }
            finally
            {
                AssetDatabase.DeleteAsset(ProbePath);
            }
        }

        [Test]
        public void Refresh_WhileCompiling_SaysWhatToDo()
        {
            EditorReadiness.ArmScriptWrite();
            EditorReadiness.NotifyRefreshInvoked();
            EditorReadiness.NotifyCompilationStarted();

            JObject answer = MCPServerMethods.RefreshAssets(false);
            Assert.IsNotEmpty(answer["hint"]?.ToString() ?? "");
            Assert.AreNotEqual("Success", answer["status"].ToString());
        }

        [Test]
        public void AttachScript_RefreshesLikeAScriptWrite()
        {
            string source = EditorSources().Select(File.ReadAllText).Single(text => text.Contains("JToken AttachScript("));
            StringAssert.Contains("TriggerSafeAssetRefresh()", source);
            StringAssert.DoesNotContain("AssetDatabase.Refresh()", source);
        }

        [Test]
        public void NothingInThePackage_RaisesUnity()
        {
            foreach (string name in new[] { "ScheduleActivation", "ActivateEditor", "CacheApplicationPath", "osascript" })
                AssertNoEditorSourceContains(name);
        }

        [Test]
        public void SecondWrite_QueuedDuringACompile_SurvivesItsReload()
        {
            SecondWriteBeforeTheCompileIsReported();
            EditorReadiness.NotifyBeforeReload();
            MCPServerMethods.KeepQueuedRefreshOverReload();
            EditorReadiness.NotifyDomainLoadedForTests();

            Assert.IsFalse(EditorReadiness.Published.Ready, "The second file is not imported yet.");
            Assert.IsTrue(EditorReadiness.ScriptRefreshQueued, "The static constructor must find the refresh.");

            // A test cannot fire Unity's reload event, so the subscription is checked in the source.
            string source = File.ReadAllText(Path.Combine(TestPaths.PackageRoot, "Editor/MCPServerMethods.Hierarchy.cs"));
            StringAssert.Contains("beforeAssemblyReload += KeepQueuedRefreshOverReload", source);
        }

        [Test]
        public void SecondWrite_RefreshedBeforeTheReload_WaitsForItsOwnCompile()
        {
            SecondWriteBeforeTheCompileIsReported();
            MCPServerMethods.RunQueuedRefresh();
            EditorReadiness.NotifyBeforeReload();
            MCPServerMethods.KeepQueuedRefreshOverReload();
            EditorReadiness.NotifyDomainLoadedForTests();

            Assert.IsFalse(EditorReadiness.Published.Ready, "The reload belongs to the compile of the first write.");
        }

        // The first write is refreshed, the second is queued, and only then Unity reports the compile of the first.
        static void SecondWriteBeforeTheCompileIsReported()
        {
            EditorReadiness.ArmScriptWrite();
            EditorReadiness.NotifyRefreshInvoked();
            MCPServerMethods.TriggerSafeAssetRefresh();
            EditorReadiness.NotifyCompilationStarted();
            // The handler of the second write waits for that compile and stays queued.
            MCPServerMethods.IsCompilingNow = () => true;
            MCPServerMethods.RunQueuedRefresh();
            Assert.IsTrue(EditorReadiness.ScriptRefreshQueued);
            MCPServerMethods.IsCompilingNow = () => false;
            EditorReadiness.NotifyCompilationFinished(true);
        }

        static void ImportProbeFile()
        {
            File.WriteAllText(ProbePath, "probe");
            AssetDatabase.ImportAsset(ProbePath);
            RefreshImportLog.Imported.Clear();
        }

        static string[] EditorSources() =>
            Directory.GetFiles(Path.Combine(TestPaths.PackageRoot, "Editor"), "*.cs", SearchOption.AllDirectories);

        static void AssertNoEditorSourceContains(string text)
        {
            string[] found = EditorSources().Where(path => File.ReadAllText(path).Contains(text)).ToArray();
            CollectionAssert.IsEmpty(found, text);
        }

        [Test]
        public void FailedState_SurvivesClearLogs()
        {
            MCPServerMethods.Init();
            EditorReadiness.NotifyCompilationStarted();
            EditorReadiness.NotifyCompilationFinished(true);
            EditorReadiness.ApplyFailureProbeForTests(true);
            EditorReadiness.DriveTickForTests(false, false, false);
            EditorReadiness.DriveTickForTests(false, false, false);
            Rpc("clear_logs");

            JToken wait = EditorReadiness.BuildWaitPayload(EditorReadiness.Published, 0, false);
            Assert.AreEqual("Ready", wait["status"].ToString());
            foreach (JToken state in new[] { Rpc("is_editor_idle"), Rpc("get_server_status")["readiness"], wait })
            {
                Assert.AreEqual(true, (bool?)state["ready"], "Unity takes the next call.");
                Assert.AreEqual(true, (bool?)state["compile_failed"], state.ToString());
            }

            EditorReadiness.ApplyFailureProbeForTests(false);
            Assert.AreEqual(false, (bool?)Rpc("is_editor_idle")["compile_failed"]);
        }

        [Test]
        public void Refresh_NamesBrokenCode()
        {
            const string sentence = "The code did not compile before this refresh; Unity runs the OLD code until it does.";
            EditorReadiness.ApplyFailureProbeForTests(true);
            JObject answer = MCPServerMethods.RefreshAssets(false);
            Assert.AreEqual("Refreshing", answer["status"].ToString());
            Assert.AreEqual(true, (bool?)answer["compile_failed"]);
            StringAssert.EndsWith(" " + sentence, answer["hint"].ToString());

            EditorReadiness.ResetForTests();
            answer = MCPServerMethods.RefreshAssets(false);
            Assert.IsNull(answer["compile_failed"]);
            StringAssert.DoesNotContain(sentence, answer["hint"].ToString());
        }

        static JToken Rpc(string method) =>
            JObject.Parse(MCPServerMethods.ProcessJsonRpc("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"" + method + "\"}"))["result"];
    }

    /// <summary>Notes the path of each imported asset, so that a test can see what a refresh did.</summary>
    internal class RefreshImportLog : AssetPostprocessor
    {
        internal static readonly List<string> Imported = new List<string>();

        static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom) =>
            Imported.AddRange(imported);
    }
}
