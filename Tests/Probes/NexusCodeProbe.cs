// Test component whose own code changes it when Unity loads or checks it. A test sets what the code does.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace UnityMCP.Tests
{
    public sealed class NexusCodeProbe : MonoBehaviour, ISerializationCallbackReceiver
    {
        [Serializable]
        public class Settings
        {
            public string label;
            [SerializeReference] public Settings next;
        }

        [Serializable]
        public struct Pair
        {
            public string label;
            public int[] numbers;
        }

        public int count;
        public string sum;
        public List<Pair> pairs = new List<Pair>();
        [SerializeReference] public Settings settings;
        [SerializeReference] public Settings other;
        [SerializeReference] public List<Settings> list = new List<Settings>();

        public static Action<NexusCodeProbe> Loaded, Saving, Validated;

        public void OnBeforeSerialize() => Saving?.Invoke(this);

        public void OnAfterDeserialize() => Loaded?.Invoke(this);

        private void OnValidate() => Validated?.Invoke(this);
    }
}
