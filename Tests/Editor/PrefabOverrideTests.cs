// EditMode tests: overrides of a GameObject itself, and components and child objects that were added or removed.
using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace UnityMCP.Editor.Tests
{
    public partial class PrefabOverrideTests
    {
        private const string FolderName = "NexusPrefabOverride";

        private GameObject _instance;

        private GameObject Gun => _instance.transform.Find("Gun").gameObject;

        [SetUp]
        public void SetUp()
        {
            MCPServerMethods.Init();
            AssetDatabase.CreateFolder("Assets", FolderName);
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_instance);
            AssetDatabase.DeleteAsset("Assets/" + FolderName);
        }

        [Test]
        public void RevertOneProperty_OfTheGameObjectItself_IsListedAndReverted()
        {
            EnemyInstance();
            SetTrigger(Gun);
            Gun.SetActive(false);
            PrefabUtility.RecordPrefabInstancePropertyModifications(Gun);
            JObject list = Overrides();
            CollectionAssert.AreEquivalent(new[] { "m_IsTrigger", "m_IsActive" }, Column(list, "property_path"));
            JToken row = list["property_modifications"].Single(item => item["target_type"].ToString() == "GameObject");
            Assert.AreEqual("m_IsActive", row["property_path"].ToString());
            Assert.AreEqual("0", row["value"].ToString());
            Assert.AreEqual(Gun.GetRawId().ToString(), row["instance_id"].ToString());

            JObject result = Done(Revert(Gun, "m_IsActive", "GameObject"));

            Assert.AreEqual("Reverted 'm_IsActive' of GameObject on 'Gun'", result["message"].ToString());
            CollectionAssert.AreEqual(new[] { "m_IsTrigger" }, Column(result, "property_path"));
            Assert.IsTrue(Gun.activeSelf);
        }

        [Test]
        public void List_OnlyAnAddedChild_IsAnOverride()
        {
            EnemyInstance();
            new GameObject("Loot").transform.SetParent(_instance.transform, false);
            AssertOnlyOverride("added_game_objects", "Loot");
        }

        [Test]
        public void List_OnlyARemovedChild_IsAnOverride()
        {
            EnemyInstance();
            Object.DestroyImmediate(Gun);
            AssertOnlyOverride("removed_game_objects", "Gun");
        }

        [Test]
        public void WholeRevert_OfRemovedObjects_IsListedAndUndone()
        {
            EnemyInstance();
            SetTrigger(_instance);
            Object.DestroyImmediate(_instance.GetComponent<BoxCollider>());
            Object.DestroyImmediate(Gun);
            AssertColliderAndGunAreRemoved();

            JObject result = Done(Revert(_instance));
            Assert.IsFalse(result["has_overrides"].Value<bool>(), result.ToString());
            Assert.IsFalse(_instance.GetComponent<BoxCollider>().isTrigger);
            Assert.IsNotNull(_instance.transform.Find("Gun"));

            Undo.PerformUndo();
            Assert.IsTrue(_instance.GetComponent<BoxCollider>() == null, "the undo did not remove the component again");
            Assert.IsNull(_instance.transform.Find("Gun"));
            AssertColliderAndGunAreRemoved();
        }

        private void AssertColliderAndGunAreRemoved()
        {
            JObject list = Overrides();
            Assert.AreEqual("BoxCollider", list["removed_components"].Single().ToString());
            Assert.AreEqual("Gun", list["removed_game_objects"].Single().ToString());
            JToken row = list["property_modifications"].Single();
            Assert.AreEqual(JTokenType.Null, row["instance_id"].Type);
            Assert.AreEqual(JTokenType.Null, row["object"].Type);
            Assert.AreEqual("BoxCollider", row["target_type"].ToString());
            Assert.AreEqual("m_IsTrigger", row["property_path"].ToString());
        }

        private void AssertOnlyOverride(string key, string name)
        {
            JObject list = Overrides();
            Assert.IsTrue(list["has_overrides"].Value<bool>(), list.ToString());
            JProperty filled = list.Properties().Single(property => property.Value is JArray rows && rows.Count > 0);
            Assert.AreEqual(key, filled.Name);
            Assert.AreEqual(name, filled.Value.Single().ToString());
        }

        private void EnemyInstance()
        {
            var enemy = new GameObject("Enemy", typeof(BoxCollider));
            new GameObject("Gun", typeof(BoxCollider)).transform.SetParent(enemy.transform, false);
            SaveAndPlace(enemy);
        }

        /// <summary>Makes a prefab of an object and puts one instance of it into the scene.</summary>
        private void SaveAndPlace(GameObject original)
        {
            var file = PrefabUtility.SaveAsPrefabAsset(original, $"Assets/{FolderName}/{original.name}.prefab");
            _instance = (GameObject)PrefabUtility.InstantiatePrefab(file);
            Object.DestroyImmediate(original);
        }

        private static void SetTrigger(GameObject owner) =>
            Change(owner.GetComponent<BoxCollider>(), "m_IsTrigger", property => property.boolValue = true);

        private static void Change(Component component, string path, Action<SerializedProperty> change)
        {
            using (var data = new SerializedObject(component))
            {
                change(data.FindProperty(path));
                data.ApplyModifiedProperties();
            }
            // Without this the override is stored only at the next Editor update.
            PrefabUtility.RecordPrefabInstancePropertyModifications(component);
        }

        private JObject Overrides() => Done(Send("get_prefab_overrides", _instance));

        private static JObject Revert(GameObject target, string path = null, string component = null) =>
            Send("revert_prefab_overrides", target, ("property_path", path), ("component_name", component));

        private static JObject Send(string method, GameObject target, params (string Name, string Value)[] more)
        {
            var parameters = new JObject { ["instance_id"] = target.GetRawId() };
            foreach (var (name, value) in more.Where(argument => argument.Value != null)) parameters[name] = value;
            return ScriptableObjectUpdateTests.Send(method, parameters);
        }

        private static JObject Done(JObject answer)
        {
            Assert.IsNull(answer["error"], answer.ToString());
            return (JObject)answer["result"];
        }

        private static string[] Column(JObject result, string key) =>
            result["property_modifications"].Select(row => row[key].ToString()).ToArray();
    }
}
