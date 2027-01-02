// EditMode tests: a revert of one path never drops an override that lies outside that path, however the objects are linked.
using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityMCP.Tests;
using static UnityMCP.Tests.NexusGraphProbe;

namespace UnityMCP.Editor.Tests
{
    public partial class PrefabOverrideTests
    {
        private const string OthersKept = "objects that other fields hold too, and their overrides are still there";

        private NexusGraphProbe Graph => _instance.GetComponent<NexusGraphProbe>();

        [Test]
        public void RevertChild_ThatLinksToItsParent_KeepsTheParent()
        {
            PlaceGraph(ParentAndChild);
            EditGraph(graph =>
            {
                graph.a.label = "A2";
                graph.a.turn = Quaternion.Euler(0, 180, 0);
                graph.a.kids[0].label = "K2";
            });

            string message = RevertTakesBackOnly("a.kids.Array.data[0]", "K2");

            StringAssert.Contains(OthersKept, message);
            Assert.AreEqual("A2", Graph.a.label);
            Assert.AreEqual(180f, Graph.a.turn.eulerAngles.y, 0.01f);
            Assert.AreEqual("K", Graph.a.kids[0].label);
        }

        [TestCase("a.kids.Array.data[0]")]
        [TestCase("a.kids.Array.data[0].next")]
        [TestCase("a.kids")]
        public void RevertLink_WithoutAnOverrideOfItsOwn_IsRefused(string path)
        {
            PlaceGraph(ParentAndChild);
            EditGraph(graph => graph.a.label = "A2");

            string message = RefusedWithoutATrace(() => Revert(_instance, path));

            StringAssert.StartsWith($"'Graph' has no override '{path}'.", message);
            Assert.AreEqual("A2", Graph.a.label);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void RevertEntry_ThatLinksToAnotherEntry_KeepsTheOther(bool inAList)
        {
            PlaceGraph(graph =>
            {
                graph.list.Add(New("1"));
                graph.list.Insert(0, inAList ? New("0", null, graph.list[0]) : New("0", graph.list[0]));
            });
            EditGraph(graph =>
            {
                graph.list[0].label = "0x";
                graph.list[1].label = "1x";
            });

            StringAssert.Contains(OthersKept, RevertTakesBackOnly("list.Array.data[0]", "0x"));

            Assert.AreEqual("0", Graph.list[0].label);
            Assert.AreEqual("1x", Graph.list[1].label);
        }

        [Test]
        public void RevertField_WhoseObjectAnotherFieldHolds_IsRefusedAndItsValueIsNot()
        {
            PlaceGraph(graph =>
            {
                ParentAndChild(graph);
                graph.b = graph.a.kids[0];
                graph.list.Add(New("0"));
                graph.a.kids.Add(graph.list[0]);
            });
            EditGraph(graph =>
            {
                graph.a.label = "A2";
                graph.b.label = "B2";
                graph.list[0].label = "0x";
            });

            StringAssert.StartsWith("'Graph' has no override 'b'.", RefusedWithoutATrace(() => Revert(_instance, "b")));
            RevertTakesBackOnly("b.label", "B2");

            Assert.AreEqual("K", Graph.b.label);
            Assert.AreEqual("A2", Graph.a.label);
            Assert.AreEqual("0x", Graph.list[0].label);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void RevertLink_ToTheObjectOfAnotherField_KeepsThatObject(bool emptyInThePrefab)
        {
            PlaceGraph(graph =>
            {
                graph.a = emptyInThePrefab ? null : New("A");
                graph.b = New("B");
            });
            EditGraph(graph =>
            {
                graph.b.label = "B2";
                graph.a = graph.b;
            });
            string link = Overrides()["property_modifications"].Single(row => row["property_path"].ToString() == "a")["value"].ToString();

            RevertTakesBackOnly("a", link);

            Assert.AreEqual(emptyInThePrefab ? null : "A", Graph.a?.label);
            Assert.AreEqual("B2", Graph.b.label);
        }

        [Test]
        public void RevertValue_OfAnObjectThatAChangedLinkHoldsToo_TakesThePathAsSent()
        {
            PlaceGraph(graph => graph.b = New("B"));
            EditGraph(graph =>
            {
                graph.b.label = "B2";
                graph.a = graph.b;
            });

            RevertTakesBackOnly("b.label", "B2");

            Assert.AreSame(Graph.a, Graph.b);
            Assert.AreEqual("B", Graph.b.label);
        }

        [Test]
        public void RevertAddedEntry_WithObjectsBelow_ChangesNothing()
        {
            PlaceGraph(graph => graph.list.Add(New("0")));
            EditGraph(graph =>
            {
                graph.list[0].label = "0x";
                graph.list.Add(New("new", graph.list[0], New("below", null, New("deep"))));
            });

            string message = RefusedWithoutATrace(() => Revert(_instance, "list.Array.data[1]"));

            StringAssert.StartsWith("Unity did not revert 'list.Array.data[1]'", message);
            Assert.AreEqual("deep", Graph.list[1].kids[0].kids[0].label);
        }

        [Test]
        public void RevertLink_InANestedPrefab_TakesTheValueOfTheOuterPrefab()
        {
            PlaceGraph(ParentAndChild);
            _instance.name = "Inner";
            var camp = new GameObject("Camp");
            _instance.transform.SetParent(camp.transform, false);
            EditGraph(graph => graph.a.kids[0].label = "camp");
            SaveAndPlace(camp);
            GameObject inner = _instance.transform.Find("Inner").gameObject;
            var probe = inner.GetComponent<NexusGraphProbe>();
            Assert.AreEqual("camp", probe.a.kids[0].label, "precondition: the outer prefab changes the inner one");
            probe.a.label = "A2";
            probe.a.kids[0].label = "K2";
            PrefabUtility.RecordPrefabInstancePropertyModifications(probe);

            CollectionAssert.AreEqual(new[] { "A2" }, Column(Done(Revert(inner, "a.kids")), "value"));
            Assert.AreEqual("camp", probe.a.kids[0].label);

            CollectionAssert.IsEmpty(Column(Done(Revert(inner, "a")), "value"));
            Assert.AreEqual("A", probe.a.label);
        }

        [Test]
        public void RevertId_OfAnObjectThatTwoFieldsHold_NamesTheFields()
        {
            PlaceGraph(graph => graph.a = graph.b = New("S"));
            EditGraph(graph => graph.a.label = "S2");
            string row = Column(Overrides(), "property_path").Single();
            string id = row.Substring(0, row.IndexOf('.'));

            StringAssert.StartsWith($"'{id}' is an object that several fields of NexusGraphProbe hold: a, b.",
                RefusedWithoutATrace(() => Revert(_instance, id)));
            RevertTakesBackOnly(row, "S2");
        }

        [Test]
        public void RevertList_WithChangedValuesOnly_TakesTheEntriesBack()
        {
            PlaceGraph(graph => graph.list.AddRange(new[] { New("0"), null, New("2", null, New("K")) }));
            EditGraph(graph =>
            {
                graph.list[0].label = "0x";
                graph.list[2].kids[0].label = "K2";
            });

            RevertTakesBackOnly("list", "0x", "K2");

            Assert.AreEqual("0", Graph.list[0].label);
            Assert.AreEqual("K", Graph.list[2].kids[0].label);
        }

        [Test]
        public void RevertList_InsideAReference_TakesTheEntriesBack()
        {
            PlaceGraph(ParentAndChild);
            EditGraph(graph =>
            {
                graph.a.label = "A2";
                graph.a.kids[0].label = "K2";
            });

            RevertTakesBackOnly("a.kids", "K2");

            Assert.AreEqual("K", Graph.a.kids[0].label);
            Assert.AreEqual("A2", Graph.a.label);
        }

        [TestCase("list")]
        [TestCase("a.kids")]
        [TestCase("a")]
        public void RevertList_WithMovedAndRemovedEntries_TakesTheirValuesBack(string path)
        {
            bool inside = path != "list";
            PlaceGraph(graph =>
            {
                graph.a = New("A");
                graph.b = New("B");
                (inside ? graph.a.kids : graph.list).AddRange(new[] { New("0"), New("1"), New("2") });
            });
            EditGraph(graph =>
            {
                graph.b.label = "B2";
                var entries = inside ? graph.a.kids : graph.list;
                for (int i = 0; i < 3; i++) entries[i].label = i + "x";
            });
            EditGraph(graph =>
            {
                var entries = inside ? graph.a.kids : graph.list;
                entries.RemoveAt(1);
                entries.Reverse();
            });

            JObject result = Done(Revert(_instance, path));

            CollectionAssert.AreEqual(new[] { "B2" }, Column(result, "value"));
            var now = inside ? Graph.a.kids : Graph.list;
            CollectionAssert.AreEqual(new[] { "0", "1", "2" }, now.Select(node => node.label));
            Assert.AreEqual("B2", Graph.b.label);
        }

        [Test]
        public void RevertList_WithAnAddedEntry_LeavesNoRow()
        {
            PlaceGraph(graph => graph.list.Add(New("0")));
            EditGraph(graph =>
            {
                graph.list[0].label = "0x";
                graph.list.Add(New("new"));
            });

            CollectionAssert.IsEmpty(Column(Done(Revert(_instance, "list")), "property_path"));

            Assert.AreEqual("0", Graph.list.Single().label);
        }

        [Test]
        public void RevertLink_WithReplacedLinksFarBelow_TakesEverythingBack()
        {
            PlaceGraph(graph => graph.a = New("A", null, New("K", null, New("G"), New("H"))));
            EditGraph(graph =>
            {
                graph.a.kids[0].turn = Quaternion.Euler(0, 90, 0);
                graph.a.kids[0].kids[0].label = "G2";
                graph.a.kids[0].kids[0].next = graph.a;
                graph.a.kids[0].kids[1] = New("new", graph.a, New("newer"));
            });

            CollectionAssert.IsEmpty(Column(Done(Revert(_instance, "a")), "property_path"));

            Node child = Graph.a.kids.Single();
            Assert.AreEqual(Quaternion.identity, child.turn);
            CollectionAssert.AreEqual(new[] { "G", "H" }, child.kids.Select(node => node.label));
            Assert.IsTrue(child.kids.All(node => node.next == null));
        }

        [Test]
        public void RevertLink_KeepsTheRestOfTheInstance()
        {
            var original = new GameObject("Graph", typeof(BoxCollider), typeof(SphereCollider), typeof(Rigidbody), typeof(SpringJoint));
            new GameObject("Gun", typeof(BoxCollider)).transform.SetParent(original.transform, false);
            ParentAndChild(original.AddComponent<NexusGraphProbe>());
            SaveAndPlace(original);
            EditGraph(graph =>
            {
                graph.a.label = "A2";
                graph.a.kids[0].label = "K2";
            });
            UnityEngine.Object.DestroyImmediate(_instance.GetComponent<SphereCollider>());
            _instance.AddComponent<AudioSource>();
            var loot = new GameObject("Loot", typeof(Rigidbody));
            loot.transform.SetParent(_instance.transform, false);
            Change(_instance.GetComponent<SpringJoint>(), "m_ConnectedBody",
                property => property.objectReferenceValue = loot.GetComponent<Rigidbody>());
            SetTrigger(Gun);
            _instance.transform.position = Vector3.one;
            // A script can change a value without telling Unity. There is no row for it yet.
            Gun.GetComponent<BoxCollider>().size = new Vector3(5, 1, 1);

            JObject result = Done(Revert(_instance, "a.kids"));

            CollectionAssert.DoesNotContain(Column(result, "value"), "K2");
            Assert.AreEqual("A2", Graph.a.label);
            Assert.AreEqual("K", Graph.a.kids[0].label);
            Assert.AreSame(Graph.a, Graph.a.kids[0].next);
            Assert.AreEqual("SphereCollider", result["removed_components"].Single().ToString());
            Assert.AreEqual("AudioSource", result["added_components"].Single().ToString());
            Assert.AreEqual("Loot", result["added_game_objects"].Single().ToString());
            Assert.AreSame(loot.GetComponent<Rigidbody>(), _instance.GetComponent<SpringJoint>().connectedBody);
            Assert.AreEqual(Vector3.one, _instance.transform.position);
            Assert.IsTrue(Gun.GetComponent<BoxCollider>().isTrigger);
            Assert.AreEqual(5f, Gun.GetComponent<BoxCollider>().size.x);

            Undo.PerformUndo();
            Assert.AreEqual("K2", Graph.a.kids[0].label);
            CollectionAssert.Contains(Column(Overrides(), "value"), "K2");
            Assert.AreEqual(5f, Gun.GetComponent<BoxCollider>().size.x);
        }

        [Test]
        public void RevertLink_WithHundredsOfObjectsBelow_Finishes()
        {
            PlaceGraph(graph =>
            {
                graph.a = New("A");
                graph.a.kids.AddRange(Enumerable.Range(0, 300).Select(i => New("n" + i, graph.a)));
                graph.b = New("B");
            });
            EditGraph(graph =>
            {
                graph.b.label = "B2";
                foreach (Node node in graph.a.kids) node.label += "x";
            });

            RevertTakesBackOnly("a", Enumerable.Range(0, 300).Select(i => $"n{i}x").ToArray());

            CollectionAssert.AreEqual(Enumerable.Range(0, 300).Select(i => "n" + i), Graph.a.kids.Select(node => node.label));
        }

        private static void ParentAndChild(NexusGraphProbe graph)
        {
            graph.a = New("A");
            graph.a.kids.Add(New("K", graph.a));
        }

        private void PlaceGraph(Action<NexusGraphProbe> fill)
        {
            var original = new GameObject("Graph");
            fill(original.AddComponent<NexusGraphProbe>());
            SaveAndPlace(original);
        }

        private void EditGraph(Action<NexusGraphProbe> edit)
        {
            edit(Graph);
            EditorUtility.SetDirty(Graph);
            PrefabUtility.RecordPrefabInstancePropertyModifications(Graph);
        }

        /// <summary>Reverts one path and compares the whole list before and after: only these values are gone, and none is new.</summary>
        private string RevertTakesBackOnly(string path, params string[] values)
        {
            string[] before = PathsAndValues(Overrides());
            JObject result = Done(Revert(_instance, path));
            string[] after = PathsAndValues(result);

            CollectionAssert.AreEquivalent(values, before.Except(after).Select(row => row.Substring(row.IndexOf('=') + 1)));
            CollectionAssert.IsEmpty(after.Except(before));
            return result["message"].ToString();
        }

        private static string[] PathsAndValues(JObject result) =>
            result["property_modifications"].Select(row => $"{row["property_path"]}={row["value"]}").ToArray();
    }
}
