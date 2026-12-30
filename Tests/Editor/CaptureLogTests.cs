// EditMode tests: taking a picture writes no Console entry, keeps its colors, and names a hidden Game View texture.
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityMCP.Editor.Capture;
using UnityMCP.Editor.Commands;

namespace UnityMCP.Editor.Tests
{
    public class CaptureLogTests
    {
        private const string HiddenTextureMessage =
            "This Unity version hides the Game View texture, so Nexus cannot capture it.";

        [Test]
        public void Capture_AddsNoConsoleEntry()
        {
            RequireGraphicsDevice();
            var entries = new List<string>();
            Application.LogCallback record = (text, _, type) =>
            {
                lock (entries) entries.Add(type + ": " + text);
            };
            RenderTexture source = CreateSource();
            RenderTexture copy = null;
            try
            {
                Application.logMessageReceivedThreaded += record;
                // Unity reuses released textures of the same size without a warning, so no other test may use 37 x 21.
                copy = GameViewCaptureSource.CopyToOwned(source, 37, 21);
            }
            finally
            {
                Application.logMessageReceivedThreaded -= record;
                Release(source, copy);
            }

            lock (entries) Assert.IsEmpty(entries, string.Join("\n", entries));
        }

        [Test]
        public void OwnedFormat_FollowsTheColorSpace()
        {
            Assert.AreEqual(GraphicsFormat.R8G8B8A8_SRGB, GameViewCaptureSource.OwnedFormat(ColorSpace.Linear));
            Assert.AreEqual(GraphicsFormat.R8G8B8A8_UNorm, GameViewCaptureSource.OwnedFormat(ColorSpace.Gamma));
            Assert.AreEqual(GraphicsFormat.R8G8B8A8_UNorm, GameViewCaptureSource.OwnedFormat(ColorSpace.Uninitialized));
        }

        [Test]
        public void TemporaryTextures_NeverNameAnSrgbFormat()
        {
            string[] files = Directory.GetFiles(Path.Combine(TestPaths.PackageRoot, "Editor", "Capture"), "*.cs");
            Assert.IsNotEmpty(files);
            var found = new List<string>();
            foreach (string file in files)
            {
                string[] lines = File.ReadAllLines(file);
                for (int i = 0; i < lines.Length; i++)
                {
                    bool makesTexture = lines[i].Contains("GetTemporary(") || lines[i].Contains("new RenderTexture(");
                    if (makesTexture && lines[i].Contains("_SRGB")) found.Add(Path.GetFileName(file) + ":" + (i + 1));
                }
            }

            Assert.IsEmpty(found, "Use GameViewCaptureSource.OwnedFormat in " + string.Join(", ", found));
        }

        [Test]
        public void Copy_KeepsTheColours()
        {
            RequireGraphicsDevice();
            if (QualitySettings.activeColorSpace != ColorSpace.Gamma)
            {
                Assert.Ignore("The expected values hold only in a project with the color space Gamma.");
            }

            RenderTexture previous = RenderTexture.active;
            RenderTexture source = CreateSource();
            RenderTexture copy = null;
            var pixels = new Texture2D(31, 19, TextureFormat.RGBA32, false);
            try
            {
                RenderTexture.active = source;
                GL.Clear(false, true, new Color(0.25f, 0.5f, 0.75f, 1f));
                copy = GameViewCaptureSource.CopyToOwned(source, 31, 19);
                RenderTexture.active = copy;
                pixels.ReadPixels(new Rect(0, 0, 31, 19), 0, 0);
                Color32 middle = pixels.GetPixels32()[9 * 31 + 15];
                Assert.That(middle.r, Is.InRange(62, 66), "red");
                Assert.That(middle.g, Is.InRange(126, 130), "green");
                Assert.That(middle.b, Is.InRange(189, 193), "blue");
            }
            finally
            {
                RenderTexture.active = previous;
                UnityEngine.Object.DestroyImmediate(pixels);
                Release(source, copy);
            }
        }

        [Test]
        public void HiddenGameViewTexture_IsAnErrorWithoutRetry()
        {
            AssertHidden(null);
            AssertHidden(typeof(string).GetField("Empty"));
        }

        [Test]
        public void GameViewTexture_IsReadableInThisUnity()
        {
            Assert.DoesNotThrow(() => GameViewCaptureSource.RequireGameViewTexture(GameViewCaptureSource.GameViewRtField));
        }

        private static void AssertHidden(FieldInfo field)
        {
            var hidden = Assert.Throws<CaptureException>(() => GameViewCaptureSource.RequireGameViewTexture(field));
            Assert.AreEqual(CaptureErrorCode.GameViewTextureHidden, hidden.Code);
            Assert.AreEqual(HiddenTextureMessage, hidden.Message);

            JObject answer = NexusCommandEnvelope.FromException(hidden, "look", 1).ToJson();
            Assert.IsFalse(answer["ok"].Value<bool>());
            Assert.AreEqual("capture_failed", answer["error"]["code"].Value<string>());
            Assert.IsFalse(answer["error"]["retryable"].Value<bool>());
            Assert.AreEqual(HiddenTextureMessage, answer["error"]["message"].Value<string>());
            Assert.AreEqual("Do not retry; no argument fixes this.", answer["error"]["hint"].Value<string>());
        }

        private static void RequireGraphicsDevice()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
            {
                Assert.Ignore("Copying a texture needs a graphics device.");
            }
        }

        private static RenderTexture CreateSource()
        {
            var source = new RenderTexture(40, 24, 0, RenderTextureFormat.ARGB32);
            source.Create();
            return source;
        }

        private static void Release(RenderTexture source, RenderTexture copy)
        {
            if (copy != null) RenderTexture.ReleaseTemporary(copy);
            source.Release();
            UnityEngine.Object.DestroyImmediate(source);
        }
    }
}
