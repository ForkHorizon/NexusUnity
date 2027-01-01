// Tests how serialized fields are read when [SerializeReference] objects repeat, form a circle or nest deeply.
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Events;

namespace UnityMCP.Editor.Tests
{
    public class SerializePropertyTests
    {
        private SerializePropertyHolder holder;

        [SetUp]
        public void SetUp()
        {
            MCPServerMethods.Init();
            holder = ScriptableObject.CreateInstance<SerializePropertyHolder>();
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(holder);
        }

        [Test]
        public void CyclicManagedReference_IsCut()
        {
            holder.first = new SerializePropertyNode { label = "a" };
            holder.first.next = holder.first;

            JObject response = RpcResult();
            Assert.IsNull(response["error"], "the answer is an error: " + response["error"]);
            JToken first = response["result"]["first"];
            Assert.AreEqual("a", (string)first["label"]);
            Assert.AreEqual("first", (string)first["next"]["_same_as"], "no _same_as at first.next");
            Assert.AreEqual((string)first["_type"], (string)first["next"]["_type"]);
            Assert.IsNull(first["next"]["label"]);
        }

        [Test]
        public void LongerCycle_IsCutWhereItCloses()
        {
            var b = new SerializePropertyNode { label = "b" };
            holder.first = new SerializePropertyNode { label = "a", next = b };
            b.next = holder.first;

            JToken next = Read("first")["next"];
            Assert.AreEqual("b", (string)next["label"]);
            Assert.AreEqual("first", (string)next["next"]["_same_as"]);
        }

        [Test]
        public void SharedReferenceInAList_NamesTheFirstPlace()
        {
            var a = new SerializePropertyNode { label = "a" };
            holder.nodes.Add(a);
            holder.nodes.Add(a);

            JToken nodes = Read("nodes");
            Assert.AreEqual("a", (string)nodes[0]["label"]);
            AssertSameAs("nodes.Array.data[0]", nodes[1]);
        }

        [Test]
        public void TruncatedObject_IsWrittenAtASmallerDepth()
        {
            List<SerializePropertyNode> chain = Chain(21);
            holder.nodes.Add(chain[0]);
            holder.nodes.Add(chain[20]);

            JToken nodes = Read("nodes");
            AssertTruncated(Descend(nodes[0], 20));
            Assert.AreEqual("21", (string)nodes[1]["label"]);
            Assert.IsNull(nodes[1]["_same_as"]);
            Assert.IsNull(nodes[1]["_truncated"]);
        }

        [Test]
        public void RepeatBelowTheLimit_NamesTheFirstPlace()
        {
            var x = new SerializePropertyNode { label = "x" };
            List<SerializePropertyNode> chain = Chain(20);
            chain[19].next = x;
            holder.nodes.Add(x);
            holder.nodes.Add(chain[0]);

            JToken last = Descend(Read("nodes")[1], 19);
            Assert.AreEqual("20", (string)last["label"]);
            AssertSameAs("nodes.Array.data[0]", last["next"]);
        }

        [Test]
        public void CircleThroughAStructAndAList_IsCut()
        {
            holder.first = new SerializePropertyNode { label = "a" };
            holder.first.links.Add(new SerializePropertyLink { node = holder.first });

            AssertSameAs("first", Read("first")["links"][0]["node"]);
        }

        [Test]
        public void SameObjectInTwoFields_IsShownTwice()
        {
            holder.first = holder.second = new SerializePropertyNode { label = "a" };

            foreach (string field in new[] { "first", "second" })
            {
                JToken node = Read(field);
                Assert.AreEqual("a", (string)node["label"], field);
                Assert.IsNull(node["_same_as"], field);
            }
        }

        [Test]
        public void LongChain_IsTruncatedAtTheLimit()
        {
            holder.first = Chain(25)[0];

            JToken node = Read("first");
            for (int label = 1; label <= 20; label++)
            {
                Assert.AreEqual(label.ToString(), (string)node["label"]);
                node = node["next"];
            }
            AssertTruncated(node);
        }

