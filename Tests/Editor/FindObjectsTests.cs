using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityMCP.Editor.Capture;

namespace UnityMCP.Editor.Tests
{
    public class FindObjectsTests
    {
        [SetUp]
        public void SetUp()
        {
            MCPServerMethods.Init();
        }

        [Test]
        public void FindObjectsMatchesValidRegexPattern()
        {
            var go = new GameObject("RegexObject123");
            try
            {
                JObject result = RpcResult("find_objects", new JObject { ["name"] = "^RegexObject\\d+$" });
                JArray objects = (JArray)result["objects"];
                Assert.IsNotNull(objects);
                Assert.IsTrue(objects.Any(o => o["name"]?.ToString() == "RegexObject123"));
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void FindObjectsHandlesInvalidRegexAndPerformsLiteralSearch()
        {
            var go = new GameObject("TestObject (1)");
            try
            {
                JObject result = RpcResult("find_objects", new JObject { ["name"] = "TestObject (1)" });
                JArray objects = (JArray)result["objects"];
                Assert.IsNotNull(objects);
                Assert.IsTrue(objects.Any(o => o["name"]?.ToString() == "TestObject (1)"));
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        private static JObject RpcResult(string method, JObject parameters = null)
        {
            var request = new JObject
            {
                ["jsonrpc"] = "2.0",
                ["method"] = method,
                ["params"] = parameters ?? new JObject(),
                ["id"] = 1
            };

            JObject response = JObject.Parse(MCPServerMethods.ProcessJsonRpc(request.ToString(Formatting.None)));
            Assert.IsNull(response["error"], response.ToString(Formatting.None));
            return (JObject)response["result"];
        }

        [Test]
        public void FindByPath_InactiveObject_IsFound()
        {
            GameObject root = NewRoot();
            try
            {
                GameObject child = AddChild(root, "Shop", active: false);
                JObject data = FoundByPath(root.name + "/Shop");
                AssertFound(data, child, root.name + "/Shop");
                Assert.AreEqual(JTokenType.Boolean, data["active"]?.Type);
                Assert.IsFalse((bool)data["active"]);
                Assert.IsNotNull(data["transform"]);
                Assert.IsNotNull(data["components"]);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void FindByPath_ChildOfInactiveParent_IsFound()
        {
            GameObject root = NewRoot();
            try
            {
                GameObject row = AddChild(AddChild(root, "Shop", active: false), "Row");
                Assert.IsTrue(row.activeSelf);
                JObject data = FoundByPath(root.name + "/Shop/Row");
                AssertFound(data, row, root.name + "/Shop/Row");
                Assert.AreEqual("False", data["active"]?.ToString());
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void FindByPath_LeadingSlash_IsAccepted()
        {
            GameObject root = NewRoot();
            try
            {
                string childName = "Shop" + root.name;
                GameObject child = AddChild(root, childName, active: false);
                AssertFound(FoundByPath("/" + root.name + "/" + childName), child, root.name + "/" + childName);
                string error = PathError("/" + childName);
                StringAssert.StartsWith($"No object at '/{childName}' in the open scenes. The scene roots are: ", error);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void FindByPath_ActiveObject_HasPathAndNoActiveField()
        {
            GameObject root = NewRoot();
            try
            {
                GameObject child = AddChild(root, "Shop");
                JObject data = FoundByPath(root.name + "/Shop");
                AssertFound(data, child, root.name + "/Shop");
                Assert.IsNull(data["active"]);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void FindByPath_EndOfPath_StillMatches()
        {
            GameObject root = NewRoot();
            try
            {
                string panelName = "panel" + root.name;
                string rowName = "row" + root.name;
                GameObject row = AddChild(AddChild(root, panelName), rowName);
                string fullPath = $"{root.name}/{panelName}/{rowName}";
                AssertFound(FoundByPath(rowName), row, fullPath);
                AssertFound(FoundByPath(panelName + "/" + rowName), row, fullPath);
                string middle = panelName.Substring(2) + "/" + rowName;
                StringAssert.StartsWith($"No object at '{middle}' in the open scenes.", PathError(middle));
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void FindByPath_FullPathWinsOverTheEndOfAPath()
        {
            GameObject root = NewRoot();
            GameObject other = NewRoot();
            try
            {
                AddChild(other, root.name);
                AssertFound(FoundByPath(root.name), root, root.name);
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(other);
            }
        }

        [Test]
        public void FindByPath_Missing_ErrorNamesDeepestParentAndChildren()
        {
            GameObject root = NewRoot();
            try
            {
                string shopPath = root.name + "/Shop";
                GameObject shop = AddChild(root, "Shop", active: false);
                GameObject buy = AddChild(shop, "Buy");
                AddChild(shop, "Row");
                AddChild(shop, "Row");

                AssertMiss(shopPath + "/Sell", $"'{shopPath}' exists; its children are: Buy, Row.");
                AssertMiss("/" + shopPath + "/Sell/Icon", $"'/{shopPath}' exists; its children are: Buy, Row.");
                AssertMiss(shopPath + "/", $"'{shopPath}' exists; its children are: Buy, Row.");
                AssertMiss(shopPath + "/Buy/Icon", $"'{shopPath}/Buy' exists and has no children.");
                AddChild(buy, "Secret").hideFlags = HideFlags.HideInHierarchy;
                AssertMiss(shopPath + "/Buy/Icon", $"'{shopPath}/Buy' exists and has no children.");

                string unknown = "Nope" + root.name;
                StringAssert.StartsWith(
                    $"No object at '{unknown}/Shop' in the open scenes. The scene roots are: ",
                    PathError(unknown + "/Shop"));
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void FindByPath_ManyChildren_AreCutAtTwenty()
        {
            GameObject root = NewRoot();
            try
            {
                GameObject many = AddChild(root, "Many");
                GameObject twenty = AddChild(root, "Twenty");
                GameObject same = AddChild(root, "Same");
                for (int i = 1; i <= 23; i++)
                {
                    AddChild(many, $"Item{i:00}");
                    if (i <= 20) AddChild(twenty, $"Item{i:00}");
                    AddChild(same, "Twin");
                }

                string cut = PathError(root.name + "/Many/Nope");
                StringAssert.Contains("Item20", cut);
                StringAssert.DoesNotContain("Item21", cut);
                StringAssert.EndsWith(", and 3 more.", cut);
                string complete = PathError(root.name + "/Twenty/Nope");
                StringAssert.EndsWith("Item19, Item20.", complete);
                StringAssert.DoesNotContain("more", complete);
                string twins = PathError(root.name + "/Same/Twin");
                StringAssert.StartsWith("23 objects match", twins);
                StringAssert.EndsWith(", and 3 more. Use one of these ids.", twins);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void FindByPath_Duplicate_ErrorListsIds()
        {
            GameObject root = NewRoot();
            try
            {
                string path = root.name + "/Row";
                var first = AddChild(root, "Row").GetRawId();
                var second = AddChild(root, "Row", active: false).GetRawId();
                string error = PathError(path);
                StringAssert.StartsWith($"2 objects match '{path}': instance_id ", error);
                StringAssert.Contains($"{first} ({path})", error);
                StringAssert.Contains($"{second} ({path}, inactive)", error);
                Assert.AreEqual(2, error.Split(new[] { "inactive" }, System.StringSplitOptions.None).Length);
                StringAssert.EndsWith(". Use one of these ids.", error);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void FindByPath_NoPath_IsAnError()
        {
            Assert.AreEqual("path required", RpcError("find_by_path", new JObject()));
            foreach (string path in new[] { null, "", " ", "/", "//" })
            {
                Assert.AreEqual("path required", PathError(path), $"path: '{path}'");
            }
        }

        [Test]
        public void FindObjects_SkipsPrefabAssets()
        {
            GameObject source = NewRoot();
            string name = source.name;
            string assetPath = "Assets/" + name + ".prefab";
            try
            {
                source.AddComponent<Light>();
                PrefabUtility.SaveAsPrefabAsset(source, assetPath);
                Object.DestroyImmediate(source);
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(assetPath);
                Assert.IsNotNull(prefab);

                AssertRows(new JObject { ["name"] = name }, 0, 0);
                AssertRows(new JObject { ["name"] = name, ["type"] = "Light" }, 0, 0);
                System.GC.KeepAlive(prefab);
            }
            finally
            {
                if (source != null) Object.DestroyImmediate(source);
                AssetDatabase.DeleteAsset(assetPath);
            }
        }

        [Test]
        public void MoreThanFifty_ReportsTotalAndTruncated()
        {
            GameObject root = NewRoot();
            try
            {
                string cell = "cell" + root.name + "_";
                for (int i = 0; i < 60; i++) AddChild(root, cell + (i < 50 ? "a" : "b"));
                AssertRows(new JObject { ["name"] = cell }, 50, 60);
                AssertRows(new JObject { ["name"] = cell + "a$" }, 50, 50);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void FindByComponentType_FindsTheObject()
        {
            GameObject root = NewRoot();
            try
            {
                GameObject lamp = AddChild(root, "lamp" + root.name);
                AddChild(root, "lamp" + root.name);
                lamp.AddComponent<Light>();
                JArray rows = AssertRows(new JObject { ["name"] = "lamp" + root.name, ["type"] = "Light" }, 1, 1);
                Assert.AreEqual(lamp.GetRawId().ToString(), rows[0]["instance_id"]?.ToString());
                AssertRows(new JObject { ["type"] = "Nexus_NoSuchType" }, 0, 0);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void OtherPreviewScenes_AreNotSearched()
        {
            GameObject inScene = NewRoot();
            string name = inScene.name;
            Scene preview = EditorSceneManager.NewPreviewScene();
            try
            {
                var inPreview = new GameObject(name);
                SceneManager.MoveGameObjectToScene(inPreview, preview);
                AssertFound(FoundByPath(name), inScene, name);
                Assert.AreSame(inScene, CaptureTargetResolver.Resolve(0, name));
                Object.DestroyImmediate(inScene);
                StringAssert.StartsWith("No object at", PathError(name));
            }
            finally
            {
                if (inScene != null) Object.DestroyImmediate(inScene);
                EditorSceneManager.ClosePreviewScene(preview);
            }
        }

        [Test]
        public void CaptureTarget_LeadingSlash_IsAccepted()
        {
            GameObject root = NewRoot();
            try
            {
                GameObject child = AddChild(root, "Shop" + root.name);
                Assert.AreSame(child, CaptureTargetResolver.Resolve(0, "/" + root.name + "/" + child.name));
                Assert.AreSame(child, CaptureTargetResolver.Resolve(0, child.name));
                var missing = Assert.Throws<CaptureException>(
                    () => CaptureTargetResolver.Resolve(0, "/" + root.name + "/Nope"));
                Assert.AreEqual(CaptureErrorCode.TargetNotFound, missing.Code);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        private static GameObject NewRoot()
        {
            return new GameObject(System.Guid.NewGuid().ToString("N"));
        }

        private static GameObject AddChild(GameObject parent, string name, bool active = true)
        {
            var child = new GameObject(name);
            child.transform.SetParent(parent.transform);
            child.SetActive(active);
            return child;
        }

        private static JObject FoundByPath(string path)
        {
            JObject result = RpcResult("find_by_path", new JObject { ["path"] = path });
            Assert.AreEqual("Success", result["status"]?.ToString());
            return (JObject)result["data"];
        }

        private static void AssertFound(JObject data, GameObject expected, string fullPath)
        {
            Assert.AreEqual(expected.GetRawId().ToString(), data["instance_id"]?.ToString());
            Assert.AreEqual(fullPath, data["path"]?.ToString());
        }

        private static JArray AssertRows(JObject search, int rows, int total)
        {
            JObject result = RpcResult("find_objects", search);
            var objects = (JArray)result["objects"];
            Assert.AreEqual(rows, objects.Count);
            Assert.AreEqual(total.ToString(), result["total"]?.ToString());
            Assert.AreEqual((total > rows).ToString(), result["truncated"]?.ToString());
            return objects;
        }

        private static void AssertMiss(string path, string secondSentence)
        {
            Assert.AreEqual($"No object at '{path}' in the open scenes. {secondSentence}", PathError(path));
        }

        private static string PathError(string path)
        {
            return RpcError("find_by_path", new JObject { ["path"] = path });
        }

        private static string RpcError(string method, JObject parameters)
        {
            var request = new JObject { ["jsonrpc"] = "2.0", ["method"] = method, ["params"] = parameters, ["id"] = 1 };
            JObject response = JObject.Parse(MCPServerMethods.ProcessJsonRpc(request.ToString(Formatting.None)));
            Assert.IsNotNull(response["error"], response.ToString(Formatting.None));
            return response["error"]["message"]?.ToString();
        }
    }
}
