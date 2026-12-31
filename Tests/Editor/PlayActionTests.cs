// Tests what Nexus does to the Editor around Play Mode.
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace UnityMCP.Editor.Tests
{
    public class PlayActionTests
    {
        private bool _originalRunInBackground;
        private int _originalRemembered;
        private bool _originalOverridden;

        private static int Remembered => SessionState.GetInt(MCPServer.ProjectRunInBackgroundKey, -1);
        private static bool Overridden => SessionState.GetBool(MCPServer.RunInBackgroundOverriddenKey, false);

        [SetUp]
        public void SaveRunInBackground()
        {
            _originalRunInBackground = Application.runInBackground;
            _originalRemembered = Remembered;
            _originalOverridden = Overridden;
            SessionState.EraseInt(MCPServer.ProjectRunInBackgroundKey);
            SessionState.EraseBool(MCPServer.RunInBackgroundOverriddenKey);
        }

        [TearDown]
        public void RestoreRunInBackground()
        {
            Application.runInBackground = _originalRunInBackground;
            if (_originalRemembered == -1) SessionState.EraseInt(MCPServer.ProjectRunInBackgroundKey);
            else SessionState.SetInt(MCPServer.ProjectRunInBackgroundKey, _originalRemembered);
            if (_originalOverridden) SessionState.SetBool(MCPServer.RunInBackgroundOverriddenKey, true);
            else SessionState.EraseBool(MCPServer.RunInBackgroundOverriddenKey);
        }

        private static void Change(PlayModeStateChange change) =>
            MCPServer.HandleRunInBackgroundPlayModeChange(change);

        private static void StartPlay()
        {
            Change(PlayModeStateChange.ExitingEditMode);
            Change(PlayModeStateChange.EnteredPlayMode);
        }

        [Test]
        public void RunInBackground_OverrideRestoresProjectValue()
        {
            foreach (bool projectValue in new[] { false, true })
            {
                Application.runInBackground = projectValue;

                StartPlay();
                Assert.IsTrue(Application.runInBackground, $"on during Play, project value {projectValue}");

                Change(PlayModeStateChange.ExitingPlayMode);
                Assert.IsTrue(Application.runInBackground, $"still on while Play stops, project value {projectValue}");

                Change(PlayModeStateChange.EnteredEditMode);
                Assert.AreEqual(projectValue, Application.runInBackground, "Application.runInBackground after Play");
                Assert.AreEqual(projectValue, PlayerSettings.runInBackground, "PlayerSettings.runInBackground after Play");
                Assert.AreEqual(-1, Remembered, "nothing stays remembered");
                Assert.IsFalse(Overridden, "the mark is deleted");
            }
        }

        [Test]
        public void RunInBackground_ReloadDuringPlay_KeepsTheRememberedValue()
        {
            Application.runInBackground = false;
            StartPlay();

            // A script reload during Play and Start() both switch the setting on again.
            MCPServer.OverrideRunInBackgroundForPlay();
            MCPServer.OverrideRunInBackgroundForPlay();
            Assert.IsTrue(Application.runInBackground);

            Change(PlayModeStateChange.EnteredEditMode);
            Assert.IsFalse(Application.runInBackground, "the value from before Play comes back, not the overridden one");
        }

        [Test]
        public void RunInBackground_ChangedByTheGame_ProjectValueComesBack()
        {
            Application.runInBackground = true;
            Change(PlayModeStateChange.ExitingEditMode);

            Application.runInBackground = false; // the game's Awake
            Change(PlayModeStateChange.EnteredPlayMode);
            Assert.IsTrue(Application.runInBackground, "on during Play");

            Application.runInBackground = false; // the game again, later in Play
            Change(PlayModeStateChange.EnteredEditMode);
            Assert.IsTrue(Application.runInBackground, "the project value, not the game's value");
        }

        [Test]
        public void Init_InEditMode_LeavesRunInBackgroundAlone()
        {
            foreach (bool projectValue in new[] { false, true })
            {
                Application.runInBackground = projectValue;

                // What Init() does to the setting. The whole Init() is not called here: with a
                // running server it would queue a server start that lands in a later test.
                MCPServer.SyncRunInBackgroundAfterLoad();

                Assert.AreEqual(projectValue, Application.runInBackground, "Application.runInBackground after a script load");
                Assert.AreEqual(projectValue, PlayerSettings.runInBackground, "PlayerSettings.runInBackground after a script load");
            }

            string serverSource = File.ReadAllText(Path.Combine(TestPaths.PackageRoot, "Editor", "MCPServer.cs"));
            StringAssert.DoesNotContain("Application.runInBackground", serverSource, "Init() must not set the setting itself");
            StringAssert.Contains("SyncRunInBackgroundAfterLoad();", serverSource, "Init() calls the function tested above");
        }

        [Test]
        public void RunInBackground_SwitchedOnDuringPlay_RemembersFirst()
        {
            Application.runInBackground = false;

            MCPServer.OverrideRunInBackgroundForPlay();
            Assert.IsTrue(Application.runInBackground);
            Assert.AreEqual(0, Remembered, "the value from before the override is remembered");
            Assert.IsTrue(Overridden);

            // The event of the Play stop was lost in a script reload: the next load restores.
            MCPServer.SyncRunInBackgroundAfterLoad();
            Assert.IsFalse(Application.runInBackground);
            Assert.AreEqual(-1, Remembered);
            Assert.IsFalse(Overridden);

            Application.runInBackground = true; // the user, in Project Settings
            MCPServer.SyncRunInBackgroundAfterLoad();
            Assert.IsTrue(Application.runInBackground, "a normal script reload leaves the user's value alone");
        }

        [Test]
        public void RunInBackground_PlayRefused_KeepsALaterChangeOfTheUser()
        {
            Application.runInBackground = false;
            Change(PlayModeStateChange.ExitingEditMode);

            Application.runInBackground = true; // the user, after Play was refused
            MCPServer.SyncRunInBackgroundAfterLoad();

            Assert.IsTrue(Application.runInBackground);
            Assert.AreEqual(-1, Remembered);
        }

        [Test]
        public void FocusReturn_IsSkipped_WhilePlayIsStarting()
        {
            Assert.IsFalse(MCPServer.ShouldReturnFocus(true, "Terminal"), "Play is starting or running");
            Assert.IsTrue(MCPServer.ShouldReturnFocus(false, "Terminal"), "outside Play the app comes back");
            Assert.IsFalse(MCPServer.ShouldReturnFocus(false, ""), "no app is stored");
            Assert.IsFalse(MCPServer.ShouldReturnFocus(false, null), "no app is stored (null)");
            Assert.IsFalse(MCPServer.ShouldReturnFocus(true, ""), "Play, and no app is stored");

            string serverSource = File.ReadAllText(Path.Combine(TestPaths.PackageRoot, "Editor", "MCPServer.cs"));
            StringAssert.Contains("ShouldReturnFocus(EditorApplication.isPlayingOrWillChangePlaymode", serverSource);
            StringAssert.Contains("ForgetPreviousApp", serverSource);

            #if UNITY_EDITOR_OSX
            const string storedAppKey = "NexusMCP_PreviousApp";
            string original = SessionState.GetString(storedAppKey, "");
            try
            {
                SessionState.SetString(storedAppKey, "Terminal");
                Assert.AreEqual("Terminal", AppNapBypass.PreviousApp);
                AppNapBypass.ForgetPreviousApp();
                Assert.AreEqual("", AppNapBypass.PreviousApp, "the stored app is forgotten");
            }
            finally
            {
                SessionState.SetString(storedAppKey, original);
            }
            #endif
        }

        [Test]
        public void Play_DoesNotScheduleActivation()
        {
            string source = File.ReadAllText(Path.Combine(TestPaths.PackageRoot, "Editor", "MCPServerMethods.Editor.cs"));
            StringAssert.Contains("JToken TogglePlayMode(", source, "this is the file with the play method");
            StringAssert.DoesNotContain("ScheduleActivation", source, "play must not raise Unity");
        }
    }
}