        [Test]
        public void ShortChain_IsUnchanged()
        {
            holder.first = Chain(3)[0];

            JToken first = Read("first");
            JToken expected = JValue.CreateNull();
            for (int label = 3; label >= 1; label--)
            {
                expected = new JObject
                {
                    ["_type"] = first["_type"],
                    ["label"] = label.ToString(),
                    ["target"] = null,
                    ["next"] = expected,
                    ["links"] = new JArray()
                };
            }
            Assert.IsTrue(JToken.DeepEquals(expected, first), first.ToString(Formatting.None));
        }

        [Test]
        public void CyclicManagedReference_Detailed_IsCut()
        {
            holder.first = new SerializePropertyNode { label = "a" };
            holder.first.next = holder.first;

            AssertSameAs("first", Read("first", true)["value"]["next"]["value"]);
        }

        [Test]
        public void MissingReferenceScan_EndsOnACycle()
        {
            var target = new GameObject("NexusMissingTarget");
            holder.first = new SerializePropertyNode { label = "a", target = target };
            holder.first.next = holder.first;
            Object.DestroyImmediate(target);

            var issues = new JArray();
            MCPServerMethods.AddComponentReferenceIssues(issues, holder);
            Assert.AreEqual(1, issues.Count, issues.ToString(Formatting.None));
            Assert.AreEqual("first.target", (string)issues[0]["field"]);
        }

        private static List<SerializePropertyNode> Chain(int length)
        {
            var chain = new List<SerializePropertyNode>();
            for (int i = 1; i <= length; i++)
            {
                chain.Add(new SerializePropertyNode { label = i.ToString() });
                if (i > 1) chain[i - 2].next = chain[i - 1];
            }
            return chain;
        }

        private static JToken Descend(JToken node, int steps)
        {
            for (int i = 0; i < steps; i++) node = node["next"];
            return node;
        }

        private static void AssertSameAs(string path, JToken node)
        {
            Assert.AreEqual(path, (string)node["_same_as"], node.ToString(Formatting.None));
            Assert.IsNotEmpty((string)node["_type"]);
            Assert.AreEqual(2, ((JObject)node).Count, "only _type and _same_as");
        }

        private static void AssertTruncated(JToken node)
        {
            Assert.AreEqual(true, (bool?)node["_truncated"], node.ToString(Formatting.None));
            Assert.IsNotEmpty((string)node["_type"]);
            Assert.AreEqual(2, ((JObject)node).Count, "only _type and _truncated");
        }

        private JToken Read(string field, bool detailed = false)
        {
            JObject response = RpcResult(detailed);
            Assert.IsNull(response["error"], response.ToString(Formatting.None));
            return response["result"][field];
        }

        private JObject RpcResult(bool detailed = false)
        {
            var parameters = new JObject { ["instance_id"] = holder.GetRawId(), ["detailed"] = detailed };
            return JObject.Parse(MCPServerMethods.ProcessJsonRpc(new JObject
            {
                ["jsonrpc"] = "2.0", ["method"] = "inspect_object", ["params"] = parameters, ["id"] = 1
            }.ToString(Formatting.None)));
        }

        [Test]
        public void FieldsPathThroughACircle_ShowsEveryField([Values("inspect_component", "component_values")] string method)
        {
            var a = new SerializePropertyNode { label = "a" };
            a.next = a;

            var paths = new[] { "first", "first.next", "first.next.next" };
            JToken result = ReadFields(method, a, paths);
            foreach (string path in paths)
            {
                var node = (JObject)result[path];
                CollectionAssert.AreEqual(new[] { "_type", "label", "target", "next", "links" }, node.Properties().Select(x => x.Name), path);
                AssertSameAs(path, node["next"]);
            }
        }

        [Test]
        public void FieldsPathToAListOfStructs_ShowsTheFieldsBehindTheList()
        {
            var a = new TailNode { label = "a" };
            a.links.Add(new SerializePropertyLink { node = a });
            a.tail.node = new SerializePropertyNode { label = "t" };

            const string list = "first.links", element = "first.links.Array.data[0].node";
            JToken result = ReadFields("component_values", a, list, element);
            Assert.AreEqual("t", (string)result[list][0]["node"]["tail"]?["node"]["label"], result.ToString(Formatting.None));
            Assert.AreEqual("t", (string)result[element]["tail"]?["node"]["label"], result.ToString(Formatting.None));
        }

