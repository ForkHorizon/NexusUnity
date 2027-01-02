// EditMode tests: list the overrides of a prefab instance, revert one or all of them, and apply them.
using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace UnityMCP.Editor.Tests
{
    public class PrefabRevertTests
    {
        private const string List = "get_prefab_overrides";
        private const string Apply = "apply_prefab_overrides";
        private const string Revert = "revert_prefab_overrides";

        private string _folder;
        private GameObject _enemy;
        private GameObject _extra;

        private GameObject Gun => _enemy.transform.Find("Gun").gameObject;
        private BoxCollider Box => _enemy.GetComponent<BoxCollider>();
        private BoxCollider GunBox => Gun.GetComponent<BoxCollider>();
        private GameObject EnemyFile => AssetDatabase.LoadAssetAtPath<GameObject>(_folder + "/Enemy.prefab");

        [SetUp]
        public void SetUp()
        {
            MCPServerMethods.Init();
            string name = "NexusPrefabRevertTests_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", name);
            _folder = "Assets/" + name;

            var enemy = new GameObject("Enemy", typeof(BoxCollider), typeof(SphereCollider));
            new GameObject("Gun", typeof(BoxCollider)).transform.SetParent(enemy.transform, false);
            _enemy = InstanceOfNewPrefab(enemy);
        }

        [TearDown]
        public void TearDown()
        {
            if (_extra != null) Object.DestroyImmediate(_extra);
            if (_enemy != null) Object.DestroyImmediate(_enemy);
            AssetDatabase.DeleteAsset(_folder);
        }

        [Test]
        public void RevertOneProperty_KeepsTheOthers()
        {
            OverrideEnemyAndGun();

            JObject result = Result(Call(Revert, _enemy, "{\"property_path\": \"m_IsTrigger\"}"));

            Assert.AreEqual("Reverted 'm_IsTrigger' of BoxCollider on 'Enemy'", result["message"]?.ToString());
            CollectionAssert.AreEqual(new[] { "Enemy BoxCollider m_Size.x=3", "Gun BoxCollider m_IsTrigger=1" }, Rows(result));
            Assert.IsFalse(Box.isTrigger);
            Assert.AreEqual(3f, Box.size.x);
            Assert.IsTrue(GunBox.isTrigger);
        }

        [Test]
        public void RevertOneProperty_OnAChild_LeavesTheRoot()
        {
            OverrideEnemyAndGun();

            JObject result = Result(Call(Revert, Gun, "{\"property_path\": \"m_IsTrigger\"}"));

            Assert.AreEqual("Reverted 'm_IsTrigger' of BoxCollider on 'Gun'", result["message"]?.ToString());
            CollectionAssert.AreEqual(new[] { "Enemy BoxCollider m_IsTrigger=1", "Enemy BoxCollider m_Size.x=3" }, Rows(result));
            Assert.IsFalse(GunBox.isTrigger);
            Assert.IsTrue(Box.isTrigger);
        }

        [Test]
        public void RevertOneProperty_WithTheParentPath_RevertsAllParts()
        {
            OverrideTrigger(Box);
            OverrideFloat(Box, "m_Size.x", 3);
            OverrideFloat(Box, "m_Size.y", 4);

            JObject result = Result(Call(Revert, _enemy, "{\"property_path\": \"m_Size\"}"));

            CollectionAssert.AreEqual(new[] { "Enemy BoxCollider m_IsTrigger=1" }, Rows(result));
            Assert.AreEqual(Vector3.one, Box.size);
            Assert.IsTrue(Box.isTrigger);
        }

        [Test]
        public void RevertOneProperty_OnTwoComponents_NeedsComponentName()
        {
            var sphere = _enemy.GetComponent<SphereCollider>();
            OverrideTrigger(Box);
            OverrideTrigger(sphere);

            foreach (string name in new[] { "", ", \"component_name\": \"\"", ", \"component_name\": null" })
            {
                string message = Refusal(Call(Revert, _enemy, "{\"property_path\": \"m_IsTrigger\"" + name + "}"));
                StringAssert.StartsWith("'m_IsTrigger' is overridden on several components of 'Enemy': ", message);
                StringAssert.Contains("BoxCollider", message);
                StringAssert.Contains("SphereCollider", message);
                StringAssert.Contains("Add component_name.", message);
                Assert.IsTrue(Box.isTrigger && sphere.isTrigger, "a refused call changed a value");
            }

            JObject result = Result(Call(Revert, _enemy,
                "{\"property_path\": \"m_IsTrigger\", \"component_name\": \"SphereCollider\"}"));
            CollectionAssert.AreEqual(new[] { "Enemy BoxCollider m_IsTrigger=1" }, Rows(result));
            Assert.IsFalse(sphere.isTrigger);
            Assert.IsTrue(Box.isTrigger);

            Result(Call(Revert, _enemy, "{\"property_path\": \"m_IsTrigger\", \"component_name\": \"UnityEngine.BoxCollider\"}"));
            Assert.IsFalse(Box.isTrigger);
        }

        [TestCase("Enemy", "{\"property_path\": \"m_Sise\"}", "'Enemy' has no override 'm_Sise'. It has: BoxCollider m_")]
        [TestCase("Enemy", "{\"property_path\": \"m_Siz\"}", "'Enemy' has no override 'm_Siz'. It has: ")]
        [TestCase("Enemy", "{\"property_path\": \"m_IsTrigger\", \"component_name\": \"boxcollider\"}", "'Enemy' has no override 'm_IsTrigger' on boxcollider. It has: ")]
        [TestCase("Enemy", "{\"property_path\": \"m_IsTrigger\", \"component_name\": \"Collider\"}", "'Enemy' has no override 'm_IsTrigger' on Collider. It has: ")]
        [TestCase("Gun", "{\"property_path\": \"m_Size\"}", "'Gun' has no override 'm_Size'. It has none. Use list_overrides, and the instance_id of its row.")]
        [TestCase("Enemy", "{\"property_path\": \"m_LocalPosition\"}", "'m_LocalPosition' on 'Enemy' is a default override: ")]
        [TestCase("Enemy", "{\"property_path\": null}", "property_path must be a non-empty text")]
        [TestCase("Enemy", "{\"property_path\": \"\"}", "property_path must be a non-empty text")]
        [TestCase("Enemy", "{\"property_path\": \" \"}", "property_path must be a non-empty text")]
        [TestCase("Enemy", "{\"property_path\": 5}", "property_path must be a non-empty text")]
        [TestCase("Enemy", "{\"property_path\": null, \"property_name\": \"m_IsTrigger\"}", "property_path must be a non-empty text")]
        [TestCase("Enemy", "{\"property_name\": null}", "property_path must be a non-empty text")]
        [TestCase("Enemy", "{\"property_path\": \"2026-12-24T15:02:11Z\"}", "")]
        [TestCase("Enemy", "{\"component_name\": 5}", "component_name must be a text")]
        [TestCase("Enemy", "{\"component_name\": 5, \"property_path\": \"m_IsTrigger\"}", "component_name must be a text")]
        [TestCase("Enemy", "{\"component_name\": \"BoxCollider\"}", "component_name needs property_path.")]
        [TestCase("Enemy", "{\"component_name\": \"\"}", "component_name needs property_path.")]
        [TestCase("Enemy", "{\"component_name\": null}", "component_name needs property_path.")]
        [TestCase("Enemy", "{\"property\": \"m_IsTrigger\"}", "revert_prefab_overrides does not take 'property'. It takes: instance_id, component_name, property_path.")]
        [TestCase("Enemy", "{\"property\": 1, \"property_path\": \"m_IsTrigger\", \"path\": 2}", "revert_prefab_overrides does not take 'property', 'path'.")]
        [TestCase("Enemy", "{\"property_name\": \"m_Sise\"}", "'Enemy' has no override 'm_Sise'.")]
        public void RevertOneProperty_Refused_ChangesNothing(string target, string arguments, string start)
        {
            OverrideTrigger(Box);
            OverrideFloat(Box, "m_Size.x", 3);
            OverrideFloat(_enemy.transform, "m_LocalPosition.x", 7);
            JToken before = Result(Call(List, _enemy));
            int group = Undo.GetCurrentGroup();

            JObject response = Call(Revert, target == "Gun" ? Gun : _enemy, arguments);

            Assert.AreEqual(group, Undo.GetCurrentGroup(), "an Undo step was left behind");
            StringAssert.StartsWith(start, Refusal(response));
            Assert.AreEqual(before.ToString(), Result(Call(List, _enemy)).ToString());
            Assert.IsTrue(Box.isTrigger);
            Assert.AreEqual(3f, Box.size.x);
            Assert.AreEqual(7f, _enemy.transform.localPosition.x);
        }

        [Test]
        public void RevertOneProperty_WithAnUnknownPath_NamesAtMostTenOverrides()
        {
            foreach (string path in new[] { "m_Size", "m_Center" })
                Override(GunBox, path, property => property.vector3Value = new Vector3(2, 3, 4));
            foreach (string path in new[] { "m_LocalPosition", "m_LocalScale" })
                Override(Gun.transform, path, property => property.vector3Value = new Vector3(2, 3, 4));

            string message = Refusal(Call(Revert, Gun, "{\"property_path\": \"m_Sise\"}"));

            StringAssert.EndsWith(" and 2 more. Nothing was changed.", message);
            Assert.AreEqual(9, message.Count(letter => letter == ','), message);
        }

        [Test]
        public void RevertOneProperty_OnTwoComponentsOfOneType_IsRefused()
        {
            _extra = InstanceOfNewPrefab(new GameObject("Twin", typeof(BoxCollider), typeof(BoxCollider)));
            BoxCollider[] boxes = _extra.GetComponents<BoxCollider>();
            foreach (BoxCollider box in boxes) OverrideTrigger(box);

            foreach (string name in new[] { "", ", \"component_name\": \"BoxCollider\"" })
            {
                string message = Refusal(Call(Revert, _extra, "{\"property_path\": \"m_IsTrigger\"" + name + "}"));
                StringAssert.StartsWith("'m_IsTrigger' is overridden on 2 components of the type BoxCollider on 'Twin'", message);
                Assert.IsTrue(boxes.All(box => box.isTrigger), "a refused call changed a value");
            }
        }

        [Test]
        public void RevertOneProperty_WithoutTheField_IsRefused()
        {
            OverrideTrigger(Box);
            var old = new PropertyModification
            {
                target = PrefabUtility.GetCorrespondingObjectFromSource(Box), propertyPath = "m_Old", value = "1"
            };
            PrefabUtility.SetPropertyModifications(_enemy, PrefabUtility.GetPropertyModifications(_enemy).Append(old).ToArray());
            CollectionAssert.Contains(Rows(Result(Call(List, _enemy))), "Enemy BoxCollider m_Old=1",
                "precondition: Unity keeps an override without a field");

            StringAssert.StartsWith("'m_Old' is stored as an override, but BoxCollider has no such property.",
                Refusal(Call(Revert, _enemy, "{\"property_path\": \"m_Old\"}")));
            Assert.IsTrue(Box.isTrigger);
        }

        [Test]
        public void RevertOneProperty_InAnimationMode_ChangesNothing()
        {
            OverrideTrigger(Box);
            AnimationMode.StartAnimationMode();
            try
            {
                StringAssert.StartsWith("A single override cannot be reverted in Animation Mode.",
                    Refusal(Call(Revert, _enemy, "{\"property_path\": \"m_IsTrigger\"}")));
            }
            finally
            {
                AnimationMode.StopAnimationMode();
            }
            Assert.IsTrue(Box.isTrigger);
        }

        [TestCase("m_Materials")]
        [TestCase("m_Materials.Array")]
        public void RevertOneProperty_SizeOfAList_KeepsTheEntries(string wholeList)
        {
            var crate = new GameObject("Crate", typeof(MeshRenderer));
            crate.GetComponent<MeshRenderer>().sharedMaterials = new[] { NewMaterial("First") };
            _extra = InstanceOfNewPrefab(crate);
            var renderer = _extra.GetComponent<MeshRenderer>();
            renderer.sharedMaterials = new[] { renderer.sharedMaterial, NewMaterial("Second") };
            PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
            string[] rows = Rows(Result(Call(List, _extra)));
            CollectionAssert.Contains(rows, "Crate MeshRenderer m_Materials.Array.size=2");
            CollectionAssert.Contains(rows, "Crate MeshRenderer m_Materials.Array.data[1]=Second");

            StringAssert.StartsWith("'m_Materials.Array.size' is the size of a list",
                Refusal(Call(Revert, _extra, "{\"property_path\": \"m_Materials.Array.size\"}")));
            Assert.AreEqual(2, renderer.sharedMaterials.Length);

            JObject result = Result(Call(Revert, _extra, "{\"property_path\": \"" + wholeList + "\"}"));
            CollectionAssert.IsEmpty(Rows(result));
            Assert.AreEqual(1, renderer.sharedMaterials.Length);
        }

        [Test]
        public void WholeCall_WithTheIdOfAChild_IsRefused()
        {
            OverrideEnemyAndGun();
            var rootId = _enemy.GetRawId();

            foreach (string method in new[] { Revert, Apply })
            {
                string message = Refusal(Call(method, Gun));
                StringAssert.StartsWith($"'Gun' is only a part of the prefab instance 'Enemy' (instance_id {rootId}), ", message);
                Assert.AreEqual(method == Revert, message.Contains("For one override of 'Gun' add property_path."), message);
                AssertNothingAppliedOrReverted();
            }
        }

        [Test]
        public void Apply_WithAnUnknownArgument_ChangesNothing()
        {
            OverrideEnemyAndGun();

            string message = Refusal(Call(Apply, _enemy, "{\"property_path\": \"m_IsTrigger\"}"));

            Assert.AreEqual("apply_prefab_overrides does not take 'property_path'. It takes: instance_id. Nothing was changed.", message);
            AssertNothingAppliedOrReverted();
        }

        [Test]
        public void NotAnInstanceInAScene_IsRefused()
        {
            _extra = new GameObject("Plain");
            string variantPath = _folder + "/Variant.prefab";
            PrefabUtility.SaveAsPrefabAsset(_enemy, variantPath);
            var variant = AssetDatabase.LoadAssetAtPath<GameObject>(variantPath);

            foreach (string method in new[] { List, Apply, Revert })
            {
                Assert.AreEqual("GameObject 'Plain' is not a prefab instance. Nothing was changed.", Refusal(Call(method, _extra)));
                StringAssert.StartsWith("instance_id required", Send(method, null, "{}").SelectToken("error.message")?.ToString());
            }
            foreach (string method in new[] { Apply, Revert })
            {
                StringAssert.EndsWith(" is inside a prefab file, not in a scene. Nothing was changed.", Refusal(Call(method, variant)));
            }
            Result(Call(List, variant));
        }

        [Test]
        public void MissingPrefabFile_IsRefused()
        {
            OverrideTrigger(Box);
            AssetDatabase.DeleteAsset(_folder + "/Enemy.prefab");
            Assert.IsTrue(PrefabUtility.IsPrefabAssetMissing(_enemy), "precondition: Unity knows that the prefab file is gone");

            foreach (string method in new[] { Apply, Revert })
            {
                Assert.AreEqual($"The prefab file of '{_enemy.name}' is missing. Nothing was changed.", Refusal(Call(method, _enemy)));
                Assert.IsTrue(_enemy != null && Box.isTrigger);
            }
            Result(Call(List, _enemy));
        }

        [Test]
        public void Revert_AnswersWithTheOverridesThatAreLeft()
        {
            OverrideEnemyAndGun();
            OverrideFloat(_enemy.transform, "m_LocalPosition.x", 7);

            JObject result = Result(Call(Revert, _enemy));

            AssertNothingLeft(result, "Overrides reverted to prefab asset defaults");
            Assert.IsFalse(Box.isTrigger || GunBox.isTrigger);
            Assert.AreEqual(1f, Box.size.x);
        }

        [Test]
        public void Apply_AnswersWithNoOverridesLeft()
        {
            OverrideEnemyAndGun();
            OverrideFloat(_enemy.transform, "m_LocalPosition.x", 7);

            JObject result = Result(Call(Apply, _enemy));

            AssertNothingLeft(result, "Overrides applied to prefab asset");
            Assert.IsTrue(EnemyFile.GetComponent<BoxCollider>().isTrigger);
            Assert.AreEqual(3f, EnemyFile.GetComponent<BoxCollider>().size.x);
            Assert.IsTrue(EnemyFile.transform.Find("Gun").GetComponent<BoxCollider>().isTrigger);
        }

        [TestCase("{\"property_path\": \"m_IsTrigger\"}")]
        [TestCase("{}")]
        public void Revert_IsOneUndoStep(string arguments)
        {
            OverrideTrigger(Box);
            _extra = new GameObject("Plain");
            Undo.IncrementCurrentGroup();
            JObject inactive = Send("set_active", _extra.GetRawId(), "{\"active\": false}");
            Assert.IsNull(inactive["error"], inactive.ToString());

            Result(Call(Revert, _enemy, arguments));
            Assert.IsFalse(Box.isTrigger);
            Undo.PerformUndo();

            Assert.IsTrue(Box.isTrigger, "one undo did not bring the value back");
            CollectionAssert.AreEqual(new[] { "Enemy BoxCollider m_IsTrigger=1" }, Rows(Result(Call(List, _enemy))));
            Assert.IsFalse(_extra.activeSelf, "the undo also took back the change before the revert");
        }

        [Test]
        public void WholeRevert_UndoBringsBackAddedObjects()
        {
            new GameObject("Loot").transform.SetParent(_enemy.transform, false);
            _enemy.AddComponent<Rigidbody>().mass = 5;
            SecondEnemyBelowTheFirst().GetComponent<SphereCollider>().radius = 2;

            JObject result = Result(Call(Revert, _enemy));
            CollectionAssert.IsEmpty(Texts(result, "added_components"));
            CollectionAssert.IsEmpty(Texts(result, "added_game_objects"));
            Assert.IsNull(_enemy.GetComponent<Rigidbody>());
            Assert.IsNull(_enemy.transform.Find("Loot"));
            Assert.IsNull(_enemy.transform.Find("Second"));

            Undo.PerformUndo();

            result = Result(Call(List, _enemy));
            CollectionAssert.AreEqual(new[] { "Rigidbody" }, Texts(result, "added_components"));
            CollectionAssert.AreEquivalent(new[] { "Loot", "Second" }, Texts(result, "added_game_objects"));
            Assert.AreEqual(5f, _enemy.GetComponent<Rigidbody>().mass);
            Transform second = _enemy.transform.Find("Second");
            Assert.IsTrue(PrefabUtility.IsPartOfPrefabInstance(second), "the second instance lost its prefab");
            Assert.AreEqual(2f, second.GetComponent<SphereCollider>().radius);
        }

        [Test]
        public void List_NamesTheSceneObjectOfEachOverride()
        {
            OverrideEnemyAndGun();
            OverrideFloat(_enemy.transform, "m_LocalPosition.x", 7);
            new GameObject("Loot").transform.SetParent(_enemy.transform, false);
            Object.DestroyImmediate(_enemy.GetComponent<SphereCollider>());
            AssetDatabase.CreateAsset(new PhysicsMaterial("Ice"), _folder + "/Ice.asset");
            var ice = AssetDatabase.LoadAssetAtPath<PhysicsMaterial>(_folder + "/Ice.asset");
            Override(GunBox, "m_Material", property => property.objectReferenceValue = ice);

            JObject result = Result(Call(List, _enemy));

            CollectionAssert.AreEqual(new[]
            {
                "Enemy BoxCollider m_IsTrigger=1", "Enemy BoxCollider m_Size.x=3",
                "Gun BoxCollider m_IsTrigger=1", "Gun BoxCollider m_Material=Ice"
            }, Rows(result));
            foreach (JToken row in result["property_modifications"])
            {
                GameObject expected = row["object"].ToString() == "Gun" ? Gun : _enemy;
                Assert.AreEqual(expected.GetRawId().ToString(), row["instance_id"].ToString());
            }
            Assert.IsNull(result["message"]);
            Assert.IsTrue(result["has_overrides"].Value<bool>());
            Assert.Greater(result["default_overrides"].Value<int>(), 0);
            CollectionAssert.AreEqual(new[] { "Loot" }, Texts(result, "added_game_objects"));
            CollectionAssert.AreEqual(new[] { "SphereCollider" }, Texts(result, "removed_components"));
            Assert.AreEqual(result.ToString(), Result(Call(List, Gun)).ToString(), "a child lists another instance");
        }

        [Test]
        public void List_SecondInstanceBelowTheFirst_IsNotMixedUp()
        {
            SecondEnemyBelowTheFirst();
            OverrideTrigger(Box);

            JObject result = Result(Call(List, _enemy));

            CollectionAssert.AreEqual(new[] { "Enemy BoxCollider m_IsTrigger=1" }, Rows(result));
            Assert.AreEqual(_enemy.GetRawId().ToString(), result.SelectToken("property_modifications[0].instance_id").ToString());
            CollectionAssert.AreEqual(new[] { "Second" }, Texts(result, "added_game_objects"));
        }

        [Test]
        public void List_AndRevert_WorkOnNestedPrefabsAndVariants()
        {
            var camp = new GameObject("Camp");
            ((GameObject)PrefabUtility.InstantiatePrefab(EnemyFile)).transform.SetParent(camp.transform, false);
            GameObject campInstance = InstanceOfNewPrefab(camp);
            _extra = campInstance;
            PrefabUtility.SaveAsPrefabAsset(campInstance, _folder + "/Variant.prefab");
            var variant = AssetDatabase.LoadAssetAtPath<GameObject>(_folder + "/Variant.prefab");
            Object.DestroyImmediate(campInstance);
            _extra = (GameObject)PrefabUtility.InstantiatePrefab(variant);
            GameObject inner = _extra.transform.Find("Enemy").gameObject;
            GameObject innerGun = inner.transform.Find("Gun").gameObject;
            OverrideTrigger(inner.GetComponent<BoxCollider>());
            OverrideTrigger(innerGun.GetComponent<BoxCollider>());

            JObject result = Result(Call(List, _extra));
            CollectionAssert.AreEqual(new[] { "Enemy BoxCollider m_IsTrigger=1", "Gun BoxCollider m_IsTrigger=1" }, Rows(result));
            StringAssert.StartsWith("'Enemy' is only a part of the prefab instance 'Variant'", Refusal(Call(Revert, inner)));

            result = Result(Call(Revert, innerGun, "{\"property_path\": \"m_IsTrigger\"}"));
            CollectionAssert.AreEqual(new[] { "Enemy BoxCollider m_IsTrigger=1" }, Rows(result));
            Assert.IsFalse(innerGun.GetComponent<BoxCollider>().isTrigger);
            Assert.IsTrue(inner.GetComponent<BoxCollider>().isTrigger);
        }

        [Test]
        public void DeadId_SaysGameObjectNotFound()
        {
            var gone = new GameObject("Gone");
            var id = gone.GetRawId();
            Object.DestroyImmediate(gone);

            foreach (string method in new[] { List, Apply, Revert })
            {
                string message = Refusal(Send(method, id, "{}"));
                StringAssert.Contains("GameObject", message);
                StringAssert.Contains("not found", message);
                StringAssert.Contains(id.ToString(), message);
            }
        }

        private GameObject InstanceOfNewPrefab(GameObject source)
        {
            GameObject prefab = PrefabUtility.SaveAsPrefabAsset(source, $"{_folder}/{source.name}.prefab");
            Object.DestroyImmediate(source);
            return (GameObject)PrefabUtility.InstantiatePrefab(prefab);
        }

        private GameObject SecondEnemyBelowTheFirst()
        {
            var second = (GameObject)PrefabUtility.InstantiatePrefab(EnemyFile);
            second.name = "Second";
            second.transform.SetParent(_enemy.transform, false);
            return second;
        }

        private Material NewMaterial(string name)
        {
            string path = $"{_folder}/{name}.mat";
            AssetDatabase.CreateAsset(new Material(Shader.Find("Standard")), path);
            return AssetDatabase.LoadAssetAtPath<Material>(path);
        }

        private void OverrideEnemyAndGun()
        {
            OverrideTrigger(Box);
            OverrideFloat(Box, "m_Size.x", 3);
            OverrideTrigger(GunBox);
        }

        private static void OverrideTrigger(Collider target) =>
            Override(target, "m_IsTrigger", property => property.boolValue = true);

        private static void OverrideFloat(Component target, string path, float value) =>
            Override(target, path, property => property.floatValue = value);

        // The last call records the override at once and not at the next Editor update.
        private static void Override(Component target, string path, Action<SerializedProperty> set)
        {
            var serialized = new SerializedObject(target);
            set(serialized.FindProperty(path));
            serialized.ApplyModifiedProperties();
            PrefabUtility.RecordPrefabInstancePropertyModifications(target);
        }

        private static JObject Call(string method, GameObject target, string more = "{}") => Send(method, target.GetRawId(), more);

        private static JObject Send(string method, JToken id, string more)
        {
            JObject arguments = NexusJson.Parse(more);
            arguments["instance_id"] = id;
            var request = new JObject { ["jsonrpc"] = "2.0", ["id"] = 7, ["method"] = method, ["params"] = arguments };
            return JObject.Parse(MCPServerMethods.ProcessJsonRpc(request.ToString()));
        }

        private static JObject Result(JObject response)
        {
            Assert.AreEqual("Success", response.SelectToken("result.status")?.ToString(), response.ToString());
            return (JObject)response["result"];
        }

        private static string Refusal(JObject response)
        {
            string message = response.SelectToken("error.message")?.ToString();
            Assert.IsNotNull(message, "the call was not refused: " + response);
            Assert.AreEqual(-32000, response.SelectToken("error.code").Value<int>());
            StringAssert.EndsWith("Nothing was changed.", message);
            return message;
        }

        private static string[] Rows(JObject result) => result["property_modifications"]
            .Select(row => $"{row["object"]} {row["target_type"]} {row["property_path"]}={row["value"]}")
            .OrderBy(row => row, StringComparer.Ordinal).ToArray();

        private static string[] Texts(JObject result, string key) => result[key].Select(name => name.ToString()).ToArray();

        private void AssertNothingAppliedOrReverted()
        {
            Assert.IsTrue(Box.isTrigger && GunBox.isTrigger, "the instance lost a value");
            CollectionAssert.AreEqual(
                new[] { "Enemy BoxCollider m_IsTrigger=1", "Enemy BoxCollider m_Size.x=3", "Gun BoxCollider m_IsTrigger=1" },
                Rows(Result(Call(List, _enemy))));
            Assert.IsFalse(EnemyFile.GetComponent<BoxCollider>().isTrigger, "the prefab file was changed");
            Assert.IsFalse(EnemyFile.transform.Find("Gun").GetComponent<BoxCollider>().isTrigger, "the prefab file was changed");
        }

        private static void AssertNothingLeft(JObject result, string message)
        {
            Assert.AreEqual(message, result["message"]?.ToString());
            CollectionAssert.IsEmpty(Rows(result));
            Assert.IsFalse(result["has_overrides"].Value<bool>());
            Assert.Greater(result["default_overrides"].Value<int>(), 0);
        }
    }
}
