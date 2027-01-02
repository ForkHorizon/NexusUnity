// Which windows are read from the screen on macOS: only those whose top-left corner is on the main display.
using NUnit.Framework;
using UnityEngine;
using UnityMCP.Editor.Capture;

namespace UnityMCP.Editor.Tests
{
    public class WindowSnapshotDisplayTests
    {
        private static readonly Rect AtOrigin = new Rect(0, 0, 1512, 982);
        private static readonly Rect Moved = new Rect(-1920, 200, 1920, 1080);

        [TestCase(0, 0, true)]
        [TestCase(80, 80, true)]
        [TestCase(1511, 981, true)]
        [TestCase(-1, 80, false)]
        [TestCase(-50, 100, false)]
        [TestCase(80, -1, false)]
        [TestCase(1512, 80, false)]
        [TestCase(80, 982, false)]
        [TestCase(float.NaN, 80, false)]
        public void StartsOnDisplay_WithTheOriginAtZero(float x, float y, bool expected)
        {
            Assert.AreEqual(expected, EditorWindowPixelCapture.StartsOnDisplay(new Vector2(x, y), AtOrigin));
        }

        [TestCase(-1920, 200, true)]
        [TestCase(-1, 1279, true)]
        [TestCase(-1921, 200, false)]
        [TestCase(0, 200, false)]
        [TestCase(-50, 199, false)]
        [TestCase(-50, 1280, false)]
        public void StartsOnDisplay_WithAnotherOrigin(float x, float y, bool expected)
        {
            Assert.AreEqual(expected, EditorWindowPixelCapture.StartsOnDisplay(new Vector2(x, y), Moved));
        }

        // Unity asks for a rectangle of this size that starts half the size, in pixels, before the position.
        [TestCase(1, -110, -50)]
        [TestCase(2, -5, 15)]
        public void ReadArea_IsTheRectangleUnityAsksFor(float scale, float left, float top)
        {
            var position = new Vector2(100, 80);
            Rect area = EditorWindowPixelCapture.ReadArea(position, new Vector2Int(420, 260), scale);
            Assert.AreEqual(new Rect(left, top, 420, 260), area);
            Assert.IsTrue(area.Contains(position), "a position on the display means that the rectangle overlaps it");
        }

#if UNITY_EDITOR_OSX
        // macOS counts from the main display, also while the screen is locked.
        [Test]
        public void MainDisplayBounds_StartAtZeroAndHaveASize()
        {
            Rect bounds = EditorWindowPixelCapture.MainDisplayBounds();
            Assert.AreEqual(Vector2.zero, bounds.position);
            Assert.That(bounds.width, Is.InRange(300, 20000));
            Assert.That(bounds.height, Is.InRange(300, 20000));
        }
#endif

        // While the screen is locked or asleep this also passes without the check of the position.
        [TestCase(-50, 100)]
        [TestCase(100, -50)]
        [TestCase(100000, 100)]
        public void WindowOffTheMainDisplay_GivesAReason(float x, float y)
        {
            if (Application.platform != RuntimePlatform.OSXEditor) Assert.Ignore("Only macOS reads one display.");

            byte[] png = EditorWindowPixelCapture.TryReadSurfacePixels(
                new Vector2(x, y), new Vector2Int(420, 260), out string reason);

            Assert.IsNull(png);
            StringAssert.IsMatch("^Unity (returned no pixels|is not the active application)", reason);
        }
    }
}
