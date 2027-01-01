// Tests that a hidden [SerializeReference] field, which Unity lists a second time below the object before it, never changes what a circle shows.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace UnityMCP.Editor.Tests
{
    public class SerializePropertyHiddenFieldTests
    {
        private const string FolderName = "NexusCircleAssets";
        private const string Folder = "Assets/" + FolderName;

        private LinkHolder holder;

        [SetUp]
        public void SetUp()
        {
            MCPServerMethods.Init();
            holder = ScriptableObject.CreateInstance<LinkHolder>();
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(holder);
            AssetDatabase.DeleteAsset(Folder);
        }

        [Test]
        public void UnsetBackLinkInAList_IsNull([Values(false, true)] bool firstHasBackLink)
        {
            var d = new Link { id = "d" };
            var b = new Link { id = "b", next = d };
            var a = new Link { id = "a", next = b, prev = firstHasBackLink ? new Link { id = "y" } : null };
            b.prev = a;

            JToken root = AssertShowsTheObjects(a);
            AssertNull(root["next"]["next"]["prev"], "d.prev is not set");
            Assert.AreEqual("root", (string)root["next"]["prev"]["_same_as"]);

            d.prev = b;
            Assert.AreEqual("root.next", (string)AssertShowsTheObjects(a)["next"]["next"]["prev"]["_same_as"]);
        }

        [Test]
        public void UnsetParentInATree_IsNull()
        {
            var root = new Branch { id = "r" };
            var child = new Branch { id = "k", parent = root };
            var grandchild = new Branch { id = "g" };
            root.children.Add(child);
            child.children.Add(grandchild);

            JToken answer = Read(root);
            AssertNull(answer["children"][0]["children"][0]["parent"], "the parent of g is not set");
            Assert.AreEqual("root", (string)answer["children"][0]["parent"]["_same_as"]);

            grandchild.parent = child;
            Assert.AreEqual("root.children.Array.data[0]", (string)Read(root)["children"][0]["children"][0]["parent"]["_same_as"]);
        }

        [Test]
        public void LinksReadBelowTheRoot_AreTheObjectsOwn()
        {
            var d = new Link { id = "d" };
            var b = new Link { id = "b", next = d };
            var a = new Link { id = "a", next = b, prev = new Link { id = "y" } };
            d.prev = b;

            JToken answer = Read(a, "root.next");
            AssertNull(answer["prev"], "b.prev is not set");
            Assert.AreEqual("root.next", (string)answer["next"]["prev"]["_same_as"]);
        }

        [Test]
        public void ObjectBehindAHiddenField_IsNotLost()
        {
            var x = new Link { id = "x" };
            var d = new Link { id = "d" };
            var a = new Link { id = "a", next = new Link { id = "b", next = d, prev = x }, prev = new Link { id = "y" } };
            d.prev = a;

            Assert.AreEqual("x", (string)AssertShowsTheObjects(a)["next"]["prev"]["id"]);
        }

        [Test]
        public void RandomCircles_ShowTheObjects()
        {
            int cut = 0;
            for (int seed = 0; seed < 300; seed++)
            {
                var random = new System.Random(seed);
                var links = Enumerable.Range(0, 2 + random.Next(6)).Select(i => NewLink(random, "n" + i)).ToArray();
                foreach (Link link in links)
                {
                    link.next = random.Next(4) == 0 ? null : links[random.Next(links.Length)];
                    link.prev = random.Next(3) == 0 ? null : links[random.Next(links.Length)];
                }
                if (!HasMarker(Expected(links[0]))) continue;
                cut++;
                AssertShowsTheObjects(links[0], "seed " + seed);
            }
            Assert.Greater(cut, 200, "the seeds must make circles");
        }

        [Test]
        public void FieldNamedLikeAMarker_IsAnOrdinaryField([Values("_same_as", "_truncated", "both inside")] string name, [Values] bool detailed)
        {
            object named = name == "_same_as" ? new OnlySameAs() : name == "_truncated" ? new OnlyTruncated() : (object)new MarkerInside();
            holder.root = new TailLink { id = "a", next = new TailLink { id = "b", prev = named }, prev = new Link { id = "y" } };
            SerializePropertyTests.AssertSameAsOldLoop(holder, detailed);

            holder.root = named;
            SerializePropertyTests.AssertSameAsOldLoop(holder, detailed);
        }

        [Test]
        public void ChainAtTheLimit_IsCutOnlyBehindTwentyObjects([Values(19, 20, 21)] int length, [Values] bool hidden)
        {
            Link chain = null;
            for (int i = length; i >= 1; i--) chain = hidden ? new Link { id = "n" + i, prev = chain } : new Link { id = "n" + i, next = chain };

            JToken root = Read(chain);
            JToken last = root;
            for (int i = 1; i < length; i++) last = last[hidden ? "prev" : "next"];

            Assert.AreEqual(length > 20, HasMarker(root), "only the 21st object is cut");
            if (length > 20) Assert.AreEqual(true, (bool?)last["_truncated"]);
            else Assert.AreEqual("n" + length, (string)last["id"]);
            if (length > 20) return;
            foreach (bool detailed in new[] { false, true }) SerializePropertyTests.AssertSameAsOldLoop(holder, detailed);
        }

        [Test]
        public void RandomTreesUpToTheLimit_AreAnsweredAsBefore()
        {
            for (int seed = 0; seed < 300; seed++)
            {
                var random = new System.Random(seed);
                var depths = new Dictionary<Link, int> { [NewLink(random, "top")] = 1 };
                Link tree = depths.Keys.First();
                for (int i = 0; i < 8; i++)
                {
                    Link parent = depths.Keys.ElementAt(random.Next(depths.Count)), child = NewLink(random, "n" + i);
                    if (random.Next(2) == 0 && parent.next == null) parent.next = child;
                    else if (parent.prev == null) parent.prev = child;
                    else continue;
                    depths[child] = depths[parent] + 1;
                }
                int wrappers = 18 + random.Next(3) - depths.Values.Max();
                for (int i = 0; i < wrappers; i++) tree = new Link { id = "w" + i, next = tree };

                Assert.IsFalse(HasMarker(Read(tree)), "nothing repeats, and nothing is deeper than 20; seed " + seed);
                SerializePropertyTests.AssertSameAsOldLoop(holder, seed % 2 == 0);
            }
        }

        [Test]
        public void SavedAssetWithACircle_IsReadAndUpdated()
        {
            AssetDatabase.CreateFolder("Assets", FolderName);
            const string path = Folder + "/Circle.asset";
            var probe = ScriptableObject.CreateInstance<NexusCircleProbe>();
            probe.root = new SerializePropertyNode { label = "a", next = new SerializePropertyNode { label = "b" } };
            probe.root.next.next = probe.root;
            AssetDatabase.CreateAsset(probe, path);
            AssetDatabase.SaveAssetIfDirty(probe);
            Resources.UnloadAsset(probe);

            var update = new JObject { ["path"] = path, ["properties"] = new JObject { ["title"] = "new" } };
            JToken updated = ScriptableObjectUpdateTests.Send("update_scriptable_object", update)["result"];
            Assert.AreEqual("Success", (string)updated?["status"], updated?.ToString());

            foreach (bool detailed in new[] { false, true })
            {
                var parameters = new JObject { ["path"] = path, ["detailed"] = detailed };
                JObject response = ScriptableObjectUpdateTests.Send("read_scriptable_object", parameters);
                JToken asset = response["result"];
                Assert.AreEqual("Success", (string)asset?["status"], response.ToString());
                Assert.IsNull(asset["errors"]);
                JToken Inner(JToken field) => detailed ? field["value"] : field;
                Assert.AreEqual("new", (string)Inner(asset["title"]));
                JToken next = Inner(Inner(asset["root"])["next"]);
                Assert.AreEqual("b", (string)Inner(next["label"]));
                Assert.AreEqual("root", (string)Inner(next["next"])["_same_as"]);
            }
        }

        private JToken Read(object root, string path = "root")
        {
            holder.root = root;
            MethodInfo read = typeof(MCPServerMethods).GetMethod("SerializeProperty", BindingFlags.NonPublic | BindingFlags.Static);
            using (var so = new SerializedObject(holder)) return (JToken)read.Invoke(null, new object[] { so.FindProperty(path), false, null });
        }

        // With a visible field behind the hidden one the list of an object ends at another place.
        private static Link NewLink(System.Random random, string id) =>
            random.Next(2) == 0 ? new Link { id = id } : new TailLink { id = id, tail = 7 };

        private JToken AssertShowsTheObjects(Link root, string message = "")
        {
            JToken answer = Read(root), expected = Expected(root);
            Assert.IsTrue(JToken.DeepEquals(expected, answer), message + "\nexpected: " + expected + "\nanswer: " + answer);
            return answer;
        }

        // What rules 1 to 3 of the contract say, built from the C# objects and not from Unity's list of fields.
        private static JToken Expected(Link link, string path = "root", Dictionary<Link, string> shown = null, int depth = 0)
        {
            if (link == null) return JValue.CreateNull();
            shown = shown ?? new Dictionary<Link, string>();
            var result = new JObject { ["_type"] = $"{link.GetType().Assembly.GetName().Name} {link.GetType().FullName.Replace('+', '/')}" };
            if (shown.TryGetValue(link, out string first)) result["_same_as"] = first;
            else if (depth >= 20) result["_truncated"] = true;
            else
            {
                shown[link] = path;
                result["id"] = link.id;
                result["next"] = Expected(link.next as Link, path + ".next", shown, depth + 1);
                result["prev"] = Expected(link.prev as Link, path + ".prev", shown, depth + 1);
                if (link is TailLink last) result["tail"] = last.tail;
            }
            return result;
        }

        private static bool HasMarker(JToken answer) =>
            ((JContainer)answer).DescendantsAndSelf().OfType<JProperty>().Any(x => x.Name == "_same_as" || x.Name == "_truncated");

        private static void AssertNull(JToken value, string message) => Assert.AreEqual(JTokenType.Null, value.Type, message + ": " + value);

        private sealed class LinkHolder : ScriptableObject
        {
            [SerializeReference] public object root;
        }

        [Serializable]
        private class Link
        {
            public string id;
            [SerializeReference] public object next;
            [HideInInspector, SerializeReference] public object prev;
        }

        [Serializable]
        private class TailLink : Link { public int tail; }

        [Serializable]
        private class Branch
        {
            public string id;
            [SerializeReference] public List<Branch> children = new List<Branch>();
            [HideInInspector, SerializeReference] public Branch parent;
        }

        [Serializable]
        private class OnlySameAs { public string _same_as = "x"; }

        [Serializable]
        private class OnlyTruncated { public bool _truncated = true; }

        [Serializable]
        private class MarkerInside { public Names names = new Names(); }

        [Serializable]
        private class Names { public string _type = "t"; public string _same_as = "x"; }
    }
}
