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
                byte[] png = ScreenGivesPixels() ? ReadScreenAsPng(screenPosition, size) : null;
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

        // While the Mac's screen is locked or asleep macOS gives no image, and ReadScreenPixel then ends the whole
        // Editor with a failed assertion. So ask macOS for one pixel first, with the same call that Unity uses.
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
        private static extern IntPtr CGDisplayCreateImageForRect(uint display, ScreenRect rect);

        [DllImport(CoreGraphics)]
        private static extern void CGImageRelease(IntPtr image);

        private static bool ScreenGivesPixels()
        {
            IntPtr image = CGDisplayCreateImageForRect(CGMainDisplayID(), new ScreenRect { Width = 1, Height = 1 });
            CGImageRelease(image);
            return image != IntPtr.Zero;
        }
#else
        private static bool ScreenGivesPixels() => true;
#endif

        private static bool IsPng(byte[] bytes)
        {
            return bytes.Length >= 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4e &&
                bytes[3] == 0x47 && bytes[4] == 0x0d && bytes[5] == 0x0a && bytes[6] == 0x1a && bytes[7] == 0x0a;
        }
    }
}
