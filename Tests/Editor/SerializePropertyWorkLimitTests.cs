// Tests that the work for copies of hidden fields has a limit, and that an answer below both limits does not change.
using System;
using System.Collections.Generic;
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
    public class SerializePropertyWorkLimitTests
    {
        private const long NoLimit = long.MaxValue;
        private const int Characters = 500000;
        private const int Steps = 2000000;

        private readonly List<Object> made = new List<Object>();

        [SetUp]
        public void SetUp() => MCPServerMethods.Init();

        [TearDown]
        public void TearDown()
        {
            foreach (Object item in made) Object.DestroyImmediate(item);
            made.Clear();
        }

        // A read that starts inside a hidden list: a repeated object in the elements behind it keeps the own field "data".
        [TestCase("nothing", false)]
        [TestCase("itself", true)]
        [TestCase("first element", true)]
        public void PathRead_OwnFieldStaysIfAnObjectBehindItIsRepeated(string repeated, bool ownFieldStays)
        {
            var first = new Numbers { id = 1, data = { 7, 8 } };
            var second = new Linked { id = 2 };
            second.data = repeated == "itself" ? second : repeated == "first element" ? first : null;
            var go = new GameObject("NexusWorkLimitProbe");
            made.Add(go);
            go.AddComponent<Behaviour>().root = new Tree { to = { first, second, new Link { id = 3 } } };

            const string path = "root.to.Array.data[0]";
            JToken result = Send("component_values", go, new JObject { ["component_name"] = nameof(MonoBehaviour), ["fields"] = new JArray(path, path + ".data") });
            Assert.AreEqual("[7,8]", Text(result[path + ".data"]));
            JToken data = result[path]["data"];
            if (ownFieldStays) Assert.AreEqual("[7,8]", Text(data));
            else Assert.AreEqual(3, (int)data["id"], "without a repeated object the last copy replaces the field, as it always did");
        }

        // Dropped copies once used up the limit here: 513,000 characters were written for 160,000 in the answer.
        [TestCase(2, 3)]
        [TestCase(3, 2)]
        public void TreeWithOneLinkBack_IsTheSameAsWithoutALimit(int lists, int fan)
        {
            Holder holder = Hold(MakeTree(60, lists, fan, true));
            string whole = Text(Read(holder, NoLimit, NoLimit, 30000, out MCPServerMethods.AnswerBudget used));
            Assert.That(used.Spent, Is.InRange(100000, Characters));
            Assert.AreEqual(whole, Text(Read(holder, Characters, Steps, 30000, out _)));
        }

        // Each level has copies of all levels below it. The number of written properties shows that the walk ends.
        [TestCase(2, 2)]
        [TestCase(2, 4)]
        [TestCase(3, 2)]
        [TestCase(3, 4)]
        public void TreeOfHiddenLists_EndsAtTheLimit(int lists, int fan)
        {
            foreach (int count in new[] { 60, 200 })
            {
                JToken answer = Read(Hold(MakeTree(count, lists, fan, false)), Characters, Steps, 100000, out _);
                Assert.Less(Text(answer).Length, 1000000);
            }
        }

        [Test]
        public void CopiesThatAreNotInTheAnswer_AreNotWritten()
        {
            var root = new Tree();
            for (int i = 0; i < 50; i++) root.to.Add(new Numbers { id = i, data = { i } });
            ((Numbers)root.to[49]).data = Enumerable.Range(0, 5000).ToList();
            ((Numbers)root.to[48]).link = root.to[47];

            JToken answer = Read(Hold(root), Characters, Steps, 20000, out MCPServerMethods.AnswerBudget used);
            Assert.Less(used.Spent, 50000);
            Assert.AreEqual(5000, answer["to"][49]["data"].Count());
            StringAssert.DoesNotContain("answer_size", Text(answer));
        }

        [TestCase(NoLimit, NoLimit, false)]
        [TestCase(50000, NoLimit, true)]
        [TestCase(NoLimit, 5000, true)]
        public void EachLimitAlone_CutsTheCopies(long characters, long steps, bool isCut)
        {
            Holder holder = Hold(MakeTree(60, 3, 2, true));
            JToken answer = Read(holder, characters, steps, 30000, out MCPServerMethods.AnswerBudget used);
            Assert.AreEqual(isCut, Text(answer).Contains("answer_size"));
            Assert.LessOrEqual(used.Steps, steps);
            Assert.AreEqual(60, CountTrees(answer));
        }

        // The own fields "to2" and "to3" are replaced first. When a limit is reached the whole field is written again:
        // the characters are then free again, but the steps are not, or the second try could take as long as the first.
        [Test]
        public void StepsAreNotGivenBack_WhenAFieldIsWrittenAgain()
        {
            Holder holder = Hold(MakeTree(60, 3, 2, false));
            Read(holder, Characters, 20000, 50000, out MCPServerMethods.AnswerBudget used);
            Assert.AreEqual(20000, used.Steps);
            Assert.Less(used.Properties, 20000);
            Assert.Less(used.Spent, 20000, "the second try has no steps, so it writes markers only");
        }

        // Each element lists all behind it: 4,500,000 steps for 3,000 elements.
        [Test]
        public void LongHiddenList_IsCompleteAtItsOwnPlace()
        {
            var root = new Tree();
            for (int i = 0; i < 3000; i++) root.to.Add(new Link { id = i });
            JToken answer = Read(Hold(root), Characters, Steps, 50000, out MCPServerMethods.AnswerBudget used);
            Assert.AreEqual(Steps, used.Steps);
            Assert.AreEqual(Enumerable.Range(0, 3000), answer["to"].Select(item => (int)item["id"]));
        }

        [Test]
        public void CutList_EndsLikeItsOtherElements_InDetailedMode()
        {
            var budget = new MCPServerMethods.AnswerBudget(-1) { MaxProperties = 1000 };
            using (var so = new SerializedObject(Hold(new Tree { to = { new Link(), new Link() } })))
            {
                JToken list = MCPServerMethods.SerializeField(so.FindProperty("root"), true, budget)["value"]["s"]["value"]["to"]["value"];
                Assert.AreEqual("answer_size", (string)list.Single()["value"]["_reason"]);
                Assert.AreEqual("ManagedReference", (string)list.Single()["propertyType"]);
            }
        }

        // With one limit for both sides the second side would be cut at other places.
        [Test]
        public void BothSidesOfADiffAgainstDefaults_HaveTheirOwnLimit()
        {
            var changed = ScriptableObject.CreateInstance<Filled>();
            made.Add(changed);
            string before = Text(Read(changed, Characters, Steps, 100000, out _));
            StringAssert.Contains("answer_size", before);
            ((Link)changed.root).id = 99;

            JToken sides = Send("diff_scriptable_object_against_defaults", changed, new JObject())["differences"]["root"];
            Assert.AreEqual(before, Text(sides["default"]));
            Assert.AreEqual(Text(Read(changed, Characters, Steps, 100000, out _)), Text(sides["current"]));
        }

        private Holder Hold(Link root)
        {
            var holder = ScriptableObject.CreateInstance<Holder>();
            holder.root = root;
            made.Add(holder);
            return holder;
        }

        private static JToken Read(Object target, long characters, long steps, long maxProperties, out MCPServerMethods.AnswerBudget used)
        {
            used = new MCPServerMethods.AnswerBudget(characters, steps) { MaxProperties = maxProperties };
            using (var so = new SerializedObject(target))
                return MCPServerMethods.SerializeField(so.FindProperty("root"), false, used);
        }

        private static JToken Send(string method, Object target, JObject parameters)
        {
            parameters["instance_id"] = target.GetRawId();
            string answer = MCPServerMethods.ProcessJsonRpc(new JObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = method, ["params"] = parameters }.ToString());
            JToken response;
            using (var reader = new JsonTextReader(new StringReader(answer)) { MaxDepth = null }) response = JToken.ReadFrom(reader);
            Assert.IsNotNull(response["result"], $"{method}: {response["error"]}");
            return response["result"];
        }

        private static string Text(JToken token) => token.ToString(Formatting.None);

        /// <summary>Objects at their own places: in the lists of an object, not below its struct.</summary>
        private static int CountTrees(JToken tree)
        {
            if (!(tree is JObject) || tree["_same_as"] != null) return 0;
            return 1 + new[] { "to", "to2", "to3" }.Sum(list => tree[list].Sum(CountTrees));
        }

        private static Tree MakeTree(int count, int lists, int fan, bool linkBack)
        {
            Tree[] all = Enumerable.Range(0, count).Select(i => new Tree { id = i }).ToArray();
            for (int i = 1; i < count; i++) ListOf(all[(i - 1) / fan], i % lists).Add(all[i]);
            if (linkBack) LastOf(all[0]).to3.Add(all[0]);
            return all[0];
        }

        /// <summary>The object that is written last, so the link back is found after everything else.</summary>
        private static Tree LastOf(Tree tree)
        {
            Link last = tree.to3.LastOrDefault() ?? tree.to2.LastOrDefault() ?? tree.to.LastOrDefault();
            return last == null ? tree : LastOf((Tree)last);
        }

        private static List<Link> ListOf(Tree tree, int index) => index == 0 ? tree.to : index == 1 ? tree.to2 : tree.to3;

        [Serializable]
        private class Link { public int id; }

        [Serializable]
        private struct Inner { public int number; }

        [Serializable]
        private class Numbers : Link { public List<int> data = new List<int>(); [SerializeReference] public Link link; }

        [Serializable]
        private class Linked : Link { [SerializeReference] public Link data; public int tail; }

        [Serializable]
        private class Tree : Link
        {
            public Inner s;
            [HideInInspector, SerializeReference] public List<Link> to = new List<Link>();
            [HideInInspector, SerializeReference] public List<Link> to2 = new List<Link>();
            [HideInInspector, SerializeReference] public List<Link> to3 = new List<Link>();
            public int tail;
        }

        private sealed class Holder : ScriptableObject { [SerializeReference] public object root; }

        private sealed class Filled : ScriptableObject { [SerializeReference] public object root = MakeTree(200, 3, 2, true); }

        private sealed class Behaviour : MonoBehaviour { [SerializeReference] public object root; }
    }
}
