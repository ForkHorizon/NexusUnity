// EditMode tests: revert one value that is stored under another path, or that Unity cannot revert alone.
using System;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityMCP.Tests;

namespace UnityMCP.Editor.Tests
{
    public partial class PrefabOverrideTests
    {
        [TestCase("shape.radius", false)]
        [TestCase("shape.radius", true)]
        [TestCase("shape.inner.radius", false)]
        [TestCase("shape.inner.radius", true)]
        public void RevertOneProperty_InsideAReference_KeepsTheOthers(string field, bool asListed)
        {
            NexusShapeProbe probe = BoardInstance();
            SetFloat(probe, field, 2);
            Change(probe, "shape.label", property => property.stringValue = "new");
            Change(probe, "plain", property => property.intValue = 9);
            string listed = Overrides()["property_modifications"].Single(row => row["value"].ToString() == "2")["property_path"].ToString();
            StringAssert.StartsWith("managedReferences[", listed);
            StringAssert.EndsWith("].radius", listed);

            JObject result = Done(Revert(_instance, asListed ? listed : field));

            Assert.AreEqual(1f, new SerializedObject(probe).FindProperty(field).floatValue);
            Assert.AreEqual("new", probe.shape.label);
            Assert.AreEqual(9, probe.plain);
            CollectionAssert.AreEquivalent(new[] { "new", "9" }, Column(result, "value"));

            Undo.PerformUndo();
            Assert.AreEqual(2f, new SerializedObject(probe).FindProperty(field).floatValue);
            CollectionAssert.AreEquivalent(new[] { "2", "new", "9" }, Column(Overrides(), "value"));
        }

