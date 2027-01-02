// ReadPixels capture for Inspector and other Editor windows (not the Game View path).
using System;
using System.Runtime.InteropServices;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;

namespace UnityMCP.Editor.Capture
{
    /// <summary>
    /// Small ReadPixels / screen-pixel capture for Inspector and other Editor windows.
    /// This is not Game View Capture V2 and not a DriverOwnedReadback path.
    /// </summary>
    internal static class EditorWindowPixelCapture
    {
        private const string NoPixels = "Unity returned no pixels for this part of the screen";

        /// <summary>
        /// Encodes an Editor-window RenderTexture to PNG via ReadPixels. Resolves MSAA first.
        /// </summary>
        internal static byte[] EncodeRenderTextureToPng(RenderTexture rt)
        {
            if (rt == null || rt.width <= 0 || rt.height <= 0) return null;

            RenderTexture resolveRt = null;
            var prev = RenderTexture.active;
            try
            {
                RenderTexture source = rt;
                if (rt.antiAliasing > 1)
                {
                    resolveRt = RenderTexture.GetTemporary(rt.width, rt.height, 0, rt.format);
                    Graphics.Blit(rt, resolveRt);
                    source = resolveRt;
                }

                RenderTexture.active = source;
                var tex = new Texture2D(source.width, source.height, TextureFormat.RGB24, false);
                try
                {
                    tex.ReadPixels(new Rect(0, 0, source.width, source.height), 0, 0);
                    tex.Apply();
                    byte[] png = tex.EncodeToPNG();
                    return png != null && png.Length >= 8 && IsPng(png) ? png : null;
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(tex);
                }
            }
            finally
            {
                RenderTexture.active = prev;
                if (resolveRt != null) RenderTexture.ReleaseTemporary(resolveRt);
            }
        }

        /// <summary>
        /// Says why a window of this size cannot be read from the screen right now, or null if a read can be tried.
        /// </summary>
        internal static string SurfaceReadBlocker(Vector2Int size, bool editorActive)
        {
            if (size.x <= 0 || size.y <= 0) return "the window has no visible area";
            return editorActive
                ? null
                : "Unity is not the active application, and Editor windows can only be read from the screen";
        }

        /// <summary>
        /// Reads OS-composited window pixels as PNG. Without a picture it returns null and the reason; with one the
        /// reason is null. It never brings Unity to the front.
        /// </summary>
        internal static byte[] TryReadSurfacePixels(Vector2 screenPosition, Vector2Int size, out string reason)
        {
            reason = SurfaceReadBlocker(size, InternalEditorUtility.isApplicationActive);
            if (reason != null) return null;

            try
            {
                byte[] png = ScreenGivesPixels(screenPosition, size) ? ReadScreenAsPng(screenPosition, size) : null;
                if (png == null) reason = NoPixels;
                return png;
            }
            catch (Exception e)
            {
                reason = ReadFailure(e);
                return null;
            }
        }

        /// <summary>The reason text for an exception: the first line of its message, or its type if that is empty.</summary>
        internal static string ReadFailure(Exception e)
        {
            string line = (e.Message ?? string.Empty).Split('\r', '\n')[0].Trim().TrimEnd('.');
            return "reading the screen failed: " + (line.Length > 0 ? line : e.GetType().Name);
        }

        private static byte[] ReadScreenAsPng(Vector2 screenPosition, Vector2Int size)
        {
            Color[] pixels = InternalEditorUtility.ReadScreenPixel(screenPosition, size.x, size.y);
            if (pixels == null || pixels.Length != size.x * size.y) return null;

            var texture = new Texture2D(size.x, size.y, TextureFormat.RGB24, false);
            try
            {
                texture.SetPixels(pixels);
                texture.Apply();
                byte[] png = texture.EncodeToPNG();
                return png != null && IsPng(png) ? png : null;
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(texture);
            }
        }

        /// <summary>
        /// Whether a window at this position can be read from the display with these bounds. ReadScreenPixel takes the
        /// display that contains the position, and ends the whole Editor if there is none.
        /// </summary>
        internal static bool StartsOnDisplay(Vector2 screenPosition, Rect display) => display.Contains(screenPosition);

        /// <summary>
        /// The rectangle that ReadScreenPixel asks macOS for. It starts before the position, by half the size in
        /// pixels, so it always contains the position. The scale is that of the display: 1, or 2 for Retina.
        /// </summary>
        internal static Rect ReadArea(Vector2 screenPosition, Vector2Int size, float scale) =>
            new Rect(screenPosition - (Vector2)size / (2 * scale), size);

        // ReadScreenPixel ends the whole Editor with a failed assertion if macOS gives it no image: while the screen is
        // locked or asleep, or for a position on no display. So only a window that starts on the main display is read,
        // and macOS is asked first for the same rectangle. Both scales are asked, to not depend on which one Unity uses.
#if UNITY_EDITOR_OSX
        private const string CoreGraphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";

        [StructLayout(LayoutKind.Sequential)]
        private struct ScreenRect
        {
            public double X, Y, Width, Height;
        }

        [DllImport(CoreGraphics)]
        private static extern uint CGMainDisplayID();

        [DllImport(CoreGraphics)]
        private static extern ScreenRect CGDisplayBounds(uint display);

        [DllImport(CoreGraphics)]
        private static extern IntPtr CGDisplayCreateImageForRect(uint display, ScreenRect rect);

        [DllImport(CoreGraphics)]
        private static extern void CGImageRelease(IntPtr image);

        private static bool ScreenGivesPixels(Vector2 screenPosition, Vector2Int size)
        {
            uint display = CGMainDisplayID();
            return StartsOnDisplay(screenPosition, MainDisplayBounds())
                && DisplayGivesImage(display, ReadArea(screenPosition, size, 1))
                && DisplayGivesImage(display, ReadArea(screenPosition, size, 2));
        }

        internal static Rect MainDisplayBounds()
        {
            ScreenRect bounds = CGDisplayBounds(CGMainDisplayID());
            return new Rect((float)bounds.X, (float)bounds.Y, (float)bounds.Width, (float)bounds.Height);
        }

        private static bool DisplayGivesImage(uint display, Rect area)
        {
            var rect = new ScreenRect { X = area.x, Y = area.y, Width = area.width, Height = area.height };
            IntPtr image = CGDisplayCreateImageForRect(display, rect);
            CGImageRelease(image);
            return image != IntPtr.Zero;
        }
#else
        private static bool ScreenGivesPixels(Vector2 screenPosition, Vector2Int size) => true;
#endif

        private static bool IsPng(byte[] bytes)
        {
            return bytes.Length >= 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4e &&
                bytes[3] == 0x47 && bytes[4] == 0x0d && bytes[5] == 0x0a && bytes[6] == 0x1a && bytes[7] == 0x0a;
        }
    }
}
