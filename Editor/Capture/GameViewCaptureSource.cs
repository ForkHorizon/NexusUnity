// Acquires presented Game View pixels into a Nexus-owned render texture.
using System;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.UIElements;

namespace UnityMCP.Editor.Capture
{
    /// <summary>
    /// Acquires presented Game View pixels and copies them immediately into a Nexus-owned render texture.
    /// </summary>
    internal static class GameViewCaptureSource
    {
        internal static readonly FieldInfo GameViewRtField = typeof(EditorWindow).Assembly
            .GetType("UnityEditor.GameView")
            ?.GetField("m_RenderTexture", BindingFlags.Instance | BindingFlags.NonPublic);

        private const int MaxEdgeLimit = 8192;

        internal static EditorWindow FindOpenGameView()
        {
            return Resources.FindObjectsOfTypeAll<EditorWindow>()
                .FirstOrDefault(window => window != null && window.GetType().Name == "GameView");
        }

        /// <summary>Throws when this Unity version has no Game View texture field that Nexus can read.</summary>
        internal static void RequireGameViewTexture(FieldInfo textureField)
        {
            if (textureField == null || !typeof(RenderTexture).IsAssignableFrom(textureField.FieldType))
            {
                throw new CaptureException(
                    CaptureErrorCode.GameViewTextureHidden,
                    "This Unity version hides the Game View texture, so Nexus cannot capture it.");
            }
        }

        internal static RenderTexture TryGetPresentedRt(EditorWindow gameView)
        {
            if (gameView == null || GameViewRtField == null) return null;
            var rt = GameViewRtField.GetValue(gameView) as RenderTexture;
            if (rt == null || !rt.IsCreated() || rt.width <= 0 || rt.height <= 0) return null;
            return rt;
        }

        /// <summary>
        /// Unity does not redraw the Game View in Edit Mode while another app is in front, and in Play Mode while the Editor is
        /// paused. The pause button in Edit Mode changes nothing.
        /// </summary>
        internal static bool MayBeStale(bool isPlaying, bool editorActive, bool cameraRouteUsed, bool isPaused = false)
        {
            return !cameraRouteUsed && (isPlaying ? isPaused : !editorActive);
        }

        /// <summary>True only if the window says that it shows Display 1. A window without the property counts as "no".</summary>
        internal static bool ShowsFirstDisplay(EditorWindow gameView)
        {
            return gameView.GetType().GetProperty("targetDisplay")?.GetValue(gameView) is int display && display == 0;
        }

        /// <summary>
        /// Renders the main camera once into a temporary texture of the Game View's size, so that the next repaint shows the
        /// current state. Returns false, and leaves the picture to the caller's mark, if anything else draws to the screen.
        /// </summary>
        internal static bool TryRenderMainCamera(int width, int height)
        {
            Camera camera = Camera.main;
            if (camera == null || !IsOnlyScreenSource(camera)) return false;

            RenderTexture previousActive = RenderTexture.active;
            RenderTexture texture = RenderTexture.GetTemporary(width, height, 24);
            try
            {
                camera.targetTexture = texture;
                // Never set camera.aspect here: that switches off the automatic aspect ratio of the user's camera.
                camera.Render();
                return true;
            }
            catch (Exception)
            {
                // The caller marks the picture as possibly old, which is all that a failed render means here.
                return false;
            }
            finally
            {
                if (camera != null) camera.targetTexture = null;
                RenderTexture.active = previousActive;
                RenderTexture.ReleaseTemporary(texture);
            }
        }

        private static bool IsOnlyScreenSource(Camera main)
        {
            if (main.targetTexture != null || main.targetDisplay != 0) return false;
            if (Camera.allCameras.Any(other => other != main && other.targetTexture == null)) return false;
            return !Resources.FindObjectsOfTypeAll<UIDocument>().Any(DrawsToTheScreen);
        }

        private static bool DrawsToTheScreen(UIDocument document)
        {
            return document.isActiveAndEnabled
                && document.gameObject.scene.IsValid()
                && document.panelSettings != null
                && document.panelSettings.targetTexture == null;
        }

        internal static Vector2Int ResolveOutputSize(int sourceWidth, int sourceHeight, CaptureRequest request)
        {
            int width = request.RequestedWidth > 0 ? request.RequestedWidth : sourceWidth;
            int height = request.RequestedHeight > 0 ? request.RequestedHeight : sourceHeight;
            int maxEdge = request.MaxLongEdge > 0 ? Mathf.Min(request.MaxLongEdge, MaxEdgeLimit) : MaxEdgeLimit;
            int longest = Mathf.Max(width, height);
            if (maxEdge > 0 && longest > maxEdge)
            {
                float scale = (float)maxEdge / longest;
                width = Mathf.Max(1, Mathf.RoundToInt(width * scale));
                height = Mathf.Max(1, Mathf.RoundToInt(height * scale));
            }

            return new Vector2Int(Mathf.Max(1, width), Mathf.Max(1, height));
        }

        /// <summary>Format for a Nexus-owned color texture. A gamma project has no sRGB textures, and asking for one logs a warning.</summary>
        internal static GraphicsFormat OwnedFormat(ColorSpace colorSpace)
        {
            return colorSpace == ColorSpace.Linear ? GraphicsFormat.R8G8B8A8_SRGB : GraphicsFormat.R8G8B8A8_UNorm;
        }

        internal static RenderTexture CopyToOwned(RenderTexture source, int width, int height)
        {
            return CopyCropped(source, new RectInt(0, 0, source.width, source.height), width, height);
        }

        /// <summary>
        /// Copies a bottom-left crop into a Nexus texture. The full frame uses the Overlay Y flip.
        /// </summary>
        internal static RenderTexture CopyCropped(RenderTexture source, RectInt crop, int width, int height)
        {
            RenderTexture owned = RenderTexture.GetTemporary(width, height, 0, OwnedFormat(QualitySettings.activeColorSpace));
            CaptureFraming.CropScale(crop, source.width, source.height, out Vector2 scale, out Vector2 offset);
            Graphics.Blit(source, owned, scale, offset);
            return owned;
        }
    }
}
