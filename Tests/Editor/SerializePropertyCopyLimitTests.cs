// Tests what the answer-size limit counts, what it leaves alone and how large an answer can still get.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace UnityMCP.Editor.Tests
{
    public class SerializePropertyCopyLimitTests
    {
        private const int Limit = 500000;
        private const long CutEveryCopy = -1;

        private readonly List<Object> made = new List<Object>();

        [SetUp]
        public void SetUp() => MCPServerMethods.Init();

        [TearDown]
        public void TearDown()
        {
            foreach (Object item in made) Object.DestroyImmediate(item);
            made.Clear();
        }

        [TestCase("state", 6, 200)]
        [TestCase("state", 5, 1000)]
        [TestCase("short", 8, 0)]
        [TestCase("no repeat", 200, 10)]
        public void CopiesWithManyShortValues_AreNotCut(string shape, int count, int size)
        {
            Holder holder = Hold(Shape(shape, count, size));
            JToken whole = Read(holder, long.MaxValue, out long copies);
            Assert.That(copies, Is.InRange(50000, Limit));
            Assert.AreEqual(Text(whole), Text(Read(holder, Limit, out _)));
            StringAssert.Contains(Text(whole), Call("inspect_object", holder));
        }

        [TestCase("state", 7, 100)]
        [TestCase("short", 7, 0)]
        [TestCase("text", 8, 50)]
        [TestCase("escaped", 8, 50)]
        [TestCase("group", 6, 0)]
        [TestCase("nested", 5, 0)]
        [TestCase("no repeat", 200, 10)]
        public void CountedCharacters_AreThoseOfTheAnswer(string shape, int count, int size)
        {
            Holder holder = Hold(Shape(shape, count, size));
            foreach (long limit in new[] { CutEveryCopy, 5000, Limit })
                foreach (bool detailed in new[] { false, true })
                {
                    JToken answer = Read(holder, limit, out long counted, detailed);
                    Assert.AreEqual(Copies(answer, null), counted, $"limit {limit}, detailed {detailed}");
                }
        }

        // A copy with the name of an own field is dropped at the first cut, but what was written of it stays counted.
        [Test]
        public void CountedCharacters_AreCloseToThoseOfTheAnswer_InRandomGraphs()
        {
            long held = 0, counted = 0;
            for (int seed = 0; seed < 150; seed++)
            {
                JToken answer = Read(Hold(RandomGraph(new System.Random(seed))), 20000, out long copies, seed % 2 == 0);
                Assert.GreaterOrEqual(copies, Copies(answer, null), $"seed {seed}");
                held += Copies(answer, null);
                counted += copies;
            }
            Assert.That((double)held / counted, Is.InRange(0.9, 1.0));
        }

        [TestCase("state", 6, 20)]
        [TestCase("group", 4, 0)]
        [TestCase("no repeat", 50, 5)]
        public void AnswerChanges_OnlyWhenItsCopiesHoldMoreThanTheLimit(string shape, int count, int size)
        {
            Holder holder = Hold(Shape(shape, count, size));
            string whole = Text(Read(holder, long.MaxValue, out long copies));
            Assert.AreEqual(whole, Text(Read(holder, copies, out _)));
            StringAssert.Contains("answer_size", Text(Read(holder, copies / 2, out _)));
        }

        [TestCase("group", 100, false)]
        [TestCase("nested", 100, false)]
        [TestCase("nested", 60, true)]
        [TestCase("three lists", 60, false)]
        [TestCase("long text", 20, false)]
        [TestCase("state", 50, true)]
        public void Answer_HoldsItsOwnContentAndTheLimit(string shape, int count, bool detailed)
        {
            Holder holder = Hold(Shape(shape, count, 100000 / count));
            JToken least = Read(holder, CutEveryCopy, out _, detailed);
            long own = Text(least).Length - Copies(least, null);
            int places = CountPlaces(least, null);

            Assert.LessOrEqual(Text(least).Length, own + places * 600L);
            Assert.LessOrEqual(Text(Read(holder, Limit, out _, detailed)).Length, own + Limit + places * 600L);
        }

        // Each element of a hidden list lists all elements behind it, so writing all copies took 2^count properties.
        [TestCase(14, false)]
        [TestCase(14, true)]
        public void HiddenList_IsNotWrittenAgainForEveryElement(int count, bool hasFieldNamedData)
        {
            var list = new Group();
            for (int i = 0; i < count; i++) list.to.Add(hasFieldNamedData ? new State { w = i } : new Link { w = i });
            var budget = new MCPServerMethods.AnswerBudget(long.MaxValue) { MaxProperties = count * 50 };
            JToken answer = ReadWith(Hold(list), budget, false);

            Assert.AreEqual(Enumerable.Range(0, count), answer["to"].Select(item => (int)item["w"]));
        }

        // Each copy used to read and measure the text again to find out that it does not fit.
        [Test]
        public void LongText_IsNotReadAgainForEveryCopy()
        {
            var budget = new MCPServerMethods.AnswerBudget(Limit) { MaxProperties = 1000 };
            JToken answer = ReadWith(Hold(Shape("long text", 20, 50000)), budget, false);
            Assert.AreEqual(500000, ((string)answer["text"]).Length);
        }

        [Test]
        public void CutList_EndsWithOneMarker()
        {
            JToken list = Read(Hold(Shape("group", 30, 0)), CutEveryCopy, out _)["s"]["to"];
            Assert.AreEqual(1, list.Count());
            Assert.AreEqual("answer_size", (string)list[0]["_reason"]);
        }

        [Test]
        public void StructAndLongText_AreCutInCopiesOnly()
        {
            var node = new Mixed { deep = { a = { b = { number = 3 } } }, text = new string('x', 1000), flag = 4 };
            JToken answer = Read(Hold(node), CutEveryCopy, out _);
            Assert.AreEqual("answer_size", (string)answer["s"]["deep"]["_reason"]);
            Assert.AreEqual("answer_size", (string)answer["s"]["text"]["_reason"]);
            Assert.AreEqual(4, (int)answer["s"]["flag"]);
            Assert.AreEqual(3, (int)answer["deep"]["a"]["b"]["number"]);
            Assert.AreEqual(node.text, (string)answer["text"]);
        }

        [Test]
        public void LargeRead_DoesNotChangeTheNextOne()
        {
            Holder small = Hold(Shape("state", 6, 20)), large = Hold(Shape("state", 20, 0));
            string before = Call("inspect_object", small);
            StringAssert.DoesNotContain("answer_size", before);
            StringAssert.Contains("answer_size", Call("inspect_object", large));
            Assert.AreEqual(before, Call("inspect_object", small));

            // Without a budget the walk breaks at the first copy.
            Assert.Throws<NullReferenceException>(() => ReadWith(large, null, false));
            Assert.AreEqual(before, Call("inspect_object", small));

            JObject Request(Object target) => new JObject { ["method"] = "inspect_object", ["params"] = new JObject { ["instance_id"] = target.GetRawId() } };
            var requests = new JArray(Request(large), Request(small), Request(large), Request(small));
            string batch = Send("batch_execute", new JObject { ["requests"] = requests });
            string expected = Text(Read(small, long.MaxValue, out _));
            Assert.AreEqual(2, (batch.Length - batch.Replace(expected, "").Length) / expected.Length);
        }

        [Test]
        public void BothSidesOfADiff_AreCutAtTheSamePlaces()
        {
            Link root = Shape("state", 12, 0);
            Holder a = Hold(root), b = Hold(Shape("state", 12, 0));
            root.w = 99;
            var parameters = new JObject { ["instance_id_a"] = a.GetRawId(), ["instance_id_b"] = b.GetRawId() };
            string answer = Send("diff_scriptable_objects", parameters);
            StringAssert.Contains(Text(Read(a, Limit, out _)), answer);
            StringAssert.Contains(Text(Read(b, Limit, out _)), answer);
        }

        private Holder Hold(Link root)
        {
            var holder = ScriptableObject.CreateInstance<Holder>();
            holder.root = root;
            made.Add(holder);
            return holder;
        }

        private static JToken Read(Holder holder, long limit, out long copies, bool detailed = false)
        {
            // A walk that runs away fails here at once, before it can fill the memory.
            var budget = new MCPServerMethods.AnswerBudget(limit) { MaxProperties = 500000 };
            JToken answer = ReadWith(holder, budget, detailed);
            copies = budget.Spent;
            return answer;
        }

        private static JToken ReadWith(Holder holder, MCPServerMethods.AnswerBudget budget, bool detailed)
        {
            using (var so = new SerializedObject(holder))
                return MCPServerMethods.SerializeField(so.FindProperty("root"), detailed, budget);
        }

        private static string Call(string method, Object target) => Send(method, new JObject { ["instance_id"] = target.GetRawId() });

        private static string Send(string method, JObject parameters) =>
            MCPServerMethods.ProcessJsonRpc(new JObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = method, ["params"] = parameters }.ToString());

        private static string Text(JToken token) => token.ToString(Formatting.None);

        /// <summary>Characters of everything that stands in an object or struct that has no such field.</summary>
        private static long Copies(JToken value, Type type) =>
            Misplaced(value, type).Sum(copy => (long)Text(copy).Length + 1);

        private static int CountPlaces(JToken value, Type type) => Misplaced(value, type).Count();

        private static IEnumerable<JProperty> Misplaced(JToken value, Type type)
        {
            if (value is JObject details && details["propertyType"] != null) value = details["value"];
            if (value is JArray list) return list.SelectMany(item => Misplaced(item, type?.GetGenericArguments().FirstOrDefault()));
            if (!(value is JObject fields) || fields["_same_as"] != null || fields["_truncated"] != null) return new JProperty[0];

            if (fields["_type"] != null) type = typeof(SerializePropertyCopyLimitTests).GetNestedType(((string)fields["_type"]).Split('/').Last(), BindingFlags.NonPublic);
            return fields.Properties().Where(field => field.Name != "_type").SelectMany(field =>
            {
                FieldInfo own = type.GetField(field.Name);
                return own == null ? new[] { field } : Misplaced(field.Value, own.FieldType);
            });
        }

        private static Link Shape(string kind, int count, int size)
        {
            var random = new System.Random(count);
            Link[] all = Enumerable.Range(0, count).Select(i => Node(kind, size, i)).ToArray();
            for (int i = 0; i < count; i++)
            {
                if (all[i] is State state) { state.onTrue = all[(i + 1) % count]; state.onFalse = all[random.Next(count)]; }
                if (all[i] is Group group) group.to.AddRange(all);
                if (all[i] is Nested nested) nested.to.AddRange(all);
                if (all[i] is ThreeLists three) { three.to.AddRange(all); three.to2.AddRange(all); three.to3.AddRange(all); }
            }
            return kind == "no repeat" ? new Group { to = all.ToList() } : all[0];
        }

        private static Link Node(string kind, int size, int w)
        {
            switch (kind)
            {
                case "state": return new State { w = w, data = Enumerable.Range(0, size).Select(i => i % 10).ToList() };
                case "short": return new Short { w = w };
                case "text": return new State { w = w, text = new string('x', size) };
                case "long text": return new State { w = w, text = new string('x', size * 10) };
                case "escaped": return new State { w = w, text = new string('\u0001', size) };
                case "group": return new Group { w = w };
                case "nested": return new Nested { w = w };
                case "three lists": return new ThreeLists { w = w };
                default: return new Plain { w = w, numbers = Enumerable.Range(0, size * 10).ToList() };
            }
        }

        private static Link RandomGraph(System.Random random)
        {
            string[] kinds = { "state", "short", "text", "escaped", "group", "nested" };
            Link[] all = Enumerable.Range(0, 2 + random.Next(9)).Select(i => Node(kinds[random.Next(kinds.Length)], random.Next(60), i)).ToArray();
            Link Any() => random.Next(4) == 0 ? null : all[random.Next(all.Length)];
            foreach (Link link in all)
            {
                if (link is State state) { state.onTrue = Any(); state.onFalse = Any(); }
                for (int i = random.Next(5); i > 0; i--)
                {
                    (link as Group)?.to.Add(Any());
                    (link as Nested)?.to.Add(Any());
                }
            }
            return all[0];
        }

        [Serializable]
        private class Link { public int w; }

        [Serializable]
        private struct Inner { public int number; }

        [Serializable]
        private struct Middle { public Inner b; }

        [Serializable]
        private struct Outer { public Middle a; }

        [Serializable]
        private class Plain : Link { public List<int> numbers = new List<int>(); }

        [Serializable]
        private class State : Link { public Inner s; [HideInInspector, SerializeReference] public Link onTrue; [HideInInspector, SerializeReference] public Link onFalse; public List<int> data = new List<int>(); public string text = ""; public int tail; }

        [Serializable]
        private class Short : State { public int c, d, e, f, g, i, j, k, l, m, n, o, p, q, r, t, u, v, x, y; }

        [Serializable]
        private class Group : Link { public Inner s; [HideInInspector, SerializeReference] public List<Link> to = new List<Link>(); public int tail; }

        [Serializable]
        private class Nested : Link { public Outer s; [HideInInspector, SerializeReference] public List<Link> to = new List<Link>(); public int tail; }

        [Serializable]
        private class ThreeLists : Group { public Inner s2; [HideInInspector, SerializeReference] public List<Link> to2 = new List<Link>(); public Inner s3; [HideInInspector, SerializeReference] public List<Link> to3 = new List<Link>(); }

        [Serializable]
        private class Mixed : Link { public Inner s; [HideInInspector] public Outer deep; [HideInInspector] public string text; [HideInInspector] public int flag; public int tail; }

        private sealed class Holder : ScriptableObject { [SerializeReference] public object root; }
    }
}
