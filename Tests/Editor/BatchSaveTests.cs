// EditMode tests: a change and the scene save in one batch_execute both reach the scene file.
using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.TestTools;

namespace UnityMCP.Editor.Tests
{
    public class BatchSaveTests
    {
        private static readonly Regex InactiveOverride = new Regex(@"propertyPath: m_IsActive\s+value: 0");

        private string _folder;
        private string _prefabPath;
        private string _scenePath;
        private GameObject _instance;

        [SetUp]
        public void SetUp()
        {
            MCPServerMethods.Init();
            string name = "NexusBatchSaveTests_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", name);
            _folder = "Assets/" + name;
            _prefabPath = _folder + "/Guard.prefab";
            _scenePath = _folder + "/Guard.unity";

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var root = new GameObject("GuardRoot");
            new GameObject("GuardChild").transform.SetParent(root.transform, false);
            GameObject prefab = PrefabUtility.SaveAsPrefabAsset(root, _prefabPath);
            UnityEngine.Object.DestroyImmediate(root);
            _instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            EditorSceneManager.SaveScene(scene, _scenePath);
        }

        [TearDown]
        public void TearDown()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            AssetDatabase.DeleteAsset(_folder);
        }

        [Test]
        public void SetActiveThenSaveInOneBatch_IsInTheSceneFile()
        {
            AssertNoOverrideYet();

            AssertBothSucceeded(DeactivateAndSave(_instance));

            AssertOverrideInFile(_scenePath, "after the batch");
            Assert.IsFalse(Reopen(_scenePath).activeSelf, "the root is active after the scene was loaded again");
        }

        [Test]
        public void SetActiveOnAPrefabChildThenSave_IsInTheSceneFile()
        {
            AssertNoOverrideYet();

            AssertBothSucceeded(DeactivateAndSave(_instance.transform.GetChild(0).gameObject));

            AssertOverrideInFile(_scenePath, "after the batch");
            GameObject child = Reopen(_scenePath).transform.GetChild(0).gameObject;
            Assert.IsFalse(child.activeSelf, "the child is active after the scene was loaded again");
        }

        [UnityTest]
        public IEnumerator SetActiveAfterRevertThenSave_IsInTheSceneFile()
        {
            _instance.SetActive(false);
            PrefabUtility.RecordPrefabInstancePropertyModifications(_instance);
            EditorSceneManager.SaveScene(_instance.scene);
            StringAssert.IsMatch(InactiveOverride.ToString(), File.ReadAllText(_scenePath),
                "precondition: the scene is saved with the inactive override");
            GameObject instance = Reopen(_scenePath);
            ChangePrefabAssetWithoutSaving();

            JObject revert = Batch(Request("revert_prefab_overrides", new JObject { ["instance_id"] = instance.GetRawId() }));
            Assert.AreEqual("Success", revert.SelectToken("result.results[0].status")?.ToString(), revert.ToString());
            yield return null;
            yield return null;
            Assert.IsTrue(instance.activeSelf, "precondition: the revert has taken the inactive flag back");

            AssertBothSucceeded(DeactivateAndSave(instance));
            AssertOverrideInFile(_scenePath, "after the batch");
            yield return null;
            yield return null;

            JObject secondSave = Rpc("save_scene", new JObject());
            Assert.AreEqual("Success", secondSave.SelectToken("result.status")?.ToString(), secondSave.ToString());
            AssertOverrideInFile(_scenePath, "after the second save");
            Assert.IsFalse(Reopen(_scenePath).activeSelf, "the root is active after the scene was loaded again");
        }

        private void AssertNoOverrideYet()
        {
            StringAssert.DoesNotMatch(InactiveOverride.ToString(), File.ReadAllText(_scenePath),
                "precondition: the saved scene has no inactive override");
        }

        private void ChangePrefabAssetWithoutSaving()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(_prefabPath);
            Transform child = prefab.transform.GetChild(0);
            var serialized = new SerializedObject(child);
            serialized.FindProperty("m_LocalPosition").vector3Value = new Vector3(1, 2, 3);
            serialized.ApplyModifiedProperties();
            Assert.IsTrue(EditorUtility.IsDirty(child), "precondition: the prefab asset is changed and not saved");
        }

        private static JObject Rpc(string method, JObject parameters) => JObject.Parse(MCPServerMethods.ProcessJsonRpc(
            new JObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = method, ["params"] = parameters }.ToString()));

        private static JObject Request(string method, JObject parameters) =>
            new JObject { ["method"] = method, ["params"] = parameters };

        private static JObject Batch(params JObject[] requests) =>
            Rpc("batch_execute", new JObject { ["requests"] = new JArray(requests.Cast<object>().ToArray()) });

        // Both requests go in one batch on purpose: no Editor update may happen between them.
        private static JObject DeactivateAndSave(GameObject target) => Batch(
            Request("set_active", new JObject { ["instance_id"] = target.GetRawId(), ["active"] = false }),
            Request("save_scene", new JObject()));

        private static void AssertBothSucceeded(JObject response)
        {
            Assert.IsNull(response["error"], response.ToString());
            Assert.AreEqual("Success", response.SelectToken("result.results[0].status")?.ToString(), response.ToString());
            Assert.AreEqual("Success", response.SelectToken("result.results[1].status")?.ToString(), response.ToString());
        }

        private static void AssertOverrideInFile(string scenePath, string when)
        {
            string text = File.ReadAllText(scenePath);
            string found = string.Join("\n", text.Split('\n').Where(line => line.Contains("m_IsActive")));
            Assert.IsTrue(InactiveOverride.IsMatch(text),
                $"no m_IsActive override in the file {when}; lines with m_IsActive:\n{found}");
        }

        // An empty scene first, so that the file is really loaded again and not taken from memory.
        private static GameObject Reopen(string scenePath)
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            return EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single).GetRootGameObjects().Single();
        }
    }
}
