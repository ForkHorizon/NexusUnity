// Test component with [SerializeReference] fields. A prefab can only hold it from a file of its own, in an assembly
// that is not for the Editor alone.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace UnityMCP.Tests
{
    public sealed class NexusShapeProbe : MonoBehaviour
    {
        [Serializable]
        public class Shape
        {
            public string label;
            public float radius = 1;
            public Quaternion turn = Quaternion.identity;
            public int[] marks = { 1 };
            [SerializeReference] public Shape inner;
        }

        public int plain;
        [SerializeReference] public Shape shape;
        [SerializeReference] public List<Shape> shapes = new List<Shape>();
    }
}
