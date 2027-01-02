// Window snapshots and the Inspector picture: no image unless asked for, and the reason when there is none.
using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityMCP.Editor.Capture;

namespace UnityMCP.Editor.Tests
{
    public class WindowSnapshotTests
    {
        private const string NoArea = "the window has no visible area";
        private const string NotActive =
            "Unity is not the active application, and Editor windows can only be read from the screen";
        private const string NoPixels = "Unity returned no pixels for this part of the screen";
        private const string ReadFailed = "reading the screen failed: ";

        [SetUp]
        public void SetUp()
        {
            MCPServerMethods.Init();
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var window in Resources.FindObjectsOfTypeAll<MCPTestWindow>()) window.Close();
        }

        [Test]
        public void WindowSnapshot_DefaultHasNoImage()
        {
            JObject result = SnapshotOfTestWindow(new JObject());

            Assert.AreEqual("Success", (string)result["status"], result.ToString(Formatting.None));
            Assert.IsNotNull(result["rect"]);
            Assert.IsNotNull(result["ui_hierarchy"]);
            foreach (string key in new[] { "image_base64", "format", "message" })
                Assert.IsNull(result[key], $"{key} must not be in the answer");
        }

        [Test]
        public void WindowSnapshot_InactiveEditor_SaysWhy()
        {
            Assert.AreEqual(NotActive, EditorWindowPixelCapture.SurfaceReadBlocker(new Vector2Int(10, 10), false));
            Assert.AreEqual(NoArea, EditorWindowPixelCapture.SurfaceReadBlocker(new Vector2Int(0, 10), false));
            Assert.AreEqual(NoArea, EditorWindowPixelCapture.SurfaceReadBlocker(new Vector2Int(10, -1), true));
            Assert.IsNull(EditorWindowPixelCapture.SurfaceReadBlocker(new Vector2Int(10, 10), true));
            Assert.AreEqual(
                "Cannot capture 'Inspector': Unity is not the active application, and Editor windows can only be read " +
                "from the screen. For the game use unity_editor_controller(action=\"look\"); for UI Toolkit windows " +
                "use include_hierarchy.",
                MCPServerMethods.WindowImageFailure("Inspector", NotActive));
        }

        // Both outcomes are right: the screen can be locked, and batch mode may or may not count as the active app.
        [Test]
        public void WindowSnapshot_FailedImage_NamesTheWindow()
        {
            JObject result = SnapshotOfTestWindow(new JObject { ["include_image"] = true, ["include_hierarchy"] = false });
            if ((string)result["status"] == "Success")
            {
                Assert.AreEqual("png", (string)result["format"]);
                Assert.IsNotEmpty((string)result["image_base64"]);
                return;
            }

            Assert.AreEqual("Failed", (string)result["status"]);
            string message = (string)result["message"];
            StringAssert.StartsWith("Cannot capture 'Nexus Unity Test': ", message);
            StringAssert.EndsWith("include_hierarchy.", message);
            Assert.IsTrue(HasKnownReason(message), message);
        }

        [Test]
        public void InspectorPicture_FailureSaysWhy()
        {
            const string intro = "Inspector screenshot could not be read from the editor surface: ";
            EditorWindow inspector = null;
            try
            {
                inspector = EditorWindow.GetWindow(typeof(EditorWindow).Assembly.GetType("UnityEditor.InspectorWindow"));
                if (inspector == null) Assert.Ignore("The Inspector window cannot be opened here.");

                JObject result = Call("capture_inspector_screenshot", new JObject());
                if ((bool)result["success"]) return;

                string message = (string)result["message"];
                StringAssert.StartsWith(intro, message);
                StringAssert.IsMatch(@"[^.]\.$", message);
                Assert.IsTrue(HasKnownReason(message), message);
                Assert.AreEqual("PartialSuccess", (string)result["status"]);
            }
            finally
            {
                if (inspector != null) inspector.Close();
            }
        }

        [Test]
        public void SurfaceRead_GivesAPictureOrAReason()
        {
            foreach (var size in new[] { new Vector2Int(8, 8), Vector2Int.zero })
            {
                byte[] png = EditorWindowPixelCapture.TryReadSurfacePixels(new Vector2(80, 80), size, out string reason);
                Assert.AreEqual(png == null, reason != null, "a reason belongs to a missing picture, and only to that");
                if (png == null) Assert.IsTrue(HasKnownReason(reason), reason);
            }
        }

        [TestCase("Access denied.", "Access denied")]
        [TestCase("  First line.\r\nSecond line.", "First line")]
        [TestCase("", "InvalidOperationException")]
        [TestCase("\nSecond line.", "InvalidOperationException")]
        public void SurfaceRead_ExceptionBecomesOneLine(string message, string expected)
        {
            Assert.AreEqual(ReadFailed + expected,
                EditorWindowPixelCapture.ReadFailure(new InvalidOperationException(message)));
        }

        [Test]
        public void SurfaceRead_WritesNoLogLine()
        {
            string source = Path.Combine(TestPaths.PackageRoot, "Editor", "Capture", "EditorWindowPixelCapture.cs");
            StringAssert.DoesNotContain("NexusEditorLog", File.ReadAllText(source));
        }

        private static bool HasKnownReason(string message) =>
            new[] { NoArea, NotActive, ReadFailed, NoPixels }.Any(message.Contains);

        private static JObject SnapshotOfTestWindow(JObject arguments)
        {
            MCPTestWindow.ShowWindow().position = new Rect(80, 80, 420, 260);
            arguments["window_title"] = MCPTestWindow.WindowTitle;
            return Call("ui_capture_window_snapshot", arguments);
        }

        private static JObject Call(string method, JObject arguments)
        {
            var request = new JObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = method, ["params"] = arguments };
            var answer = JObject.Parse(MCPServerMethods.ProcessJsonRpc(request.ToString(Formatting.None)));
            Assert.IsNull(answer["error"], answer.ToString(Formatting.None));
            return (JObject)answer["result"];
        }
    }
}
