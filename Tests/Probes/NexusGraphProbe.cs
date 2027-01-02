// Test component whose [SerializeReference] objects can be shared, be in lists and form circles. See NexusShapeProbe.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace UnityMCP.Tests
{
    public sealed class NexusGraphProbe : MonoBehaviour
    {
        [Serializable]
        public class Node
        {
            public string label;
            public Quaternion turn = Quaternion.identity;
            [SerializeReference] public Node next;
            [SerializeReference] public List<Node> kids = new List<Node>();
        }

        [SerializeReference] public Node a;
        [SerializeReference] public Node b;
        [SerializeReference] public List<Node> list = new List<Node>();

        public static Node New(string label, Node next = null, params Node[] kids) =>
            new Node { label = label, next = next, kids = new List<Node>(kids) };
    }
}
