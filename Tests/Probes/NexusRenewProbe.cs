// Test component that replaces its [SerializeReference] object each time Unity loads it, as some scripts do.
using System;
using UnityEngine;

namespace UnityMCP.Tests
{
    public sealed class NexusRenewProbe : MonoBehaviour, ISerializationCallbackReceiver
    {
        [Serializable]
        public class Settings
        {
            public string label;
        }

        public int plain;
        [SerializeReference] public Settings settings;

        /// <summary>How many objects may still be made. A test sets it, so that an endless loop in the package ends.</summary>
        public static int Budget;

        public void OnBeforeSerialize()
        {
        }

        public void OnAfterDeserialize()
        {
            if (settings == null || Budget <= 0) return;
            Budget--;
            settings = new Settings { label = settings.label };
        }
    }
}
