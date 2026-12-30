// Keeps Unity's Run In Background on during Play Mode only and puts the project's own value back afterwards, because it is a project setting that Nexus must not change on disk.
using UnityEditor;
using UnityEngine;

namespace UnityMCP.Editor
{
    public static partial class MCPServer
    {
        // SessionState int: the project's value before Play (0 or 1); -1 means nothing is remembered.
        internal const string ProjectRunInBackgroundKey = "NexusMCP_ProjectRunInBackground";
        // SessionState bool: Nexus switched the setting on in this Play session.
        internal const string RunInBackgroundOverriddenKey = "NexusMCP_RunInBackgroundOverridden";

        // Switches the setting on for Play. An existing remembered value is kept: after a script
        // reload during Play the current value is already the overridden one.
        internal static void OverrideRunInBackgroundForPlay()
        {
            if (SessionState.GetInt(ProjectRunInBackgroundKey, -1) == -1) RememberProjectRunInBackground();
            SessionState.SetBool(RunInBackgroundOverriddenKey, true);
            Application.runInBackground = true;
        }

        // Back in Edit Mode: gives the setting the remembered value if Nexus had switched it on.
        // Otherwise the setting is left alone, because the user may have changed it since.
        internal static void RestoreProjectRunInBackground()
        {
            int remembered = SessionState.GetInt(ProjectRunInBackgroundKey, -1);
            bool overridden = SessionState.GetBool(RunInBackgroundOverriddenKey, false);
            SessionState.EraseInt(ProjectRunInBackgroundKey);
            SessionState.EraseBool(RunInBackgroundOverriddenKey);
            if (!overridden || remembered == -1) return;

            bool projectValue = remembered == 1;
            if (Application.runInBackground != projectValue) Application.runInBackground = projectValue;
        }

        // Called at every script load. During the reload of a Play start (not playing yet, but
        // about to) nothing happens: the value remembered at ExitingEditMode has to survive.
        internal static void SyncRunInBackgroundAfterLoad()
        {
            if (EditorApplication.isPlaying) OverrideRunInBackgroundForPlay();
            else if (!EditorApplication.isPlayingOrWillChangePlaymode) RestoreProjectRunInBackground();
        }

        internal static void HandleRunInBackgroundPlayModeChange(PlayModeStateChange change)
        {
            switch (change)
            {
                // The only moment at which the value is surely the project's own: later the game may have changed it.
                case PlayModeStateChange.ExitingEditMode: RememberProjectRunInBackground(); break;
                case PlayModeStateChange.EnteredPlayMode: OverrideRunInBackgroundForPlay(); break;
                case PlayModeStateChange.EnteredEditMode: RestoreProjectRunInBackground(); break;
            }
        }

        private static void RememberProjectRunInBackground()
        {
            SessionState.SetInt(ProjectRunInBackgroundKey, Application.runInBackground ? 1 : 0);
        }
    }
}
