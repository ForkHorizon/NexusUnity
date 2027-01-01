// Tests that an answer cannot explode when Unity lists hidden [SerializeReference] fields again at every level.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace UnityMCP.Editor.Tests
{
    public class SerializePropertySizeTests
    {
        private const int MaxCharacters = 2000000;
        private const string CutForSize = "\"_reason\":\"answer_size\"";

        private SizeHolder holder;

        [SetUp]
        public void SetUp()
        {
            MCPServerMethods.Init();
            holder = ScriptableObject.CreateInstance<SizeHolder>();
        }

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(holder);

        [TestCase("chain", 16)]
        [TestCase("machine", 14)]
        [TestCase("group", 12)]
        [TestCase("chain", 50)]
        [TestCase("machine", 50)]
        [TestCase("group", 50)]
        public void HiddenLinksBehindAStruct_GiveASmallAnswer(string shape, int count)
        {
            holder.root = Shape(shape, count);
            AssertSmall("inspect_object", holder, new JObject());
        }

        [Test]
        public void EveryEntryPoint_HasTheLimit()
        {
            var go = new GameObject("NexusSizeProbe");
            try
            {
                go.AddComponent<SizeBehaviour>().root = holder.root = Shape("machine", 14);
                var parameters = new JObject { ["component_name"] = nameof(MonoBehaviour) };
                AssertSmall("inspect_component", go, parameters);
                parameters["fields"] = new JArray("root", "root.onTrue", "root.onFalse");
                AssertSmall("component_values", go, parameters);
                parameters["detailed"] = true;
                AssertSmall("inspect_component", go, parameters);
                AssertSmall("inspect_object", holder, parameters);
                AssertSmall("read_scriptable_object", holder, new JObject());
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void SceneDump_SharesTheLimitAndKeepsEveryComponent()
        {
            var go = new GameObject("NexusSizeProbe");
            try
            {
                for (int i = 0; i < 6; i++) go.AddComponent<SizeBehaviour>().root = Shape("chain", 12);
                var walk = new MCPServerMethods.SnapshotWalk { IncludeAllProperties = true };
                JObject node = MCPServerMethods.SerializeSceneNode(go, 0, walk);

                string text = node.ToString(Formatting.None);
                Assert.Less(text.Length, MaxCharacters);
                StringAssert.Contains(CutForSize, text);
                foreach (JToken component in node["components"].Skip(1)) AssertWholeChain(component["root"], 12);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void ObjectsAtTheirOwnPlace_AreNeverCut()
        {
            holder.root = Shape("chain", 20);
            AssertWholeChain(Read(0), 20);
        }

        [TestCase("chain", 10)]
        [TestCase("machine", 9)]
        [TestCase("group", 7)]
        public void OnlyRepeatedObjectsAreCut_AndNoPathNamesACutPlace(string shape, int count)
        {
            holder.root = Shape(shape, count);
            JToken whole = Read(long.MaxValue), limited = Read(1000);
            int cuts = AssertSameExceptCuts(whole, limited);
            Assert.Greater(cuts, 0);

            foreach (JObject marker in Objects(limited).Where(x => x["_same_as"] != null))
            {
                JToken place = Resolve(limited, (string)marker["_same_as"]);
                Assert.IsNotNull(place, (string)marker["_same_as"]);
                Assert.IsNull(place["_truncated"], (string)marker["_same_as"]);
            }
        }

        // A budget of 0 cuts every copy, so these answers cannot change, whatever their size.
        [TestCase("large array")]
        [TestCase("5000 objects")]
        [TestCase("all to all, visible")]
        public void AnswerWithoutRepeatedCopies_IsNeverLimited(string shape)
        {
            if (shape == "large array") holder.numbers = Enumerable.Range(0, 100000).ToArray();
            if (shape == "5000 objects") holder.list.AddRange(Enumerable.Range(0, 5000).Select(i => new Ring { w = i }));
            if (shape == "all to all, visible") holder.root = Shape("visible", 50);

            foreach (string field in new[] { "numbers", "list", "root" })
                Assert.AreEqual(Text(Read(long.MaxValue, field)), Text(Read(0, field)), field);
        }

        // Nothing repeats here, but Unity lists each hidden link once more: a copy of about 135 characters per object.
        [TestCase(3000, false)]
        [TestCase(5000, true)]
        public void ObjectsWithAHiddenLink_ChangeOnlyAboveTheLimit(int count, bool isCut)
        {
            holder.list.AddRange(Enumerable.Range(0, count).Select(i => new Chain { w = i, h = new Ring { w = -i } }));
            string limited = Text(Read(500000, "list"));
            Assert.AreEqual(isCut, limited.Contains(CutForSize));
            Assert.AreEqual(!isCut, limited == Text(Read(long.MaxValue, "list")));
        }

        [TestCase("ring")]
        [TestCase("tree")]
        [TestCase("visible")]
        public void OrdinaryCirclesOfFiftyObjects_AreNotCut(string shape)
        {
            holder.root = Shape(shape, 50);
            string answer = Raw("inspect_object", holder, new JObject());
            StringAssert.Contains(Text(Read(long.MaxValue)), answer);
            StringAssert.DoesNotContain(CutForSize, answer);
        }

        private static void AssertSmall(string method, Object target, JObject parameters)
        {
            var watch = Stopwatch.StartNew();
            string answer = Raw(method, target, parameters);
            long milliseconds = watch.ElapsedMilliseconds;

            Assert.Less(answer.Length, MaxCharacters, method);
            Assert.Less(milliseconds, 60000, method);
            StringAssert.Contains(CutForSize, answer, method);
            StringAssert.Contains("\"_truncated\":true", answer, method);
        }

        private static string Raw(string method, Object target, JObject parameters)
        {
            var sent = (JObject)parameters.DeepClone();
            sent["instance_id"] = target.GetRawId();
            string answer = MCPServerMethods.ProcessJsonRpc(new JObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = method, ["params"] = sent }.ToString());
            using (var reader = new JsonTextReader(new StringReader(answer)) { MaxDepth = null })
            {
                JToken response = JToken.ReadFrom(reader);
                Assert.IsNotNull(response["result"], method + ": " + response["error"]);
                return Text(response);
            }
        }

        private static string Text(JToken token) => token.ToString(Formatting.None);

        private JToken Read(long limit, string field = "root")
        {
            using (var so = new SerializedObject(holder))
                return MCPServerMethods.SerializeField(so.FindProperty(field), false, new MCPServerMethods.AnswerBudget(limit));
        }

        private static void AssertWholeChain(JToken node, int count)
        {
            for (int i = 0; i < count; i++, node = node["h"])
            {
                Assert.AreEqual(i, (int?)node["w"]);
                Assert.AreEqual(7, (int?)node["tail"]);
            }
            Assert.AreEqual(JTokenType.Null, node.Type);
        }

        private static int AssertSameExceptCuts(JToken whole, JToken limited)
        {
            if (limited is JObject cut && cut["_reason"] != null)
            {
                Assert.AreEqual((string)whole["_type"], (string)cut["_type"]);
                // A reference to an object that is cut in the same copy is cut too: it must not name that place.
                Assert.IsNotNull(whole["w"] ?? whole["_same_as"], "only a managed object is cut");
                return 1;
            }
            Assert.AreEqual(whole.Type, limited.Type, limited.Path);
            // A cut list keeps its first elements and ends with one marker for all others.
            if (limited is JArray list && list.LastOrDefault() is JObject end && end["_reason"] != null)
                return 1 + list.Take(list.Count - 1).Select((item, i) => AssertSameExceptCuts(whole[i], item)).Sum();
            if (!(whole is JContainer a)) { Assert.IsTrue(JToken.DeepEquals(whole, limited), limited.Path); return 0; }
            var b = (JContainer)limited;
            Assert.AreEqual(a.Count, b.Count, limited.Path);
            if (whole is JProperty named) Assert.AreEqual(named.Name, ((JProperty)limited).Name);
            return a.Children().Zip(b.Children(), AssertSameExceptCuts).Sum();
        }

        private static IEnumerable<JObject> Objects(JToken answer) => ((JContainer)answer).DescendantsAndSelf().OfType<JObject>();

        private static JToken Resolve(JToken root, string path)
        {
            string inner = path.Substring("root".Length).TrimStart('.').Replace(".Array.data[", "[");
            return inner.Length == 0 ? root : root.SelectToken(inner);
        }

        private static Link Shape(string kind, int count)
        {
            if (kind == "chain") return Linked(count, i => new Chain { w = i }, (all, i) => { all[i].h = At(all, i + 1); all[i].back = At(all, i - 1); });
            if (kind == "ring") return Linked(count, i => new Ring { w = i }, (all, i) => { all[i].next = all[(i + 1) % count]; all[i].prev = all[(i + count - 1) % count]; });
            if (kind == "tree") return Linked(count, i => new Tree { w = i }, (all, i) => { all[i].parent = i == 0 ? null : all[(i - 1) / 3]; if (i > 0) all[(i - 1) / 3].children.Add(all[i]); });
            if (kind == "visible") return Linked(count, i => new Tree { w = i }, (all, i) => all[i].children.AddRange(all));
            if (kind == "group") return Linked(count, i => new Group { w = i }, (all, i) => all[i].to.AddRange(all));
            var random = new System.Random(count);
            return Linked(count, i => new State { w = i }, (all, i) => { all[i].onTrue = all[(i + 1) % count]; all[i].onFalse = all[random.Next(count)]; });
        }

        private static Link Linked<T>(int count, Func<int, T> make, Action<T[], int> link) where T : Link
        {
            T[] all = Enumerable.Range(0, count).Select(make).ToArray();
            for (int i = 0; i < count; i++) link(all, i);
            return all[0];
        }

        private static Link At(Link[] all, int index) => index >= 0 && index < all.Length ? all[index] : null;

        [Serializable]
        private class Link { public int w; }

        [Serializable]
        private struct Inner { [SerializeReference] public Link inner; public int number; }

        [Serializable]
        private class Chain : Link { [SerializeReference] public Link back; public Inner s; [HideInInspector, SerializeReference] public Link h; public int tail = 7; }

        [Serializable]
        private class State : Link { public Inner s; [HideInInspector, SerializeReference] public Link onTrue; [HideInInspector, SerializeReference] public Link onFalse; public int tail; }

        [Serializable]
        private class Group : Link { public Inner s; [HideInInspector, SerializeReference] public List<Link> to = new List<Link>(); public int tail; }

        [Serializable]
        private class Ring : Link { [SerializeReference] public Link next; [HideInInspector, SerializeReference] public Link prev; public int tail; }

        [Serializable]
        private class Tree : Link { [SerializeReference] public List<Link> children = new List<Link>(); [HideInInspector, SerializeReference] public Link parent; public int tail; }

        private sealed class SizeBehaviour : MonoBehaviour { [SerializeReference] public object root; }

        private sealed class SizeHolder : ScriptableObject
        {
            [SerializeReference] public object root;
            [SerializeReference] public List<Link> list = new List<Link>();
            public int[] numbers = new int[0];
        }
    }
}
