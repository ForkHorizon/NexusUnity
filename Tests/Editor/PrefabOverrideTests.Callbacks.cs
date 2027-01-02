// EditMode tests: reverts where objects appear that no field held before, and components that make new objects all the time.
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
        // The old code used every object of the budget. Without a budget it did not end.
        private const int ManyObjects = 400;

        private NexusRenewProbe Renewed => _instance.GetComponent<NexusRenewProbe>();

        [TearDown]
        public void StopRenewing() => NexusRenewProbe.Budget = 0;

        [Test]
        public void RevertPlainValue_BesideAnObjectThatIsAlwaysNew_Ends()
        {
            PlaceRenewed();
            NexusRenewProbe.Budget = ManyObjects;

            JObject answer = Revert(_instance, "plain");

            Assert.Greater(NexusRenewProbe.Budget, ManyObjects - 100, "objects were made in a loop");
            Done(answer);
            Assert.AreEqual(0, Renewed.plain);
            Assert.AreEqual("mine", Renewed.settings.label);
            CollectionAssert.DoesNotContain(Column(Overrides(), "property_path"), "plain");
        }

        [Test]
        public void RevertLink_ToAnObjectThatIsAlwaysNew_EndsWithAnError()
        {
            PlaceRenewed();
            NexusRenewProbe.Budget = ManyObjects;

            JObject answer = Revert(_instance, "settings");

            Assert.Greater(NexusRenewProbe.Budget, ManyObjects - 100, "objects were made in a loop");
            StringAssert.EndsWith("Nothing was changed.", answer["error"]?["message"]?.ToString());
            Assert.AreEqual(7, Renewed.plain);
            Assert.AreEqual("mine", Renewed.settings.label);
        }

        [Test]
        public void RevertListSize_BringsAnEntryBack_AndKeepsItsOverride()
        {
            PlaceGraph(graph => graph.list.AddRange(new[] { New("0"), New("1") }));
            EditGraph(graph =>
            {
                graph.list[0].label = "0x";
                graph.list[1].label = "1x";
            });
            EditGraph(graph => graph.list.RemoveAt(1));

            RevertTakesBackOnly("list.Array.size", "1");

            CollectionAssert.AreEqual(new[] { "0x", "1x" }, Graph.list.Select(node => node.label));
        }

        [Test]
        public void RevertList_WithAnEntryThatAnotherFieldHolds_KeepsItAndRedoesTheRest()
        {
            PlaceGraph(graph =>
            {
                graph.b = New("B");
                graph.list.AddRange(new[] { New("0"), graph.b });
            });
            EditGraph(graph =>
            {
                graph.list[0].label = "0x";
                graph.b.label = "B2";
            });
            string[] before = PathsAndValues(Overrides());

            StringAssert.Contains(OthersKept, RevertTakesBackOnly("list", "0x"));
            string[] after = PathsAndValues(Overrides());

            Undo.PerformUndo();
            CollectionAssert.AreEqual(before, PathsAndValues(Overrides()));
            Assert.AreEqual("0x", Graph.list[0].label);
            Undo.PerformRedo();
            CollectionAssert.AreEqual(after, PathsAndValues(Overrides()));
            Assert.AreEqual("0", Graph.list[0].label);
            Assert.AreSame(Graph.b, Graph.list[1]);

            StringAssert.DoesNotContain(OthersKept, RevertTakesBackOnly("b.label", "B2"));
        }

        [Test]
        public void RevertLink_ToAnotherObject_WithNothingLeft_SaysNothingAboutOthers()
        {
            PlaceGraph(ParentAndChild);
            EditGraph(graph => graph.a.kids[0].label = "K2");

            StringAssert.DoesNotContain(OthersKept, RevertTakesBackOnly("a.kids.Array.data[0]", "K2"));
        }

        [Test]
        public void RevertValue_ByTheIdOfAnObjectAbove_Works()
        {
            PlaceGraph(graph => graph.a = New("A", New("N")));
            EditGraph(graph => graph.a.label = "A2");
            string above = Column(Overrides(), "property_path").Single().Replace(".label", string.Empty);
            EditGraph(graph => graph.a.next.label = "N2");

            RevertTakesBackOnly(above + ".next.label", "N2");

            Assert.AreEqual("N", Graph.a.next.label);
        }

        [Test]
        public void RevertObject_ByItsId_TakesItsValuesBack()
        {
            PlaceGraph(ParentAndChild);
            EditGraph(graph => graph.a.kids[0].label = "K2");
            string child = Column(Overrides(), "property_path").Single().Replace(".label", string.Empty);
            EditGraph(graph => graph.a.label = "A2");

            StringAssert.Contains(OthersKept, RevertTakesBackOnly(child, "K2"));

            Assert.AreEqual("K", Graph.a.kids[0].label);
            Assert.AreEqual("A2", Graph.a.label);
        }

        private void PlaceRenewed()
        {
            NexusRenewProbe.Budget = ManyObjects;
            var original = new GameObject("Renewed");
            original.AddComponent<NexusRenewProbe>().settings = new NexusRenewProbe.Settings { label = "default" };
            SaveAndPlace(original);
            Renewed.plain = 7;
            Renewed.settings.label = "mine";
            EditorUtility.SetDirty(Renewed);
            PrefabUtility.RecordPrefabInstancePropertyModifications(Renewed);
        }
    }
}
