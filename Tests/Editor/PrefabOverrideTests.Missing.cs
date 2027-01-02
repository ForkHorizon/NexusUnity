// EditMode tests: a revert that loses nothing works beside overrides on something that is missing.
using System;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Serialization;
using UnityMCP.Tests;
using static UnityMCP.Tests.NexusGraphProbe;
using Object = UnityEngine.Object;

namespace UnityMCP.Editor.Tests
{
    public partial class PrefabOverrideTests
    {
        private NexusBagProbe Bags => _instance.GetComponent<NexusBagProbe>();

        [TestCase("script")]
        [TestCase("asset")]
        [TestCase("object")]
        [TestCase("prefab")]
        public void RevertLink_WithNothingBelow_BesideSomethingMissing_Works(string missing)
        {
            OpenBrokenLevel(missing);
            // This is also the way out that the error names.
            StringAssert.Contains("reverting their values one by one before this works too",
                Revert(_instance, "a").SelectToken("error.message")?.ToString());
            Done(Revert(_instance, "a.kids.Array.data[0].label"));

            RevertLeavesTheRestAsStored("a", row => row.Contains("value: A2"));

            Assert.AreEqual("A", Graph.a.label);
        }

        [TestCase("script")]
        [TestCase("asset")]
        [TestCase("object")]
        [TestCase("prefab")]
        public void RevertAnotherLink_BesideSomethingMissing_Works(string missing)
        {
            OpenBrokenLevel(missing);
            EditGraph(graph => graph.b.label = "B2");

            RevertLeavesTheRestAsStored("b", row => row.Contains("value: B2"));

            Assert.AreEqual("B", Graph.b.label);
            Assert.AreEqual("K2", Graph.a.kids[0].label);
        }

        [Test]
        public void RevertField_WithANewObject_BesideSomethingMissing_Works()
        {
            PlaceItems(probe => probe.b = null);
            EditBags(probe =>
            {
                probe.target = AssetDatabase.LoadAssetAtPath<PhysicsMaterial>(MaterialFile);
                probe.a.label = "A2";
                probe.b = new NexusBagProbe.Item { label = "new" };
            });
            ReopenLevel(() =>
            {
                AssetDatabase.DeleteAsset(MaterialFile);
                AddRowToLevel("123456789", "0123456789abcdef0123456789abcdef");
            });
            string id = IdOf(Bags, Bags.b);

            RevertLeavesTheRestAsStored("b", row => row.Contains(id));

            Assert.IsNull(Bags.b);
        }

        [Test]
        public void RevertField_WithAnotherObject_BesideSomethingMissing_Works()
        {
            PlaceItems();
            EditBags(probe =>
            {
                probe.target = AssetDatabase.LoadAssetAtPath<PhysicsMaterial>(MaterialFile);
                probe.b = new NexusBagProbe.Item { label = "other" };
            });
            ReopenLevel(() => AssetDatabase.DeleteAsset(MaterialFile));
            string id = IdOf(Bags, Bags.b);

            RevertLeavesTheRestAsStored("b", row => row.Contains(id));

            Assert.AreEqual("B", Bags.b.label);
        }

        /// <summary>Unity itself leaves the values of the new entry behind, so this revert would need what destroys the other rows.</summary>
        [Test]
        public void RevertList_WithANewEntry_BesideSomethingMissing_KeepsThemAsStored()
        {
            OpenBrokenLevel("object");
            EditGraph(graph => graph.list.Add(New("new")));
            string[] before = StoredOverrides();

            StringAssert.Contains("is missing now: 'gone'. Objects further below 'list'", RefusedWithoutATrace(() => Revert(_instance, "list")));

            CollectionAssert.AreEqual(before, StoredOverrides());
        }

        [Test]
        public void RevertLink_ToAnObjectWithAMissingAsset_Works()
        {
            PlaceItems();
            EditBags(probe =>
            {
                probe.a.target = AssetDatabase.LoadAssetAtPath<PhysicsMaterial>(MaterialFile);
                probe.b.label = "B2";
            });
            ReopenLevel(() => AssetDatabase.DeleteAsset(MaterialFile));

            RevertLeavesTheRestAsStored("a", row => row.Contains("].target"));
        }

        [Test]
        public void RevertLink_WithTheMissingAssetFurtherBelow_Works()
        {
            PlaceItems();
            EditBags(probe =>
            {
                probe.a.label = "A2";
                probe.a.next.target = AssetDatabase.LoadAssetAtPath<PhysicsMaterial>(MaterialFile);
                probe.b.label = "B2";
            });
            ReopenLevel(() => AssetDatabase.DeleteAsset(MaterialFile));

            RevertLeavesTheRestAsStored("a", row => row.Contains("].target") || row.Contains("value: A2"));
        }