        [Test]
        public void RevertOneProperty_OfTheWholeReference_TakesItsValuesBack()
        {
            NexusShapeProbe probe = BoardInstance();
            SetFloat(probe, "shape.radius", 2);
            SetFloat(probe, "shape.inner.radius", 3);
            Change(probe, "shape.inner.turn", property => property.quaternionValue = Quaternion.Euler(10, 200, 30));
            Change(probe, "shape.inner.marks", property => property.arraySize = 3);
            Change(probe, "plain", property => property.intValue = 9);

            CollectionAssert.AreEqual(new[] { "9" }, Column(Done(Revert(_instance, "shape")), "value"));

            Assert.AreEqual(1f, probe.shape.radius);
            Assert.AreEqual(1f, probe.shape.inner.radius);
            Assert.AreEqual(Quaternion.identity, probe.shape.inner.turn);
            CollectionAssert.AreEqual(new[] { 1 }, probe.shape.inner.marks);
            Assert.AreEqual(9, probe.plain);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void RevertOneProperty_OfAChangedReference_BringsTheObjectBack(bool replaced)
        {
            NexusShapeProbe probe = BoardInstance();
            Change(probe, "plain", property => property.intValue = 9);
            Change(probe, "shape", property =>
                property.managedReferenceValue = replaced ? new NexusShapeProbe.Shape { label = "other" } : null);

            Done(Revert(_instance, "shape"));

            Assert.AreEqual("circle", probe.shape.label);
            Assert.AreEqual(9, probe.plain);
        }

        [Test]
        public void RevertOneProperty_OfAnObjectThatNoFieldHolds_SaysWhatToRevert()
        {
            const string listed = "managedReferences[12345].radius";
            NexusShapeProbe probe = BoardInstance();
            Change(probe, "plain", property => property.intValue = 9);
            AddModification(probe, listed);

            string message = RefusedWithoutATrace(() => Revert(_instance, listed));

            StringAssert.StartsWith($"'{listed}' is stored as an override, but no field of NexusShapeProbe holds this object now.", message);
            StringAssert.DoesNotContain("revert without property_path", message);
        }

        [Test]
        public void RevertOneProperty_ThatUnityCannotRevert_ChangesNothing()
        {
            NexusShapeProbe probe = BoardInstance();
            Change(probe, "shapes", property =>
            {
                property.arraySize = 2;
                property.GetArrayElementAtIndex(1).managedReferenceValue = new NexusShapeProbe.Shape { label = "second" };
            });

            string message = RefusedWithoutATrace(() => Revert(_instance, "shapes.Array.data[1]"));

            Assert.AreEqual("Unity did not revert 'shapes.Array.data[1]' of NexusShapeProbe on 'Board'. It is still an override. Nothing was changed.", message);
            Assert.AreEqual("second", probe.shapes[1].label);
            Done(Revert(_instance, "shapes"));
            Assert.AreEqual(1, probe.shapes.Count);
        }

        [Test]
        public void RevertOneProperty_SizeOfAListInsideAReference_KeepsTheEntries()
        {
            NexusShapeProbe probe = BoardInstance();
            Change(probe, "shape.marks", property =>
            {
                property.arraySize = 2;
                property.GetArrayElementAtIndex(1).intValue = 7;
            });
            string listed = Column(Overrides(), "property_path").Single(path => path.EndsWith(".marks.Array.size"));

            foreach (string path in new[] { "shape.marks.Array.size", listed })
                StringAssert.StartsWith($"'{path}' is the size of a list, ", RefusedWithoutATrace(() => Revert(_instance, path)));

            Done(Revert(_instance, "shape.marks"));
            CollectionAssert.AreEqual(new[] { 1 }, probe.shape.marks);
        }

        [TestCase("x")]
        [TestCase("y")]
        [TestCase("z")]
        [TestCase("w")]
        public void RevertOneProperty_PartOfARotation_IsRefused(string part)
        {
            EnemyInstance();
            string path = "m_LocalRotation." + part;
            Change(Gun.transform, "m_LocalRotation", property => property.quaternionValue = Quaternion.Euler(10, 200, 30));

            string message = RefusedWithoutATrace(() => Revert(Gun, path));

            StringAssert.StartsWith($"'{path}' is one of the four parts of a rotation", message);
            StringAssert.Contains("Revert 'm_LocalRotation' to take back the whole rotation.", message);
            CollectionAssert.IsEmpty(Column(Done(Revert(Gun, "m_LocalRotation")), "property_path"));
            Assert.AreEqual(Quaternion.identity, Gun.transform.localRotation);
        }

        [Test]
        public void RevertOneProperty_PartOfARotationInsideAReference_IsRefused()
        {
            NexusShapeProbe probe = BoardInstance();
            Change(probe, "shape.turn", property => property.quaternionValue = Quaternion.Euler(0, 90, 0));

            StringAssert.Contains("Revert 'shape.turn' to take back the whole rotation.", RefusedWithoutATrace(() => Revert(_instance, "shape.turn.w")));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void Revert_ThatThrows_IsTakenBack(bool afterARevert)
        {
            EnemyInstance();
            SetTrigger(_instance);
            SetTrigger(Gun);
            new GameObject("Loot").transform.SetParent(_instance.transform, false);
            MethodInfo run = typeof(MCPServerMethods).GetMethod("RunAsOneUndoStep", BindingFlags.NonPublic | BindingFlags.Static);
            Action revert = () =>
            {
                if (afterARevert) PrefabUtility.RevertPrefabInstance(_instance, InteractionMode.UserAction);
                throw new InvalidOperationException("Unity's own text.");
            };

            string message = RefusedWithoutATrace(() =>
            {
                var thrown = Assert.Throws<TargetInvocationException>(() => run.Invoke(null, new object[] { revert }));
                return new JObject { ["error"] = new JObject { ["code"] = -32000, ["message"] = thrown.InnerException.Message } };
            });

            Assert.AreEqual("Unity's own text. Nothing was changed.", message);
        }

        private NexusShapeProbe BoardInstance()
        {
            var board = new GameObject("Board");
            var probe = board.AddComponent<NexusShapeProbe>();
            probe.shape = new NexusShapeProbe.Shape { label = "circle", inner = new NexusShapeProbe.Shape { label = "inner" } };
            probe.shapes.Add(new NexusShapeProbe.Shape { label = "first" });
            SaveAndPlace(board);
            return _instance.GetComponent<NexusShapeProbe>();
        }

        /// <summary>Stores an override that belongs to no field.</summary>
        private void AddModification(Component owner, string path)
        {
            var added = new PropertyModification
            {
                target = PrefabUtility.GetCorrespondingObjectFromSource(owner), propertyPath = path, value = "1"
            };
            PrefabUtility.SetPropertyModifications(owner, PrefabUtility.GetPropertyModifications(owner).Append(added).ToArray());
            CollectionAssert.Contains(Column(Overrides(), "property_path"), path, "precondition: Unity keeps an override without a field");
        }

        private static void SetFloat(Component owner, string path, float value) =>
            Change(owner, path, property => property.floatValue = value);

        /// <summary>The text of a refused call on _instance, which left no value, no override and no Undo step behind.</summary>
        private string RefusedWithoutATrace(Func<JObject> call)
        {
            var step = new GameObject("Step before");
            try
            {
                Undo.IncrementCurrentGroup();
                Undo.RecordObject(step, "Step before");
                step.SetActive(false);
                Undo.FlushUndoRecordObjects();
                string before = State();

                string message = call().SelectToken("error.message")?.ToString();

                StringAssert.EndsWith("Nothing was changed.", message);
                Assert.AreEqual(before, State());
                Undo.PerformUndo();
                Assert.IsTrue(step.activeSelf, "the refused call left an Undo step behind");
                Assert.AreEqual(before, State());
                return message;
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(step);
            }
        }

        private string State() => Overrides() + string.Join("\n",
            _instance.GetComponentsInChildren<Component>(true).Select(component => EditorJsonUtility.ToJson(component)));
    }
}
