// EditMode tests: components whose own code computes a value from their objects, or changes another component.
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityMCP.Tests;
using Pair = UnityMCP.Tests.NexusCodeProbe.Pair;
using Settings = UnityMCP.Tests.NexusCodeProbe.Settings;

namespace UnityMCP.Editor.Tests
{
    public partial class PrefabOverrideTests
    {
        private const string OwnCode = "changed too: the component's own code sets it";

        private NexusCodeProbe Code => _instance.GetComponent<NexusCodeProbe>();

        [TearDown]
        public void StopCode() => NexusCodeProbe.Loaded = NexusCodeProbe.Saving = NexusCodeProbe.Validated = null;

        private static void Compute(NexusCodeProbe probe)
        {
            probe.count = probe.list.Count;
            probe.sum = probe.settings?.label + "/" + probe.settings?.next?.label;
        }

        [TestCase(true)]
        [TestCase(false)]
        public void RevertList_WithItsCountComputed_TakesBothBack(bool whenSaving)
        {
            PlaceCode(whenSaving);

            string message = RevertChangesOnly("list", "'count'");

            Assert.AreEqual(1, Code.list.Count);
            Assert.AreEqual(1, Code.count);
            Assert.AreEqual("mine/below2", Code.sum);
            Undo.PerformUndo();
            Assert.AreEqual(2, Code.list.Count);
            Assert.AreEqual(2, Code.count);
            StringAssert.DoesNotContain("'sum'", message);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void RevertObject_WithATextComputedFromIt_TakesBothBack(bool whenSaving)
        {
            PlaceCode(whenSaving);

            RevertChangesOnly("settings", "'sum'");

            Assert.AreEqual("default", Code.settings.label);
            Assert.AreEqual("default/below", Code.sum);
            Assert.AreEqual(2, Code.count);
        }

        [Test]
        public void RevertObject_WithNothingComputed_SaysNothingAboutIt()
        {
            PlaceCode(true);

            StringAssert.DoesNotContain(OwnCode, Done(Revert(_instance, "other"))["message"].ToString());

            Assert.AreEqual("other", Code.other.label);
        }

        [Test]
        public void RevertList_WhoseComponentChangesAnotherOne_IsRefused()
        {
            PlaceCode(true);
            NexusCodeProbe.Validated = probe =>
            {
                var shape = probe.GetComponent<NexusShapeProbe>();
                if (shape.enabled == (probe.list.Count == 1)) return;
                shape.enabled = !shape.enabled;
                PrefabUtility.RecordPrefabInstancePropertyModifications(shape);
            };
            var other = Code.GetComponent<NexusShapeProbe>();
            other.enabled = false;
            PrefabUtility.RecordPrefabInstancePropertyModifications(other);
            string[] before = PathsAndValues(Overrides());

            string message = Revert(_instance, "list").SelectToken("error.message")?.ToString();

            // Both components have this path, and only the one that is reverted may change it.
            StringAssert.StartsWith("Unity would change the override 'm_Enabled' together with 'list'", message);
            StringAssert.EndsWith("Nothing was changed.", message);
            Assert.AreEqual(2, Code.list.Count);
            Assert.IsFalse(other.enabled);
            CollectionAssert.AreEquivalent(before, PathsAndValues(Overrides()));
        }

        [Test]
        public void RevertObject_WhoseComponentMovesAnotherReference_IsRefused()
        {
            PlaceCode(true);
            NexusCodeProbe.Loaded = probe =>
            {
                if (probe.settings?.label == "default") probe.other = null;
            };

            string message = Revert(_instance, "settings").SelectToken("error.message")?.ToString();

            StringAssert.StartsWith("Unity would change the override 'other' together with 'settings'", message);
            Assert.AreEqual("mine", Code.settings.label);
            Assert.AreEqual("new other", Code.other.label);
        }

        [Test]
        public void RevertPlainList_BesideObjectsThatAreAlwaysNew_StaysUnitysOwnRevert()
        {
            PlaceCode(true);
            int budget = ManyObjects;
            NexusCodeProbe.Loaded = probe =>
            {
                if (probe.settings != null && budget-- > 0) probe.settings = new Settings { label = probe.settings.label, next = probe.settings.next };
            };

            Done(Revert(_instance, "pairs"));

            CollectionAssert.IsEmpty(Code.pairs);
            Assert.AreEqual("mine", Code.settings.label);
            Assert.Greater(budget, ManyObjects - 100, "objects were made in a loop");
        }

        /// <summary>An instance with every field overridden. Its code then computes two values from its objects.</summary>
        private void PlaceCode(bool whenSaving)
        {
            var original = new GameObject("Code", typeof(NexusShapeProbe));
            NexusCodeProbe probe = original.AddComponent<NexusCodeProbe>();
            probe.settings = new Settings { label = "default", next = new Settings { label = "below" } };
            probe.other = new Settings { label = "other" };
            probe.list.Add(new Settings { label = "first" });
            Compute(probe);
            SaveAndPlace(original);

            Code.settings.label = "mine";
            Code.settings.next.label = "below2";
            Code.other = new Settings { label = "new other" };
            Code.list.Add(new Settings { label = "second" });
            Code.pairs.Add(new Pair { label = "pair", numbers = new[] { 1 } });
            Compute(Code);
            EditorUtility.SetDirty(Code);
            PrefabUtility.RecordPrefabInstancePropertyModifications(Code);
            if (whenSaving) NexusCodeProbe.Saving = Compute;
            else NexusCodeProbe.Validated = Compute;
        }

        /// <summary>The path and the objects below it are reverted, one computed value is another one, and the rest is the same.</summary>
        private string RevertChangesOnly(string path, string computed)
        {
            string[] before = Column(Overrides(), "property_path");
            JObject result = Done(Revert(_instance, path));
            string message = result["message"].ToString();
            string[] after = Column(result, "property_path");

            CollectionAssert.IsEmpty(after.Except(before));
            CollectionAssert.DoesNotContain(after, path);
            CollectionAssert.IsEmpty(after.Where(item => item.StartsWith(path + ".")));
            StringAssert.Contains($"{computed} {OwnCode}", message);
            return message;
        }
    }
}
