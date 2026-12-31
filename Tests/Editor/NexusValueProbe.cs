// Test object with one field for each kind of value that the write methods convert.
using System;
using UnityEngine;
using UnityEngine.Serialization;

namespace UnityMCP.Editor.Tests
{
    public sealed class NexusValueProbe : ScriptableObject
    {
        public enum Level { Low = 10, VeryHigh = 40, Mid = 20 }

        [Serializable]
        public class Stage
        {
            public int stones;
            public string title;
        }

        public int number;
        public float ratio;
        public bool flag;
        public string text;
        public string type;
        [FormerlySerializedAs("oldPrice")] public int price;
        public Vector2 size2;
        public Vector3 size3;
        public Vector4 size4;
        public Vector2Int cell;
        public Rect area;
        public Bounds box;
        public Quaternion rotation = Quaternion.identity;
        public Color tint;
        public Level level = Level.Low;
        public GameObject target;
        public Sprite icon;
        public AnimationCurve curve;
        public int[] numbers;
        public Stage stage;
        public Stage[] stages;
    }
}