        [Test]
        public void FieldsPathThroughAStruct_ShowsEveryFieldOfTheStruct()
        {
            var a = new TailNode { label = "a" };
            a.tail = new Tail { node = a, weight = 7 };

            JToken inner = ReadFields("component_values", a, "first.tail.node.tail")["first.tail.node.tail"];
            Assert.AreEqual(7, (int?)inner["weight"], inner.ToString(Formatting.None));
        }

        [Test]
        public void OrdinaryObjects_AreAnsweredAsBefore([Values(false, true)] bool detailed)
        {
            // The driver has a hidden field behind a struct; it is there only with the Input System package.
            var driver = System.Type.GetType("UnityEngine.InputSystem.XR.TrackedPoseDriver, Unity.InputSystem");
            var types = new[] { typeof(RectTransform), typeof(Camera), typeof(Light), typeof(LineRenderer), typeof(SpriteRenderer),
                typeof(ReflectionProbe), typeof(LODGroup), driver };
            var go = new GameObject("NexusOrdinaryProbe");
            var ordinary = ScriptableObject.CreateInstance<OrdinaryHolder>();
            try
            {
                ordinary.shown = new Tail { node = Chain(3)[0], weight = 1 };
                ordinary.hidden = new Tail { node = Chain(2)[0], weight = 2 };
                AssertAnsweredAsBefore(ordinary, detailed);
                foreach (System.Type type in types.Where(x => x != null))
                    AssertAnsweredAsBefore(go.AddComponent(type), detailed);
                AssertAnsweredAsBefore(go, detailed);
            }
            finally
            {
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(ordinary);
            }
        }

        [Test]
        public void HiddenReferenceInACircle_IsCutInBothPlaces()
        {
            var ordinary = ScriptableObject.CreateInstance<OrdinaryHolder>();
            try
            {
                HiddenFields owner = ordinary.managed;
                owner.behindStruct = owner;
                owner.behindList.next = owner.behindList;
                owner.behindReference.next = owner;

                var parameters = new JObject { ["instance_id"] = ordinary.GetRawId() };
                var request = new JObject { ["jsonrpc"] = "2.0", ["method"] = "inspect_object", ["params"] = parameters, ["id"] = 1 };
                JToken managed = JObject.Parse(MCPServerMethods.ProcessJsonRpc(request.ToString()))["result"]["managed"];

                foreach (JToken place in new[] { managed["tail"], managed })
                    AssertSameAs("managed", place["behindStruct"]);
                foreach (JToken place in new[] { managed["tails"][0], managed })
                {
                    Assert.AreEqual("list", (string)place["behindList"]["label"]);
                    AssertSameAs("managed.behindList", place["behindList"]["next"]);
                }
                foreach (JToken place in new[] { managed["reference"], managed })
                {
                    Assert.AreEqual("reference", (string)place["behindReference"]["label"]);
                    AssertSameAs("managed", place["behindReference"]["next"]);
                }
                Assert.AreEqual(9, (int)managed["last"]);
            }
            finally
            {
                Object.DestroyImmediate(ordinary);
            }
        }

        [Test]
        public void TreeWithHiddenParents_NamesTheParentOfEveryChild()
        {
            var root = new TreeNode { id = "r" };
            root.children.Add(new TreeNode { id = "k1", parent = root });
            root.children.Add(new TreeNode { id = "k2", parent = root });

            AssertCircle(root, @"{ 'id': 'r', 'parent': null, 'children': [
                { 'id': 'k1', 'children': [], 'parent': { '_same_as': 'root' } },
                { 'id': 'k2', 'children': [], 'parent': { '_same_as': 'root' } } ] }");
        }

