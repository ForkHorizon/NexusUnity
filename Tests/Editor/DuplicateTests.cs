// EditMode tests: duplicate_object with names makes one copy per name, after the source, as one Undo step.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace UnityMCP.Editor.Tests
{
    public class DuplicateTests
    {
        private const string Prefix = "NexusDuplicateTests_";

        private GameObject _shop;
        private GameObject _row;

        [SetUp]
        public void SetUp()
        {
            MCPServerMethods.Init();
            _shop = new GameObject("Shop");
            Child(_shop, "Title");
            _row = Child(_shop, "Row 1");
            Child(_shop, "Footer");
        }

        // Before the feature existed a call left a copy with the name of its source, so look for the prefix.
        [TearDown]
        public void TearDown()
        {
            if (_shop != null) UnityEngine.Object.DestroyImmediate(_shop);
            foreach (GameObject root in OwnRoots(SceneManager.GetActiveScene())) UnityEngine.Object.DestroyImmediate(root);
        }

        [Test]
        public void Duplicate_Names_CreatesOneCopyPerName()
        {
            JObject result = Result(Duplicate(_row, "Row 2", "Row 3", "Row 3"));

            CollectionAssert.AreEqual(new[] { "Title", "Row 1", "Row 2", "Row 3", "Row 3", "Footer" }, ChildNames(_shop));
            Assert.AreEqual("Success", (string)result["status"]);
            var objects = (JArray)result["objects"];
            Assert.AreEqual(3, objects.Count);
            for (int i = 0; i < objects.Count; i++)
            {
                GameObject copy = _shop.transform.GetChild(2 + i).gameObject;
                AssertNames(copy, objects[i]);
                Assert.AreEqual("Shop/" + copy.name, (string)objects[i]["path"]);
            }

            GameObject first = _shop.transform.GetChild(2).gameObject;
            AssertNames(first, result);
            Assert.AreSame(first, Selection.activeGameObject);
            Assert.IsFalse(result.ContainsKey("prefab_link"), result.ToString());
        }

        [Test]
        public void Duplicate_Names_PlacesCopiesAfterSource()
        {
            Result(Duplicate(_row, "Row 2", "Row 3"));
            CollectionAssert.AreEqual(new[] { "Title", "Row 1", "Row 2", "Row 3", "Footer" }, ChildNames(_shop));

            new GameObject(Prefix + "A");
            var source = new GameObject(Prefix + "B");
            new GameObject(Prefix + "C");
            Result(Duplicate(source, Prefix + "B2", Prefix + "B3"));
            CollectionAssert.AreEqual(
                new[] { "A", "B", "B2", "B3", "C" }.Select(name => Prefix + name),
                OwnRoots(SceneManager.GetActiveScene()).Select(root => root.name));
        }

        [Test]
        public void Duplicate_RootOfAnotherScene_StaysInItsScene()
        {
            Scene other = EditorSceneManager.NewPreviewScene();
            try
            {
                var source = new GameObject(Prefix + "A");
                var last = new GameObject(Prefix + "B");
                SceneManager.MoveGameObjectToScene(source, other);
                SceneManager.MoveGameObjectToScene(last, other);
                int activeRoots = SceneManager.GetActiveScene().rootCount;

                Result(Duplicate(source, Prefix + "A2", Prefix + "A3"));

                CollectionAssert.AreEqual(
                    new[] { "A", "A2", "A3", "B" }.Select(name => Prefix + name),
                    OwnRoots(other).Select(root => root.name));
                Assert.AreEqual(activeRoots, SceneManager.GetActiveScene().rootCount);
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(other);
            }
        }

        [Test]
        public void Duplicate_WithoutNames_IsUnchanged()
        {
            foreach (bool sendNull in new[] { false, true })
            {
                JObject parameters = Target(_row);
                if (sendNull) parameters["names"] = JValue.CreateNull();
                int before = _shop.transform.childCount;

                JObject result = Result(Call("duplicate_object", parameters));

                Assert.AreEqual(before + 1, _shop.transform.childCount);
                GameObject copy = _shop.transform.GetChild(before).gameObject;
                Assert.AreEqual("Row 1", copy.name);
                AssertNames(copy, result);
                Assert.AreSame(copy, Selection.activeGameObject);
                Assert.IsFalse(result.ContainsKey("objects"), result.ToString());
                Assert.IsFalse(result.ContainsKey("prefab_link"), result.ToString());
            }
        }

        [TestCase("[]", "names needs at least one non-empty name. Nothing was changed.")]
        [TestCase("[\"Row 2\", \" \"]", "Entry 2 of names is empty or not a text. Nothing was changed.")]
        [TestCase("[\"Row 2\", null]", "Entry 2 of names is empty or not a text. Nothing was changed.")]
        [TestCase("[\"Row 2\", 3]", "Entry 2 of names is empty or not a text. Nothing was changed.")]
        [TestCase("[\"Row 2\", [\"Row 3\"]]", "Entry 2 of names is empty or not a text. Nothing was changed.")]
        [TestCase("\"Row 2\"", "names must be a list of texts. Nothing was changed.")]
        [TestCase("true", "names must be a list of texts. Nothing was changed.")]
        [TestCase("{}", "names must be a list of texts. Nothing was changed.")]
        public void Duplicate_EmptyName_Fails(string names, string message)
        {
            JObject parameters = Target(_row);
            parameters["names"] = JToken.Parse(names);

            AssertFails(message, Call("duplicate_object", parameters));
            Assert.AreEqual(3, _shop.transform.childCount);
        }

        [Test]
        public void Duplicate_NameLikeADate_IsNeverChanged()
        {
            const string Name = "2026-12-24T15:02:11Z";
            string request = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"duplicate_object\",\"params\":{\"instance_id\":"
                + _row.GetRawId() + ",\"names\":[\"Row 2\",\"" + Name + "\"]}}";

            JObject response = JObject.Parse(MCPServerMethods.ProcessJsonRpc(request));

            if (response["error"] != null)
            {
                StringAssert.Contains("date and time", (string)response["error"]["message"]);
                Assert.AreEqual(3, _shop.transform.childCount);
                return;
            }

            CollectionAssert.AreEqual(new[] { "Title", "Row 1", "Row 2", Name, "Footer" }, ChildNames(_shop));
        }

        [Test]
        public void Duplicate_TooManyNames_Fails()
        {
            string[] names = Enumerable.Range(1, 101).Select(number => "Copy " + number).ToArray();

            AssertFails("names takes at most 100 entries, this call has 101. Nothing was changed.", Duplicate(_row, names));
            Assert.AreEqual(3, _shop.transform.childCount);

            Result(Duplicate(_row, names.Take(100).ToArray()));
            Assert.AreEqual(103, _shop.transform.childCount);
        }

        [Test]
        public void Duplicate_PrefabInstance_ReportsLostLink()
        {
            WithPrefab(prefab =>
            {
                var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, _shop.transform);
                JObject result = Result(Duplicate(instance, "Plain"));
                Assert.AreEqual("lost", (string)result["prefab_link"]);
                Assert.IsFalse(PrefabUtility.IsPartOfPrefabInstance(_shop.transform.Find("Plain").gameObject));

                PrefabUtility.InstantiatePrefab(prefab, _row.transform);
                Assert.AreEqual("lost", (string)Result(Duplicate(_row, "Row 2"))["prefab_link"]);
            });
        }

        [Test]
        public void Duplicate_InsideAPrefabInstance_KeepsTheOrder()
        {
            WithPrefab(prefab =>
            {
                var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, _shop.transform);

                Result(Duplicate(instance.transform.GetChild(0).gameObject, "One 2", "One 3"));

                CollectionAssert.AreEqual(new[] { "One", "One 2", "One 3", "Two" }, ChildNames(instance));
            });
        }

        [Test]
        public void Duplicate_PrefabFile_Fails()
        {
            WithPrefab(prefab =>
            {
                int roots = SceneManager.GetActiveScene().rootCount;

                AssertFails(
                    $"'{prefab.name}' is part of an asset file, not of a scene. Use instantiate_prefab. Nothing was changed.",
                    Duplicate(prefab, Prefix + "Copy"));

                Assert.AreEqual(roots, SceneManager.GetActiveScene().rootCount);
            });
        }

        [Test]
        public void Duplicate_RootOfTheOpenPrefab_Fails()
        {
            WithPrefab(prefab =>
            {
                Call("open_prefab_stage", new JObject { ["path"] = AssetDatabase.GetAssetPath(prefab) });
                PrefabStage stage = PrefabStageUtility.GetCurrentPrefabStage();
                if (stage == null) Assert.Ignore("Prefab Mode does not open in this Editor (batch mode).");
                try
                {
                    GameObject root = stage.prefabContentsRoot;
                    int roots = stage.scene.rootCount;

                    AssertFails(
                        $"'{root.name}' is the root of the open prefab, and a prefab has only one root. Nothing was changed.",
                        Duplicate(root, Prefix + "Copy"));

                    Assert.AreEqual(roots, stage.scene.rootCount);
                }
                finally
                {
                    stage.ClearDirtiness();
                    StageUtility.GoToMainStage();
                }
            });
        }

        [Test]
        public void Duplicate_IsOneUndoStep()
        {
            GameObject footer = _shop.transform.Find("Footer").gameObject;
            Result(Call("create_game_object", new JObject { ["name"] = Prefix + "Before" }));
            Result(Call("set_active", new JObject { ["instance_id"] = footer.GetRawId(), ["active"] = false }));
            Result(Duplicate(_row, "Row 2", "Row 3"));
            Result(Call("create_game_object", new JObject { ["name"] = Prefix + "After" }));

            Undo.PerformUndo();
            CollectionAssert.AreEqual(new[] { Prefix + "Before" }, OwnRoots(SceneManager.GetActiveScene()).Select(root => root.name));
            CollectionAssert.AreEqual(new[] { "Title", "Row 1", "Row 2", "Row 3", "Footer" }, ChildNames(_shop));

            Undo.PerformUndo();
            CollectionAssert.AreEqual(new[] { Prefix + "Before" }, OwnRoots(SceneManager.GetActiveScene()).Select(root => root.name));
            CollectionAssert.AreEqual(new[] { "Title", "Row 1", "Footer" }, ChildNames(_shop));
            Assert.IsFalse(footer.activeSelf);
        }

        [UnityTest]
        public IEnumerator Duplicate_UndoRightAfter_RemovesTheCopies()
        {
            Undo.IncrementCurrentGroup();
            Result(Duplicate(_row, "Row 2", "Row 3"));
            CollectionAssert.AreEqual(new[] { "Title", "Row 1", "Row 2", "Row 3", "Footer" }, ChildNames(_shop));
            yield return null; // the Editor stores the selection between two calls
            yield return null;

            Undo.PerformUndo();

            CollectionAssert.AreEqual(new[] { "Title", "Row 1", "Footer" }, ChildNames(_shop));
        }

        [Test]
        public void Duplicate_RevertToAnEarlierGroup_RemovesTheCopies()
        {
            GameObject footer = _shop.transform.Find("Footer").gameObject;
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Result(Call("set_active", new JObject { ["instance_id"] = footer.GetRawId(), ["active"] = false }));
            Result(Duplicate(_row, "Row 2", "Row 3"));
            CollectionAssert.AreEqual(new[] { "Title", "Row 1", "Row 2", "Row 3", "Footer" }, ChildNames(_shop));

            Undo.RevertAllDownToGroup(group);

            CollectionAssert.AreEqual(new[] { "Title", "Row 1", "Footer" }, ChildNames(_shop));
            Assert.IsTrue(footer.activeSelf);
        }

        private static GameObject Child(GameObject parent, string name)
        {
            var child = new GameObject(name);
            child.transform.SetParent(parent.transform);
            return child;
        }

        private static IEnumerable<string> ChildNames(GameObject parent) =>
            parent.transform.Cast<Transform>().Select(child => child.name).ToArray();

        private static GameObject[] OwnRoots(Scene scene) =>
            scene.GetRootGameObjects().Where(root => root.name.StartsWith(Prefix, StringComparison.Ordinal)).ToArray();

        // A prefab with the children One and Two, in a folder that is deleted again.
        private static void WithPrefab(Action<GameObject> test)
        {
            string folder = AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets", Prefix + Guid.NewGuid().ToString("N")));
            try
            {
                var source = new GameObject(Prefix + "Prefab");
                Child(source, "One");
                Child(source, "Two");
                GameObject prefab = PrefabUtility.SaveAsPrefabAsset(source, folder + "/" + Prefix + "Prefab.prefab");
                UnityEngine.Object.DestroyImmediate(source);
                test(prefab);
            }
            finally
            {
                AssetDatabase.DeleteAsset(folder);
            }
        }

        private static JObject Target(GameObject source) => new JObject { ["instance_id"] = source.GetRawId() };

        private static JObject Duplicate(GameObject source, params string[] names)
        {
            JObject parameters = Target(source);
            parameters["names"] = new JArray(names);
            return Call("duplicate_object", parameters);
        }

        private static JObject Call(string method, JObject parameters)
        {
            var request = new JObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = method, ["params"] = parameters };
            return JObject.Parse(MCPServerMethods.ProcessJsonRpc(request.ToString(Formatting.None)));
        }

        private static JObject Result(JObject response)
        {
            Assert.IsNull(response["error"], response.ToString());
            return (JObject)response["result"];
        }

        private static void AssertNames(GameObject expected, JToken entry)
        {
            Assert.AreEqual(expected.name, (string)entry["name"]);
            Assert.AreEqual(expected.GetRawId(), (long)entry["instance_id"]);
        }

        private static void AssertFails(string message, JObject response)
        {
            Assert.IsNotNull(response["error"], response.ToString());
            Assert.AreEqual(message, (string)response["error"]["message"]);
            Assert.AreEqual(-32000, (int)response["error"]["code"]);
        }
    }
}
