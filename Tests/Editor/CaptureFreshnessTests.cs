// EditMode tests: a Game View picture taken in Edit Mode in the background is current, or it carries the mark.
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UIElements;
using UnityMCP.Editor.Capture;
using UnityMCP.Editor.Commands;

namespace UnityMCP.Editor.Tests
{
    public class CaptureFreshnessTests
    {
        private sealed class WindowWithDisplay : EditorWindow
        {
            public int targetDisplay { get; set; }
        }

        private sealed class WindowWithoutDisplay : EditorWindow
        {
        }

        [TearDown]
        public void LeaveAnEmptyScene()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);
        }

        [Test]
        public void EditModeInBackground_WithoutMainCamera_IsMarkedStale()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);

            Assert.IsFalse(GameViewCaptureSource.TryRenderMainCamera(64, 64));
            Assert.IsTrue(GameViewCaptureSource.MayBeStale(false, false, false));
        }

        [Test]
        public void PlayModeInBackground_IsNotMarked()
        {
            Assert.IsFalse(GameViewCaptureSource.MayBeStale(true, false, false));
        }

        [Test]
        public void EditModeInFront_IsNotMarked()
        {
            Assert.IsFalse(GameViewCaptureSource.MayBeStale(false, true, false));
        }

        [Test]
        public void CameraRoute_IsNotMarked()
        {
            Assert.IsFalse(GameViewCaptureSource.MayBeStale(false, false, true));
        }

        [Test]
        public void CameraRoute_UsesTheGameViewSizeAndRestoresTheCamera()
        {
            RequireGraphicsDevice();
            Camera camera = SceneWithMainCamera();
            var sizes = new List<Vector2Int>();
            Camera.CameraCallback builtIn = rendered => AddTargetSize(sizes, rendered);
            System.Action<ScriptableRenderContext, Camera> scriptable = (_, rendered) => AddTargetSize(sizes, rendered);
            float aspect = camera.aspect;
            bool dirty = camera.gameObject.scene.isDirty;
            RenderTexture previous = RenderTexture.active;
            RenderTexture active = RenderTexture.GetTemporary(16, 16);
            RenderTexture.active = active;
            Camera.onPreRender += builtIn;
            RenderPipelineManager.beginCameraRendering += scriptable;
            try
            {
                Assert.IsTrue(GameViewCaptureSource.TryRenderMainCamera(640, 360));
                Assert.AreSame(active, RenderTexture.active);
            }
            finally
            {
                Camera.onPreRender -= builtIn;
                RenderPipelineManager.beginCameraRendering -= scriptable;
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(active);
            }

            CollectionAssert.AreEqual(new[] { new Vector2Int(640, 360) }, sizes);
            Assert.IsNull(camera.targetTexture);
            Assert.AreEqual(aspect, camera.aspect);
            Assert.AreEqual(dirty, camera.gameObject.scene.isDirty);
        }

        [Test]
        public void CameraRoute_IsNotUsed_WithASecondScreenCamera()
        {
            RequireGraphicsDevice();
            SceneWithMainCamera();
            var second = new GameObject("Second", typeof(Camera)).GetComponent<Camera>();
            Assert.IsFalse(GameViewCaptureSource.TryRenderMainCamera(64, 64));

            second.enabled = false;
            Assert.IsTrue(GameViewCaptureSource.TryRenderMainCamera(64, 64), "A disabled camera does not count.");
        }

        [Test]
        public void CameraRoute_IsNotUsed_WhenTheCameraHasATarget()
        {
            Camera camera = SceneWithMainCamera();
            var target = new RenderTexture(32, 32, 24);
            try
            {
                camera.targetTexture = target;
                Assert.IsFalse(GameViewCaptureSource.TryRenderMainCamera(64, 64));
                Assert.AreSame(target, camera.targetTexture);

                camera.targetTexture = null;
                camera.targetDisplay = 1;
                Assert.IsFalse(GameViewCaptureSource.TryRenderMainCamera(64, 64), "The camera renders to Display 2.");
            }
            finally
            {
                camera.targetTexture = null;
                Object.DestroyImmediate(target);
            }
        }

        [Test]
        public void CameraRoute_IsNotUsed_WithAUiDocument()
        {
            RequireGraphicsDevice();
            SceneWithMainCamera();
            var settings = ScriptableObject.CreateInstance<PanelSettings>();
            try
            {
                var document = new GameObject("Screen", typeof(UIDocument)).GetComponent<UIDocument>();
                document.panelSettings = settings;
                Assert.IsFalse(GameViewCaptureSource.TryRenderMainCamera(64, 64));

                document.enabled = false;
                Assert.IsTrue(GameViewCaptureSource.TryRenderMainCamera(64, 64), "A disabled document does not count.");
            }
            finally
            {
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);
                Object.DestroyImmediate(settings);
            }
        }

        [Test]
        public void ShowsFirstDisplay_ReadsTheDisplayOfTheWindow()
        {
            var window = ScriptableObject.CreateInstance<WindowWithDisplay>();
            var other = ScriptableObject.CreateInstance<WindowWithoutDisplay>();
            try
            {
                window.targetDisplay = 0;
                Assert.IsTrue(GameViewCaptureSource.ShowsFirstDisplay(window));
                window.targetDisplay = 1;
                Assert.IsFalse(GameViewCaptureSource.ShowsFirstDisplay(window));
                Assert.IsFalse(GameViewCaptureSource.ShowsFirstDisplay(other));
            }
            finally
            {
                Object.DestroyImmediate(window);
                Object.DestroyImmediate(other);
            }

            System.Type gameView = typeof(EditorWindow).Assembly.GetType("UnityEditor.GameView");
            Assert.IsNotNull(gameView.GetProperty("targetDisplay"), "Unity renamed GameView.targetDisplay.");
        }

        [Test]
        public void Result_LeavesOutTheMark_WhenThePictureIsCurrent()
        {
            JObject current = JObject.FromObject(new NexusCaptureResult { IsPlaying = true });
            Assert.IsFalse(current.ContainsKey("may_be_stale"));
            Assert.IsTrue(current.Value<bool?>("is_playing"));

            JObject old = JObject.FromObject(new NexusCaptureResult { MayBeStale = true });
            Assert.IsTrue(old.Value<bool?>("may_be_stale"));
            Assert.IsFalse(old.Value<bool?>("is_playing") ?? true);
        }

        private static Camera SceneWithMainCamera()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);
            return new GameObject("Main", typeof(Camera)) { tag = "MainCamera" }.GetComponent<Camera>();
        }

        private static void AddTargetSize(List<Vector2Int> sizes, Camera rendered)
        {
            RenderTexture target = rendered.targetTexture;
            sizes.Add(target == null ? Vector2Int.zero : new Vector2Int(target.width, target.height));
        }

        private static void RequireGraphicsDevice()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
            {
                Assert.Ignore("Rendering a camera needs a graphics device.");
            }
        }
    }
}
