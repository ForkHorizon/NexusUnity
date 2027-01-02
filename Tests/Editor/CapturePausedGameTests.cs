// EditMode tests that enter Play Mode and pause it: the real capture of a paused game, from the command to the pixels.
using System;
using System.Collections;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;
using UnityMCP.Editor.Capture;
using UnityMCP.Editor.Commands;
using Object = UnityEngine.Object;

namespace UnityMCP.Editor.Tests
{
    public class CapturePausedGameTests
    {
        private const int MaxTicks = 200;
        private const string OptionsKey = "Nexus.CapturePausedGameTests.PlayModeOptions";
        private const string OwnWindowKey = "Nexus.CapturePausedGameTests.OwnGameView";
        private Camera _camera;
        private JObject _data;

        // Play starts with a domain reload that the runner expects. Without one, a compile that an earlier test left
        // pending reloads the domain all the same, and the runner then ends the whole run without results.
        [UnitySetUp]
        public IEnumerator PauseAGameWithOneCamera()
        {
            SessionState.SetBool(OptionsKey, EditorSettings.enterPlayModeOptionsEnabled);
            SessionState.SetBool(OwnWindowKey, false);
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
            {
                Assert.Ignore("A picture of the Game view needs a graphics device.");
            }

            EditorSettings.enterPlayModeOptionsEnabled = false;
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);
            ScreenCamera("Main").tag = "MainCamera";
            if (GameViewCaptureSource.FindOpenGameView() == null)
            {
                OpenGameView();
                SessionState.SetBool(OwnWindowKey, true);
            }

            yield return new EnterPlayMode();

            // Fields and locals do not survive the reload.
            _camera = Camera.main;
            for (int tick = 0; tick < MaxTicks && !GameViewHasAPicture(); tick++) yield return null;
            EditorApplication.isPaused = true;
            yield return null;
        }

        [UnityTearDown]
        public IEnumerator LeavePlayMode()
        {
            EditorApplication.isPaused = false;
            if (EditorApplication.isPlaying) yield return new ExitPlayMode();

            EditorSettings.enterPlayModeOptionsEnabled = SessionState.GetBool(OptionsKey, false);
            if (SessionState.GetBool(OwnWindowKey, false)) GameViewCaptureSource.FindOpenGameView()?.Close();
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);
        }

        [UnityTest]
        public IEnumerator PausedGame_WithOneCamera_GivesACurrentPicture()
        {
            int frame = Time.frameCount;
            float time = Time.time;
            foreach (Color32 color in new Color32[] { Color.red, Color.green, Color.blue })
            {
                _camera.backgroundColor = color;
                yield return Capture();

                Assert.IsTrue(_data.Value<bool?>("is_playing"));
                Assert.IsTrue(_data.Value<bool?>("is_paused") ?? false, "The answer does not name the pause.");
                Assert.IsFalse(_data.ContainsKey("may_be_stale"), "The main camera was not rendered again.");
                Assert.AreEqual(color, MiddlePixel());
            }

            Assert.AreEqual(frame, Time.frameCount, "The capture moved the game.");
            // Unity rounds the time once more shortly after the pause; a frame would add far more than the tolerance.
            Assert.AreEqual(time, Time.time, 0.0001f);
            Assert.IsTrue(EditorApplication.isPaused, "The capture ended the pause.");
        }

        [UnityTest]
        public IEnumerator PausedGame_WithASecondScreenCamera_IsMarked()
        {
            ScreenCamera("Second").depth = 1;
            yield return Capture();

            Assert.IsTrue(_data.Value<bool?>("may_be_stale") ?? false, "An old picture came back without the mark.");
            Assert.IsTrue(_data.Value<bool?>("is_paused") ?? false, "The answer does not name the pause.");
        }

        [UnityTest]
        public IEnumerator RunningGame_HasNeitherTheMarkNorThePause()
        {
            EditorApplication.isPaused = false;
            yield return Capture();

            Assert.IsTrue(_data.Value<bool?>("is_playing"));
            Assert.IsFalse(_data.ContainsKey("may_be_stale"));
            Assert.IsFalse(_data.ContainsKey("is_paused"));
        }

        private IEnumerator Capture()
        {
            Task<JToken> capture = new CaptureGameViewCommand()
                .ExecuteAsync(new JObject { ["encoding"] = "png" }, CancellationToken.None);
            var watch = Stopwatch.StartNew();
            while (!capture.IsCompleted && watch.Elapsed < TimeSpan.FromSeconds(20)) yield return null;

            Assert.IsTrue(capture.IsCompleted, "The capture never ended.");
            _data = capture.Result["data"] as JObject;
            Assert.IsNotNull(_data, capture.Result["error"]?.ToString());
        }

        private Color32 MiddlePixel()
        {
            var picture = new Texture2D(2, 2);
            try
            {
                Assert.IsTrue(picture.LoadImage(Convert.FromBase64String(_data.Value<string>("base64"))));
                return picture.GetPixel(picture.width / 2, picture.height / 2);
            }
            finally
            {
                Object.DestroyImmediate(picture);
            }
        }

        private static Camera ScreenCamera(string name)
        {
            var camera = new GameObject(name, typeof(Camera)).GetComponent<Camera>();
            camera.clearFlags = CameraClearFlags.SolidColor;
            return camera;
        }

        private static void OpenGameView()
        {
            EditorWindow.GetWindow(typeof(EditorWindow).Assembly.GetType("UnityEditor.GameView")).Show();
        }

        private static bool GameViewHasAPicture()
        {
            EditorWindow gameView = GameViewCaptureSource.FindOpenGameView();
            gameView.Repaint();
            return GameViewCaptureSource.TryGetPresentedRt(gameView) != null;
        }
    }
}
