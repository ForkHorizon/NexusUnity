// Tests how serialized fields are read when [SerializeReference] objects repeat, form a circle or nest deeply.
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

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