        [Test]
        public void DoublyLinkedList_NamesThePreviousNode()
        {
            var d = new ListNode { id = "d" };
            var b = new ListNode { id = "b", next = d };
            var a = new ListNode { id = "a", next = b };
            d.prev = b;
            b.prev = a;

            AssertCircle(a, @"{ 'id': 'a', 'prev': null, 'next':
                { 'id': 'b', 'prev': { '_same_as': 'root' }, 'next':
                { 'id': 'd', 'prev': { '_same_as': 'root.next' }, 'next': null } } }");
        }

        [Test]
        public void ObjectThatClosesACircle_IsNotReplacedByAHiddenSibling()
        {
            var a = new ListNode { id = "a", prev = new ListNode { id = "c" } };
            a.next = new ListNode { id = "b", prev = new ListNode { id = "d", prev = a } };

            AssertCircle(a, @"{ 'id': 'a', 'prev': { 'id': 'c', 'prev': null, 'next': null }, 'next':
                { 'id': 'b', 'next': null, 'prev': { 'id': 'd', 'next': null, 'prev': { '_same_as': 'root' } } } }");
        }

        private static void AssertCircle(object root, string expected)
        {
            var circle = ScriptableObject.CreateInstance<CircleHolder>();
            try
            {
                circle.root = root;
                foreach (bool detailed in new[] { false, true })
                {
                    var parameters = new JObject { ["instance_id"] = circle.GetRawId(), ["detailed"] = detailed };
                    var request = new JObject { ["jsonrpc"] = "2.0", ["method"] = "inspect_object", ["params"] = parameters, ["id"] = 1 };
                    JToken answer = Plain(JObject.Parse(MCPServerMethods.ProcessJsonRpc(request.ToString()))["result"]["root"]);
                    Assert.IsTrue(JToken.DeepEquals(JObject.Parse(expected), answer), "detailed " + detailed + ": " + answer.ToString(Formatting.None));
                }
            }
            finally
            {
                Object.DestroyImmediate(circle);
            }
        }

        // The answer without the wrapper of "detailed" and without the type names.
        private static JToken Plain(JToken token)
        {
            if (token is JArray array) return new JArray(array.Select(Plain));
            if (!(token is JObject o)) return token;
            if (o["propertyType"] != null) return Plain(o["value"]);
            return new JObject(o.Properties().Where(x => x.Name != "_type").Select(x => new JProperty(x.Name, Plain(x.Value))));
        }

        internal static void AssertSameAsOldLoop(Object target, bool detailed) => AssertAnsweredAsBefore(target, detailed);

        private static void AssertAnsweredAsBefore(Object target, bool detailed)
        {
            var request = JObject.FromObject(new { jsonrpc = "2.0", method = "inspect_object", id = 1 });
            request["params"] = JObject.FromObject(new { instance_id = target.GetRawId(), detailed });
            JToken result = JObject.Parse(MCPServerMethods.ProcessJsonRpc(request.ToString(Formatting.None)))["result"];
            using (var so = new SerializedObject(target))
            {
                SerializedProperty prop = so.GetIterator();
                for (bool more = prop.Next(true); more; more = prop.Next(false))
                {
                    JToken expected = JToken.Parse(OldAnswer(prop, detailed).ToString(Formatting.None));
                    Assert.IsTrue(JToken.DeepEquals(expected, result[prop.name]),
                        target.GetType().Name + "." + prop.propertyPath + "\nbefore: " + expected + "\nnow: " + result[prop.name]);
                }
            }
        }

        // The loop as it was before circles were cut; it must not be used on a circle.
        private static JToken OldAnswer(SerializedProperty prop, bool detailed)
        {
            bool managed = prop.propertyType == SerializedPropertyType.ManagedReference && prop.managedReferenceValue != null;
            JToken value;
            if (!managed && prop.propertyType != SerializedPropertyType.Generic)
            {
                var leaf = typeof(MCPServerMethods).GetMethod("SerializeProperty", BindingFlags.NonPublic | BindingFlags.Static);
                return (JToken)leaf.Invoke(null, new object[] { prop, detailed, null }) ?? JValue.CreateNull();
            }
            if (prop.isArray)
            {
                value = new JArray(Enumerable.Range(0, prop.arraySize).Select(i => OldAnswer(prop.GetArrayElementAtIndex(i), detailed)));
            }
            else
            {
                value = managed ? new JObject { ["_type"] = prop.managedReferenceFullTypename } : new JObject();
                SerializedProperty child = prop.Copy(), end = prop.GetEndProperty();
                for (bool more = child.Next(true); more && !SerializedProperty.EqualContents(child, end); more = child.Next(false))
                    value[child.name] = OldAnswer(child, detailed);
            }
            return !detailed ? value : JObject.FromObject(new
            {
                value, prop.type, propertyType = prop.propertyType.ToString(), prop.displayName, prop.tooltip
            });
        }

