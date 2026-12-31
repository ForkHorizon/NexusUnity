using System;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace UnityMCP.Editor
{
    public static partial class MCPServerMethods
    {
        private static void RegisterInputMethods()
        {
            _methods["simulate_mouse"] = SimulateMouse;
            _methods["simulate_touch"] = SimulateTouch;
            _methods["click_object_in_game"] = ClickObjectInGame;
        }

        private static Vector2 GetScreenPosition(JToken p)
        {
            float x = p["x"]?.Value<float>() ?? 0;
            float y = p["y"]?.Value<float>() ?? 0;
            bool isNormalized = p["normalized"]?.Value<bool>() ?? false;

            if (isNormalized)
            {
                Vector2 size = Handles.GetMainGameViewSize();
                x *= size.x;
                y *= size.y;
            }

            return new Vector2(x, y);
        }

        private static void FocusGameView()
        {
            var gameViewType = typeof(UnityEditor.EditorWindow).Assembly.GetType("UnityEditor.GameView");
            if (gameViewType == null) return;

            var gameView = EditorWindow.GetWindow(gameViewType);
            if (gameView != null) gameView.Focus();
        }

        // A click's release is deferred ~100ms so the button is observably held for
        // at least one frame. Without tracking that pending release, a second click
        // issued inside the window queued a press while the button was still down,
        // so it produced no press edge and was silently lost. Flush any pending
        // release before starting a new click.
        private static Action _pendingMouseRelease;

        private static void FlushPendingMouseRelease()
        {
            var pending = _pendingMouseRelease;
            if (pending == null) return;
            _pendingMouseRelease = null;
            pending();
        }

        private static void QueueCrossFrameMouseClick(Mouse mouse, MouseState state, MouseButton button)
        {
            FlushPendingMouseRelease();

            // Immediate press
            InputSystem.QueueStateEvent(mouse, state.WithButton(button, true));
            NexusEditorLog.Log(NexusLogCategory.UiAutomation, $"[MCP] Queued mouse {button} PRESS at {state.position}");

            // Use a simple timer to release after 100ms
            double releaseTime = EditorApplication.timeSinceStartup + 0.1;

            EditorApplication.CallbackFunction releaseAction = null;
            bool released = false;

            Action doRelease = () => {
                if (released) return;
                released = true;
                EditorApplication.update -= releaseAction;
                if (!EditorApplication.isPlaying) return;

                InputSystem.QueueStateEvent(mouse, state.WithButton(button, false));
                NexusEditorLog.Log(NexusLogCategory.UiAutomation, $"[MCP] Queued mouse {button} RELEASE at {state.position}");
            };

            releaseAction = () => {
                if (EditorApplication.timeSinceStartup < releaseTime) return;
                _pendingMouseRelease = null;
                doRelease();
            };

            _pendingMouseRelease = doRelease;
            EditorApplication.update += releaseAction;
        }

        private const string QueuedInputNote =
            "Queued in the Input System only. Code that reads the old UnityEngine.Input class, and UI driven by StandaloneInputModule, does not see it. "
            + "Nexus did not check whether the game reacted: read the game state before you rely on it.";

        /// <summary>Answer for input that was queued. Nothing is known about its effect, so it never says Success.</summary>
        internal static JObject QueuedInputAnswer()
        {
            return new JObject { ["status"] = "Submitted", ["note"] = QueuedInputNote };
        }

        /// <summary>Answer for an action word that queued nothing.</summary>
        internal static JObject UnknownInputActionAnswer(string action, string validActions)
        {
            return new JObject
            {
                ["status"] = "Failed",
                ["note"] = $"Nothing was queued: unknown action '{action}'. Valid actions: {validActions}."
            };
        }

        private static JToken SimulateMouse(JToken p)
        {
            var mouse = Mouse.current;
            if (mouse == null) throw new Exception("No active mouse device found.");
            
            string action = p["action"]?.ToString() ?? "click"; 
            Vector2 pos = GetScreenPosition(p);
            int buttonIdx = p["button"]?.Value<int>() ?? 0;

            FocusGameView();

            MouseButton button = MouseButton.Left;
            if (buttonIdx == 1) button = MouseButton.Right;
            else if (buttonIdx == 2) button = MouseButton.Middle;

            var state = new MouseState();
            state.position = pos;

            JObject answer = QueuedInputAnswer();
            switch (action.ToLower())
            {
                case "move":
                    InputSystem.QueueStateEvent(mouse, state);
                    break;
                case "press":
                    InputSystem.QueueStateEvent(mouse, state.WithButton(button, true));
                    break;
                case "release":
                    InputSystem.QueueStateEvent(mouse, state.WithButton(button, false));
                    break;
                case "click":
                    QueueCrossFrameMouseClick(mouse, state, button);
                    break;
                default:
                    answer = UnknownInputActionAnswer(action, "move, press, release, click");
                    break;
            }

            answer["position"] = new JObject { ["x"] = pos.x, ["y"] = pos.y };
            return answer;
        }

        private static JToken SimulateTouch(JToken p)
        {
            var touch = Touchscreen.current;
            if (touch == null) 
            {
                touch = InputSystem.AddDevice<Touchscreen>();
            }

            string action = p["action"]?.ToString() ?? "press";
            Vector2 pos = GetScreenPosition(p);
            int touchId = p["id"]?.Value<int>() ?? 1;

            JObject answer = QueuedInputAnswer();
            switch (action.ToLower())
            {
                case "press":
                    InputSystem.QueueStateEvent(touch, new TouchState { touchId = touchId, phase = UnityEngine.InputSystem.TouchPhase.Began, position = pos });
                    break;
                case "move":
                    InputSystem.QueueStateEvent(touch, new TouchState { touchId = touchId, phase = UnityEngine.InputSystem.TouchPhase.Moved, position = pos });
                    break;
                case "release":
                    InputSystem.QueueStateEvent(touch, new TouchState { touchId = touchId, phase = UnityEngine.InputSystem.TouchPhase.Ended, position = pos });
                    break;
                default:
                    answer = UnknownInputActionAnswer(action, "press, move, release");
                    break;
            }

            return answer;
        }

        private static JToken ClickObjectInGame(JToken p)
        {
            if (!EditorApplication.isPlaying) throw new Exception("ClickObjectInGame requires Play Mode.");

            string path = p["path"]?.ToString();
            GameObject target = null;
            if (p["instance_id"] != null)
            {
                target = MCPServerMethods.IdToObject(MCPServerMethods.ExtractId(p)) as GameObject;
            }
            if (target == null && !string.IsNullOrEmpty(path))
            {
                target = GameObject.Find(path);
            }
            if (target == null) throw new Exception($"Object not found: {path ?? p["instance_id"]?.ToString() ?? "<none>"}");

            Camera cam = Camera.main;
            if (cam == null) throw new Exception("No Main Camera found.");

            Vector3 screenPos = cam.WorldToScreenPoint(target.transform.position);
            if (screenPos.z < 0) throw new Exception("Target is behind the camera.");

            var mouse = Mouse.current;
            if (mouse == null) throw new Exception("No mouse found.");

            FocusGameView();

            Vector2 finalPos = new Vector2(screenPos.x, screenPos.y);
            var state = new MouseState { position = finalPos };

            QueueCrossFrameMouseClick(mouse, state, MouseButton.Left);

            JObject answer = QueuedInputAnswer();
            answer["screen_position"] = new JObject { ["x"] = finalPos.x, ["y"] = finalPos.y };
            answer["object_name"] = target.name;
            return answer;
        }
    }
}
