// Test object with one field for each kind of object reference that the write methods convert.
using UnityEngine;

namespace UnityMCP.Editor.Tests
{
    public sealed class NexusReferenceProbe : ScriptableObject
    {
        public GameObject target;
        public Transform place;
        public Light lamp;
        public Collider shape;
        public Component any;
        public Sprite icon;
        public Texture2D picture;
        public Mesh mesh;
        public UnityEngine.Object anything;
        public Sprite[] icons;
    }
}