        [Test]
        public void RevertLink_BesideALinkToADestroyedObject_KeepsItAsStored()
        {
            PlaceItems();
            var far = new GameObject("Far");
            EditBags(probe =>
            {
                probe.a.label = "A2";
                probe.target = far;
            });
            EditorSceneManager.SaveScene(_instance.scene, SceneFile);
            Object.DestroyImmediate(far);

            RevertLeavesTheRestAsStored("a", row => row.Contains("value: A2"));
            EditBags(probe => probe.a.next.label = "N2");
            string[] before = StoredOverrides();

            StringAssert.Contains("is missing now: 'target'", RefusedWithoutATrace(() => Revert(_instance, "a")));

            CollectionAssert.AreEqual(before, StoredOverrides());
        }

        [Test]
        public void RevertLink_BesideSomethingMissing_KeepsAChangeThatUnityWasNotToldAbout()
        {
            OpenBrokenLevel("asset");
            _instance.GetComponent<NexusShapeProbe>().plain = 7;

            StringAssert.Contains("is missing now: 'm_Material'", Revert(_instance, "a").SelectToken("error.message")?.ToString());

            Assert.AreEqual(7, _instance.GetComponent<NexusShapeProbe>().plain);
            Done(Revert(_instance, "a.kids.Array.data[0].label"));
            _instance.GetComponent<NexusShapeProbe>().plain = 7;

            Done(Revert(_instance, "a"));

            Assert.AreEqual(7, _instance.GetComponent<NexusShapeProbe>().plain);
            string[] after = StoredOverrides();
            Assert.AreEqual(1, after.Count(row => row.Contains("propertyPath: plain")));
            Assert.AreEqual(1, after.Count(row => row.Contains("propertyPath: m_Material") && row.Contains("guid: ")
                && !row.Contains("objectReference: {fileID: 0}")));
        }

        [Test]
        public void UndoOfARevert_KeepsAChangeThatUnityWasNotToldAbout()
        {
            PlaceItems();
            EditBags(probe => probe.a.label = "A2");
            EditBags(probe => probe.a.next.label = "N2");
            _instance.transform.localScale = new Vector3(2, 1, 1);

            Done(Revert(_instance, "a"));
            Undo.PerformUndo();

            Assert.AreEqual("N2", Bags.a.next.label);
            Assert.AreEqual(2, _instance.transform.localScale.x);
        }

        private static string IdOf(Object owner, object held) =>
            ManagedReferenceUtility.GetManagedReferenceIdForObject(owner, held).ToString();

        /// <summary>Exactly these rows are gone from the scene file, and every other row is the same text in the same place.</summary>
        private void RevertLeavesTheRestAsStored(string path, Func<string, bool> gone)
        {
            string[] before = StoredOverrides();
            Assert.IsTrue(before.Any(gone), "precondition: something is overridden");

            Done(Revert(_instance, path));

            string[] after = StoredOverrides();
            CollectionAssert.AreEqual(before.Where(row => !gone(row)), after);
            Undo.PerformUndo();
            CollectionAssert.AreEqual(before, StoredOverrides());
            Undo.PerformRedo();
            CollectionAssert.AreEqual(after, StoredOverrides());
        }

        private void PlaceItems(Action<NexusBagProbe> more = null)
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            AssetDatabase.CreateAsset(new PhysicsMaterial(), MaterialFile);
            PlaceBags(probe =>
            {
                probe.a = new NexusBagProbe.Item { label = "A", next = new NexusBagProbe.Item { label = "N" } };
                probe.b = new NexusBagProbe.Item { label = "B" };
                more?.Invoke(probe);
            });
        }

        private void PlaceBags(Action<NexusBagProbe> fill)
        {
            var original = new GameObject("Bags");
            fill(original.AddComponent<NexusBagProbe>());
            SaveAndPlace(original);
        }

        private void EditBags(Action<NexusBagProbe> edit)
        {
            edit(Bags);
            EditorUtility.SetDirty(Bags);
            PrefabUtility.RecordPrefabInstancePropertyModifications(Bags);
        }

        /// <summary>Saves the scene, closes it, does something to the files and opens it again.</summary>
        private void ReopenLevel(Action whileClosed = null)
        {
            string name = _instance.name;
            EditorSceneManager.MarkSceneDirty(_instance.scene);
            EditorSceneManager.SaveScene(_instance.scene, SceneFile);
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            whileClosed?.Invoke();
            EditorSceneManager.OpenScene(SceneFile);
            _instance = GameObject.Find(name);
        }
    }
}
