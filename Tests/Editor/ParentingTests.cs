// EditMode tests: a new object takes the layer of its parent, and nothing else of it.
using System;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace UnityMCP.Editor.Tests
{
    public class ParentingTests
    {
        private const string Prefix = "NexusParentingTests";
        private const int DefaultLayer = 0;
        private const int UILayer = 5;

        private GameObject _parent;

        [SetUp]
        public void SetUp()
        {
            MCPServerMethods.Init();
            _parent = new GameObject(Prefix) { layer = UILayer };
        }

        [TearDown]
        public void TearDown()
        {
            if (_parent != null) UnityEngine.Object.DestroyImmediate(_parent);
        }

        [TestCase("create_game_object")]
        [TestCase("create_primitive")]
        [TestCase("create_hierarchy")]
        public void CreateUnderParent_TakesItsLayer(string method)
        {
            _parent.tag = "Player";
            _parent.isStatic = true;

            Create(method, "Child", _parent);

            GameObject child = OnlyChild(_parent);
            Assert.AreEqual(UILayer, child.layer);
            Assert.AreEqual("Untagged", child.tag);
            Assert.IsFalse(child.isStatic);

            _parent.layer = DefaultLayer;
            Assert.AreEqual(UILayer, child.layer, "the layer is copied once");
        }

        [Test]
        public void CreateHierarchy_TakesTheLayerOnEveryLevel()
        {
            var leaf = new JObject { ["name"] = "Leaf" };
            var middle = new JObject { ["name"] = "Middle", ["components"] = new JArray("BoxCollider"), ["children"] = new JArray(leaf) };
            var tree = new JObject { ["name"] = "Top", ["children"] = new JArray(middle) };

            Call("create_hierarchy", new JObject { ["tree"] = tree, ["parent_id"] = _parent.GetRawId() });

            GameObject top = OnlyChild(_parent);
            GameObject between = OnlyChild(top);
            GameObject last = OnlyChild(between);
            Assert.AreEqual(new[] { "Top", "Middle", "Leaf" }, new[] { top.name, between.name, last.name });
            Assert.AreEqual(new[] { UILayer, UILayer, UILayer }, new[] { top.layer, between.layer, last.layer });
            Assert.IsNotNull(between.GetComponent<BoxCollider>());
        }

        [Test]
        public void CreateUnderAnInactiveRectTransform_TakesItsLayer()
        {
            _parent.AddComponent<RectTransform>();
            _parent.SetActive(false);

            Create("create_game_object", "Child", _parent);

            Assert.AreEqual(UILayer, OnlyChild(_parent).layer);
        }

        [Test]
        public void CreateUnderAPrefabInstance_TakesItsLayer()
        {
            string folderName = Prefix + "_" + Guid.NewGuid().ToString("N");
            string folder = "Assets/" + folderName;
            AssetDatabase.CreateFolder("Assets", folderName);
            var source = new GameObject(Prefix + "_Source");
            GameObject instance = null;
            try
            {
                new GameObject("Inner") { layer = UILayer }.transform.SetParent(source.transform);
                GameObject prefab = PrefabUtility.SaveAsPrefabAsset(source, folder + "/Panel.prefab");
                instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
                GameObject inner = OnlyChild(instance);
                Assert.IsTrue(PrefabUtility.IsPartOfPrefabInstance(inner));

                Create("create_game_object", "Child", inner);

                Assert.AreEqual(UILayer, OnlyChild(inner).layer);
            }
            finally
            {
                if (instance != null) UnityEngine.Object.DestroyImmediate(instance);
                UnityEngine.Object.DestroyImmediate(source);
                AssetDatabase.DeleteAsset(folder);
            }
        }

        [TestCase("create_game_object")]
        [TestCase("create_primitive")]
        [TestCase("create_hierarchy")]
        public void CreateUnderParent_OneUndoRemovesIt(string method)
        {
            Undo.IncrementCurrentGroup();
            Create(method, "Child", _parent);
            Assert.AreEqual(1, _parent.transform.childCount);

            Undo.PerformUndo();

            Assert.IsTrue(_parent != null, "the parent must still exist");
            Assert.AreEqual(0, _parent.transform.childCount);
        }

        [TestCase("create_game_object")]
        [TestCase("create_primitive")]
        [TestCase("create_hierarchy")]
        public void CreateWithoutParent_StaysOnDefault(string method)
        {
            string name = Prefix + "_Root_" + method;
            try
            {
                Create(method, name, null);

                GameObject[] made = RootsNamed(name);
                Assert.AreEqual(1, made.Length);
                Assert.AreEqual(DefaultLayer, made[0].layer);
            }
            finally
            {
                foreach (GameObject root in RootsNamed(name)) UnityEngine.Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void SetParent_KeepsTheLayer()
        {
            var moved = new GameObject(Prefix + "_Moved");
            try
            {
                Call("set_parent", new JObject { ["instance_id"] = moved.GetRawId(), ["parent_id"] = _parent.GetRawId() });

                Assert.AreSame(_parent.transform, moved.transform.parent);
                Assert.AreEqual(DefaultLayer, moved.layer);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(moved);
            }
        }

        private static void Create(string method, string name, GameObject parent)
        {
            var parameters = new JObject();
            if (method == "create_hierarchy") parameters["tree"] = new JObject { ["name"] = name };
            else parameters["name"] = name;
            if (method == "create_primitive") parameters["primitive_type"] = "Cube";
            if (parent != null) parameters["parent_id"] = parent.GetRawId();
            Call(method, parameters);
        }

        private static void Call(string method, JObject parameters)
        {
            var request = new JObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = method, ["params"] = parameters };
            JObject response = JObject.Parse(MCPServerMethods.ProcessJsonRpc(request.ToString(Formatting.None)));
            Assert.AreEqual("Success", (string)response.SelectToken("result.status"), response.ToString(Formatting.None));
        }

        private static GameObject OnlyChild(GameObject parent)
        {
            Assert.AreEqual(1, parent.transform.childCount, "children of " + parent.name);
            return parent.transform.GetChild(0).gameObject;
        }

        private static GameObject[] RootsNamed(string name)
        {
            return SceneManager.GetActiveScene().GetRootGameObjects().Where(root => root.name == name).ToArray();
        }
    }
}
