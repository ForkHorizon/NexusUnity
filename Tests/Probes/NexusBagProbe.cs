// Test component whose [SerializeReference] objects are in lists inside other lists. See NexusShapeProbe.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace UnityMCP.Tests
{
    public sealed class NexusBagProbe : MonoBehaviour
    {
        [Serializable]
        public class Item
        {
            public string label;
            public UnityEngine.Object target;
            [SerializeReference] public Item next;
        }

        [Serializable]
        public class Bag
        {
            public string tag;
            [SerializeReference] public List<Item> items = new List<Item>();
        }

        [Serializable]
        public struct Shelf
        {
            public Bag[] bags;
        }

        public UnityEngine.Object target;
        public List<Bag> bags = new List<Bag>();
        public Shelf shelf;
        [SerializeReference] public Item a;
        [SerializeReference] public Item b;
    }
}