        private static JToken ReadFields(string method, SerializePropertyNode first, params string[] fields)
        {
            var go = new GameObject("NexusFieldsProbe");
            try
            {
                go.AddComponent<SerializePropertyBehaviour>().first = first;
                var request = JObject.FromObject(new { jsonrpc = "2.0", method, id = 1 });
                request["params"] = JObject.FromObject(new
                {
                    instance_id = go.GetRawId(), component_name = nameof(SerializePropertyBehaviour), fields
                });
                JObject response = JObject.Parse(MCPServerMethods.ProcessJsonRpc(request.ToString(Formatting.None)));
                Assert.IsNull(response["error"], response.ToString(Formatting.None));
                return response["result"];
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [System.Serializable]
        private class TailNode : SerializePropertyNode
        {
            public Tail tail;
        }

        [System.Serializable]
        private struct Tail
        {
            [SerializeReference] public SerializePropertyNode node;
            public int weight;
        }

        private sealed class OrdinaryHolder : ScriptableObject
        {
            public Tail shown;
            [HideInInspector] public Tail hidden;
            public UnityEvent happened = new UnityEvent();
            public AnimationCurve curve = AnimationCurve.Linear(0, 0, 1, 1);
            public List<Tail> tails = new List<Tail> { new Tail { weight = 3 } };
            public HiddenFields nested = new HiddenFields();
            [SerializeReference] public HiddenFields managed = new HiddenFields();
        }

        private sealed class CircleHolder : ScriptableObject
        {
            [SerializeReference] public object root;
        }

        [System.Serializable]
        private class TreeNode
        {
            public string id;
            [SerializeReference] public List<TreeNode> children = new List<TreeNode>();
            [HideInInspector, SerializeReference] public TreeNode parent;
        }

        [System.Serializable]
        private class ListNode
        {
            public string id;
            [SerializeReference] public ListNode next;
            [HideInInspector, SerializeReference] public ListNode prev;
        }

        [System.Serializable]
        private class HiddenFields : SerializePropertyNode
        {
            public Tail tail;
            [HideInInspector, SerializeReference] public SerializePropertyNode behindStruct = new SerializePropertyNode { label = "struct" };
            public List<Tail> tails = new List<Tail> { new Tail { weight = 4 } };
            [HideInInspector, SerializeReference] public SerializePropertyNode behindList = new SerializePropertyNode { label = "list" };
            [SerializeReference] public SerializePropertyNode reference = new SerializePropertyNode { label = "shown" };
            [HideInInspector, SerializeReference] public SerializePropertyNode behindReference = new SerializePropertyNode { label = "reference" };
            public int last = 9;
        }
    }

    public sealed class SerializePropertyBehaviour : MonoBehaviour
    {
        [SerializeReference] public SerializePropertyNode first;
    }

    [System.Serializable]
    public class SerializePropertyNode
    {
        public string label;
        public GameObject target;
        [SerializeReference] public SerializePropertyNode next;
        public List<SerializePropertyLink> links = new List<SerializePropertyLink>();
    }

    [System.Serializable]
    public struct SerializePropertyLink
    {
        [SerializeReference] public SerializePropertyNode node;
    }

    public sealed class SerializePropertyHolder : ScriptableObject
    {
        [SerializeReference] public SerializePropertyNode first;
        [SerializeReference] public SerializePropertyNode second;
        [SerializeReference] public List<SerializePropertyNode> nodes = new List<SerializePropertyNode>();
    }
}
