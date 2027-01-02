// EditMode tests: references in lists inside other lists, and objects that were taken off one after the other.
using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityMCP.Tests;
using static UnityMCP.Tests.NexusGraphProbe;
using Bag = UnityMCP.Tests.NexusBagProbe.Bag;
using Item = UnityMCP.Tests.NexusBagProbe.Item;

namespace UnityMCP.Editor.Tests
{
    public partial class PrefabOverrideTests
    {
        private static void EmptyAndFullBag(NexusBagProbe probe) => probe.bags = TwoBags().ToList();

        private static Bag[] TwoBags() => new[]
        {
            new Bag { tag = "empty" },
            new Bag { tag = "full", items = { new Item { label = "Z", next = new Item { label = "N" } } } }
        };

        [TestCase("bags")]
        [TestCase("bags.Array.data[1]")]
        [TestCase("bags.Array.data[1].items")]
        public void RevertListOfLists_WithAnEmptyFirstList_TakesEverythingBelowBack(string path)
        {
            PlaceBags(EmptyAndFullBag);
            EditBags(probe =>
            {
                probe.bags[1].items[0].label = "Z2";
                probe.bags[1].items[0].next.label = "N2";
            });

            RevertBagsExactly(path);
        }

        [Test]
        public void RevertListOfLists_WithAnEmptyFirstList_BringsAReplacedEntryBack()
        {
            PlaceBags(EmptyAndFullBag);
            EditBags(probe => probe.bags[1].items[0] = new Item { label = "other", next = new Item { label = "below" } });

            RevertBagsExactly("bags");
        }

        [Test]
        public void RevertListOfLists_WithAnEmptyFirstList_DropsANewList()
        {
            PlaceBags(EmptyAndFullBag);
            EditBags(probe => probe.bags.Add(new Bag { tag = "new", items = { new Item { label = "new" } } }));

            RevertBagsExactly("bags");
        }

        [Test]
        public void RevertListOfLists_ThatIsEmptyInThePrefab_Works()
        {
            PlaceBags(probe => { });
            EditBags(probe => probe.bags.AddRange(new[] { new Bag { tag = "new" }, new Bag { items = { new Item { label = "new" } } } }));

            RevertBagsExactly("bags");
        }

        [Test]
        public void RevertListOfLists_ThatIsEmptyInTheInstance_BringsTheObjectsBack()
        {
            PlaceBags(EmptyAndFullBag);
            EditBags(probe => probe.bags[1].items[0].next.label = "N2");
            EditBags(probe => probe.bags.Clear());

            RevertBagsExactly("bags");
        }

        [Test]
        public void RevertStruct_WithObjectsTwoLevelsDown_TakesEverythingBelowBack()
        {
            PlaceBags(probe => probe.shelf.bags = TwoBags());
            EditBags(probe =>
            {
                probe.shelf.bags[1].items[0].label = "Z2";
                probe.shelf.bags[1].items[0].next.label = "N2";
            });

            RevertBagsExactly("shelf");
        }

        /// <summary>After the revert the component is the same as in the prefab, and nothing is overridden.</summary>
        private void RevertBagsExactly(string path)
        {
            string before = BagsText();
            Done(Revert(_instance, path));

            CollectionAssert.IsEmpty(PathsAndValues(Overrides()));
            string after = BagsText();
            Assert.AreEqual(BagsText(PrefabUtility.GetCorrespondingObjectFromSource(Bags)), after);
            Undo.PerformUndo();
            Assert.AreEqual(before, BagsText());
            Undo.PerformRedo();
            Assert.AreEqual(after, BagsText());
        }

        private string BagsText(NexusBagProbe probe = null)
        {
            probe = probe ? probe : Bags;
            string Items(IEnumerable<Bag> bags) => string.Join(";", (bags ?? new Bag[0]).Select(bag =>
                bag.tag + ":" + string.Join(",", bag.items.Select(item => item.label + ">" + item.next?.label))));
            return Items(probe.bags) + "|" + Items(probe.shelf.bags);
        }

        [TestCase(4)]
        [TestCase(9)]
        public void RevertChain_WhoseLastObjectWasTakenOffAgainAndAgain_BringsAllBack(int times)
        {
            PlaceGraph(graph => graph.a = Chain(10));
            for (int length = 10; length > 10 - times; length--) EditGraph(graph => At(graph.a, length - 2).next = null);

            RevertChainExactly();
        }

        [TestCase(5)]
        [TestCase(9)]
        public void RevertChain_WhoseObjectsWereReplacedFromTheEnd_BringsAllBack(int from)
        {
            PlaceGraph(graph => graph.a = Chain(10));
            for (int i = from; i > 0; i--) EditGraph(graph => At(graph.a, i - 1).next = New("r" + i, At(graph.a, i).next));

            RevertChainExactly();
        }

        [Test]
        public void RevertChain_AfterTheSceneWasSavedAndOpened_BringsAllBack()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            PlaceGraph(graph => graph.a = Chain(8));
            for (int length = 8; length > 2; length--) EditGraph(graph => At(graph.a, length - 2).next = null);
            ReopenLevel();

            RevertChainExactly(8);
        }

        [TestCase(5)]
        [TestCase(7)]
        public void RevertTree_ThatWasEmptiedFromTheLeaves_BringsAllBack(int depth)
        {
            PlaceGraph(graph => graph.a = Tree(depth));
            for (int level = depth - 1; level >= 0; level--)
                EditGraph(graph =>
                {
                    Node node = graph.a;
                    for (int i = 0; i < level; i++) node = node.kids[0];
                    node.kids.Clear();
                });

            Done(Revert(_instance, "a"));

            CollectionAssert.IsEmpty(PathsAndValues(Overrides()));
            Node now = Graph.a;
            for (int level = depth; level > 0; level--, now = now.kids[0])
                CollectionAssert.AreEqual(new[] { "t" + (level - 1), "side" + level }, now.kids.Select(kid => kid.label));
        }

        private static Node Tree(int depth) =>
            depth == 0 ? New("t0") : New("t" + depth, null, Tree(depth - 1), New("side" + depth));

        private static Node Chain(int length)
        {
            Node first = null;
            while (length-- > 0) first = New("n" + length, first);
            return first;
        }

        private static Node At(Node node, int index)
        {
            while (index-- > 0) node = node.next;
            return node;
        }

        private void RevertChainExactly(int length = 10)
        {
            string before = ChainText();
            string[] overrides = PathsAndValues(Overrides());

            Done(Revert(_instance, "a"));

            CollectionAssert.IsEmpty(PathsAndValues(Overrides()));
            string after = ChainText();
            Assert.AreEqual(string.Join(",", Enumerable.Range(0, length).Select(i => "n" + i)), after);
            Undo.PerformUndo();
            Assert.AreEqual(before, ChainText());
            CollectionAssert.AreEqual(overrides, PathsAndValues(Overrides()));
            Undo.PerformRedo();
            Assert.AreEqual(after, ChainText());
        }

        private string ChainText()
        {
            var labels = new List<string>();
            for (Node node = Graph.a; node != null; node = node.next) labels.Add(node.label);
            return string.Join(",", labels);
        }
    }
}
