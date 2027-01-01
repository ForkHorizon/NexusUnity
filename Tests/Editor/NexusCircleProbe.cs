// Test asset whose [SerializeReference] objects can point back to themselves. It needs a file of its own to be saved.
using UnityEngine;

namespace UnityMCP.Editor.Tests
{
    public sealed class NexusCircleProbe : ScriptableObject
    {
        public string title;
        [SerializeReference] public SerializePropertyNode root;
    }
}
