// EditMode test that startup settles the readiness latches before anything reads them.
using System.Collections;
using NUnit.Framework;
using UnityEditor;
using UnityEngine.TestTools;

namespace UnityMCP.Editor.Tests
{
    public class StartupReadinessOrderTests
    {
        private const string Prefix = "Nexus.Readiness.";

        [UnityTest]
        public IEnumerator Reload_ThatSatisfiesAScriptWrite_QueuesNoSecondRefresh()
        {
            // A script write whose refresh still waits, while another compile is about to reload the domain.
            EditorReadiness.ArmScriptWrite();
            SessionState.SetInt(Prefix + "SeenCompile", 1);

            EditorUtility.RequestScriptReload();
            yield return new WaitForDomainReload();
            for (int i = 0; i < 5; i++) yield return null; // a queued refresh runs in delayCall

            // Locals do not survive the reload. Arming again would move the baseline to the new epoch.
            int baseline = SessionState.GetInt(Prefix + "BaselineReload", -1);
            int epoch = SessionState.GetInt(Prefix + "ReloadEpoch", -1);
            Assert.AreEqual(epoch - 1, baseline, "The script write was armed again after the reload.");
            Assert.IsFalse(EditorReadiness.ScriptRefreshQueued);
        }
    }
}
