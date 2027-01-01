// Tests that set_property and edit_prefab_asset store the value they were given, or fail and change nothing.
using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace UnityMCP.Editor.Tests
{
    public class SetPropertyTests
    {
        private const string AssetPath = "Assets/NexusSetProperty.asset";
        private const string PrefabPath = "Assets/NexusSetProperty.prefab";
        private const string DateText = "2026-12-24T15:02:11Z";
        private const string NothingChanged = "Nothing was changed.";

        private GameObject _go;
        private NexusValueProbe _probe;
        private RenderTexture _texture;

        [SetUp]
        public void SetUp()
        {
            MCPServerMethods.Init();
            _go = new GameObject("NexusSetPropertyLamp");
            _probe = ScriptableObject.CreateInstance<NexusValueProbe>();
            _probe.text = "old";
            _probe.numbers = new[] { 7, 8 };
            _probe.stage = new NexusValueProbe.Stage { stones = 2, title = "old" };
            _probe.target = _go;
            _texture = new RenderTexture(16, 16, 0);
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_go);
            Object.DestroyImmediate(_texture);
            AssetDatabase.DeleteAsset(AssetPath);
            if (_probe != null) Object.DestroyImmediate(_probe);
            AssetDatabase.DeleteAsset(PrefabPath);
        }

        [Test]
        public void SetProperty_StringNumberOnIntegerProperty_IsApplied()
        {
            AssertSet(_go, "m_Layer", "5");
            Assert.AreEqual(5, _go.layer);
        }

        [Test]
        public void SetProperty_StringBool_IsApplied()
        {
            AssertSet(_go, "m_IsActive", "false");
            Assert.IsFalse(_go.activeSelf);
        }

        [Test]
        public void SetProperty_TextOnIntegerProperty_FailsAndChangesNothing()
        {
            StringAssert.Contains("m_Layer", AssertRefused(_go, "m_Layer", "abc"));
            Assert.AreEqual(0, _go.layer);
        }

        [Test]
        public void SetProperty_FieldOnComponent_ErrorNamesTheComponent()
        {
            Light light = _go.AddComponent<Light>();
            float before = light.intensity;
            string error = AssertRefused(_go, "m_Intensity", 3);
            StringAssert.Contains("These components have it: Light.", error);
            StringAssert.Contains("component_name \"Light\"", error);
            Assert.AreEqual(before, light.intensity);
        }

        [Test]
        public void SetProperty_LooseNameOnGameObject_IsRefused()
        {
            StringAssert.Contains("The GameObject has 'm_Layer'.", AssertRefused(_go, "layer", 5));
            Assert.AreEqual(0, _go.layer);
            string error = AssertRefused(_go, "nope", 1);
            StringAssert.Contains("no component of it has one with that name", error);
            StringAssert.DoesNotContain("Transform", error);
        }

        [Test]
        public void SetProperty_ColourObject_IsNeverAFalseSuccess()
        {
            Light light = _go.AddComponent<Light>();
            Color before = light.color;
            JObject response = Set(light, "m_Color", new JObject { ["r"] = 1, ["g"] = 0, ["b"] = 0, ["a"] = 1 });
            AssertRefusedOrStored(response, light.color, before, new Color(1, 0, 0, 1));
        }

        [Test]
        public void SetProperty_Quaternion_IsNeverAFalseSuccess()
        {
            Quaternion before = _go.transform.localRotation;
            JObject response = Set(_go.transform, "m_LocalRotation", new JObject { ["x"] = 0, ["y"] = 1, ["z"] = 0, ["w"] = 0 });
            AssertRefusedOrStored(response, _go.transform.localRotation, before, new Quaternion(0, 1, 0, 0));
        }

        [Test]
        public void DateText_IsRefusedOrStoredExactly()
        {
            string name = _go.name;
            AssertRefusedOrStored(Set(_go, "m_Name", DateText), _go.name, name, DateText);
            AssertRefusedOrStored(Set(_probe, "stage", new JObject { ["title"] = DateText }), _probe.stage.title, "old", DateText);

            JObject answer = Result(Call("update_scriptable_object",
                new JObject { ["instance_id"] = _probe.GetRawId(), ["properties"] = new JObject { ["text"] = DateText } }));
            bool refused = answer["errors"].Any();
            Assert.AreEqual(refused ? "old" : DateText, _probe.text);
        }

        [Test]
        public void SetProperty_SceneObjectInSavedAsset_Fails()
        {
            var id = _go.GetRawId();
            _probe.target = null;
            AssertSet(_probe, "target", id);
            Assert.AreSame(_go, _probe.target);

            GameObject prefab = PrefabUtility.SaveAsPrefabAsset(_go, PrefabPath);
            _probe.target = prefab;
            AssetDatabase.CreateAsset(_probe, AssetPath);
            foreach (JToken value in new JToken[] { id, new JObject { ["instance_id"] = id } })
            {
                string error = AssertRefused(_probe, "target", value);
                StringAssert.Contains($"'target' is saved in a file, but '{_go.name}' is an object of a scene", error);
                Assert.AreSame(prefab, _probe.target);
            }
        }

        [Test]
        public void SetProperty_MissingArguments_Fail()
        {
            const string needs = "set_property needs instance_id, property_name and value. " + NothingChanged;
            var id = _go.GetRawId();
            foreach (JToken parameters in new JToken[]
            {
                JValue.CreateNull(),
                new JObject { ["property_name"] = "m_Layer", ["value"] = 5 },
                new JObject { ["instance_id"] = id, ["property_name"] = "m_Layer" },
                new JObject { ["instance_id"] = id, ["value"] = 5 },
                new JObject { ["instance_id"] = id, ["property_name"] = "", ["value"] = 5 },
                new JObject { ["instance_id"] = id, ["property_name"] = null, ["value"] = 5, ["component_name"] = "Transform" }
            })
                Assert.AreEqual(needs, ErrorOf(Call("set_property", parameters)));

            var gone = new GameObject("NexusSetPropertyGone");
            var goneId = gone.GetRawId();
            Object.DestroyImmediate(gone);
            Assert.AreEqual("Object not found. " + NothingChanged, ErrorOf(Call("set_property",
                new JObject { ["instance_id"] = goneId, ["property_name"] = "m_Layer", ["value"] = 5 })));
        }

        [Test]
        public void SetProperty_EmptyComponentName_CountsAsNone()
        {
            foreach (JToken none in new JToken[] { "", JValue.CreateNull() })
            {
                _go.layer = 0;
                JObject answer = Result(Set(_go, "m_Layer", 5, none));
                Assert.AreEqual("Property updated", (string)answer["message"]);
                Assert.AreEqual(5, _go.layer);
            }
        }

        [Test]
        public void SetProperty_FieldOnTwoComponents_NamesEachTypeOnce()
        {
            _go.AddComponent<BoxCollider>();
            _go.AddComponent<BoxCollider>();
            _go.AddComponent<SphereCollider>();
            string error = AssertRefused(_go, "m_IsTrigger", true);
            StringAssert.Contains("have it: BoxCollider, SphereCollider.", error);
            StringAssert.Contains("component_name \"BoxCollider\"", error);
            Assert.IsTrue(_go.GetComponents<Collider>().All(c => !c.isTrigger));
        }

        [Test]
        public void SetProperty_UnknownFieldOnComponent_Fails()
        {
            Assert.AreEqual($"Property 'nope' not found on Light '{_go.name}'. {NothingChanged}",
                AssertRefused(_go.AddComponent<Light>(), "nope", 1));
        }

        [Test]
        public void SetProperty_NumberTooLarge_Fails()
        {
            Camera camera = _go.AddComponent<Camera>();
            int before = camera.cullingMask;
            Assert.AreEqual($"'m_CullingMask' needs a whole number from -2147483648 to 2147483647, not 4294967295. {NothingChanged}",
                AssertRefused(camera, "m_CullingMask", 4294967295));
            Assert.AreEqual(before, camera.cullingMask);
        }

        [Test]
        public void SetProperty_NegativeArraySize_Fails()
        {
            StringAssert.Contains("numbers.Array.size", AssertRefused(_probe, "numbers.Array.size", -1));
            CollectionAssert.AreEqual(new[] { 7, 8 }, _probe.numbers);
        }

        [Test]
        public void UnsavedObjectInAnArrayOfAFile_Fails()
        {
            SavePrefabWith<MeshRenderer>();
            var material = new Material(Shader.Find("Hidden/InternalErrorShader")) { name = "NexusUnsaved" };
            try
            {
                const string reason = "'m_Materials.Array.data[0]' is saved in a file, but 'NexusUnsaved' is";
                var value = new JArray(material.GetRawId());
                MeshRenderer inFile = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath).GetComponent<MeshRenderer>();
                StringAssert.Contains(reason, AssertRefused(inFile, "m_Materials", value));

                JObject answer = Result(EditPrefab("MeshRenderer", new JObject { ["m_Materials"] = value }));
                Assert.AreEqual("Failed", (string)answer["status"]);
                StringAssert.Contains(reason, (string)answer["errors"].Single()["error"]);

                AssertSet(_go.GetComponent<MeshRenderer>(), "m_Materials", value);
                Assert.AreSame(material, _go.GetComponent<MeshRenderer>().sharedMaterial);
            }
            finally
            {
                Object.DestroyImmediate(material);
            }
        }

        [Test]
        public void SetProperty_ComponentId_EditsThatComponent()
        {
            Light light = _go.AddComponent<Light>();
            AssertSet(light, "m_Intensity", 2.5);
            Assert.AreEqual(2.5f, light.intensity);
            AssertSet(light, "intensity", 4);
            Assert.AreEqual(4f, light.intensity);
        }

        [Test]
        public void SetProperty_WithComponentName_BehavesLikeUpdateProperties()
        {
            Light light = _go.AddComponent<Light>();
            JObject answer = Result(Set(_go, "m_Color", "#FF0000", "Light"));
            Assert.AreEqual(1, (int)answer["updated_count"]);
            Assert.AreEqual(Color.red, light.color);

            answer = Result(Set(_go, "m_Color", "notacolour", "Light"));
            Assert.AreEqual(0, (int)answer["updated_count"]);
            Assert.AreEqual("m_Color", (string)answer["errors"].Single()["field"]);
            Assert.AreEqual(Color.red, light.color);

            Assert.AreEqual("Component not found", ErrorOf(Set(_go, "m_Color", "#FF0000", "Camera")));
        }

        [Test]
        public void SetProperty_NullWithComponentName_ClearsTheReference()
        {
            Camera camera = _go.AddComponent<Camera>();
            camera.targetTexture = _texture;
            JObject answer = Result(Set(_go, "m_TargetTexture", JValue.CreateNull(), "Camera"));
            Assert.AreEqual(1, (int)answer["updated_count"]);
            Assert.IsTrue(camera.targetTexture == null);
        }

        [Test]
        public void SetProperty_NumberOnEnumMaskAndArraySize_KeepsItsMeaning()
        {
            AssertSet(_probe, "level", 20);
            Assert.AreEqual(NexusValueProbe.Level.Mid, _probe.level);
            AssertSet(_probe, "numbers.Array.size", 3);
            Assert.AreEqual(3, _probe.numbers.Length);
            Camera camera = _go.AddComponent<Camera>();
            AssertSet(camera, "m_CullingMask", 5);
            Assert.AreEqual(5, camera.cullingMask);
        }

        [Test]
        public void SetProperty_NullWithoutComponentName_Fails()
        {
            StringAssert.StartsWith("set_property needs a value. To clear a reference, send null together with component_name",
                AssertRefused(_probe, "target", JValue.CreateNull()));
            Assert.AreSame(_go, _probe.target);
        }

        [Test]
        public void PrefabEdit_UsesTheSameNamesAndTypesAsUpdateProperties()
        {
            SavePrefabWith<Light>();
            JObject answer = Result(EditPrefab("Light", new JObject { ["INTENSITY"] = 3, ["m_Color"] = "#FF0000", ["nope"] = 1 }));
            Assert.AreEqual("Partial", (string)answer["status"]);
            Assert.AreEqual(2, (int)answer["updated_count"]);
            Assert.AreEqual("nope", (string)answer["errors"].Single()["field"]);
            Light saved = LoadSaved<Light>();
            Assert.AreEqual(3f, saved.intensity);
            Assert.AreEqual(Color.red, saved.color);
        }

        [Test]
        public void PrefabEdit_NothingUpdated_DoesNotSaveTheFile()
        {
            SavePrefabWith<Light>();
            AssertPrefabUntouched(() =>
            {
                JObject answer = Result(EditPrefab("Light", new JObject { ["nope"] = 1 }));
                Assert.AreEqual("Failed", (string)answer["status"]);
                Assert.AreEqual(NothingChanged, (string)answer["message"]);

                answer = Result(EditPrefab("Light", new JObject()));
                Assert.AreEqual("Success", (string)answer["status"]);
                Assert.AreEqual(0, (int)answer["updated_count"]);
                Assert.AreEqual(NothingChanged, (string)answer["message"]);
            });
        }

        [Test]
        public void PrefabEdit_PropertiesNoObject_Fails()
        {
            SavePrefabWith<Light>();
            AssertPrefabUntouched(() =>
            {
                foreach (JToken properties in new JToken[] { new JArray(1), JValue.CreateNull() })
                    Assert.AreEqual("'properties' must be a JSON object. " + NothingChanged, ErrorOf(EditPrefab("Light", properties)));
            });
        }

        [Test]
        public void PrefabEdit_RawNumberAndSceneObject()
        {
            SavePrefabWith<Camera>();
            JObject answer = Result(EditPrefab("Camera",
                new JObject { ["m_CullingMask"] = 5, ["m_TargetTexture"] = _texture.GetRawId() }));
            Assert.AreEqual("Partial", (string)answer["status"]);
            JToken error = answer["errors"].Single();
            Assert.AreEqual("m_TargetTexture", (string)error["field"]);
            StringAssert.Contains("Unity would store null", (string)error["error"]);
            Assert.AreEqual(5, LoadSaved<Camera>().cullingMask);
        }

        /// <summary>Sends a value that must be refused, checks that the object is as before, and returns the error text.</summary>
        private static string AssertRefused(Object target, string property, JToken value)
        {
            string before = EditorJsonUtility.ToJson(target);
            string error = ErrorOf(Set(target, property, value));
            StringAssert.EndsWith(NothingChanged, error);
            Assert.AreEqual(before, EditorJsonUtility.ToJson(target));
            return error;
        }

        private static void AssertSet(Object target, string property, JToken value)
        {
            JObject answer = Result(Set(target, property, value));
            Assert.AreEqual("Success", (string)answer["status"]);
            Assert.AreEqual("Property updated", (string)answer["message"]);
        }

        private static void AssertRefusedOrStored<T>(JObject response, T now, T before, T wanted)
        {
            Assert.AreEqual(response["error"] != null ? before : wanted, now, response.ToString(Formatting.None));
        }

        private void SavePrefabWith<T>() where T : Component
        {
            _go.AddComponent<T>();
            PrefabUtility.SaveAsPrefabAsset(_go, PrefabPath);
        }

        private static T LoadSaved<T>() where T : Component
        {
            AssetDatabase.ImportAsset(PrefabPath, ImportAssetOptions.ForceUpdate);
            return AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath).GetComponent<T>();
        }

        private static void AssertPrefabUntouched(Action edit)
        {
            byte[] bytes = File.ReadAllBytes(PrefabPath);
            DateTime time = File.GetLastWriteTimeUtc(PrefabPath);
            edit();
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(PrefabPath));
            Assert.AreEqual(time, File.GetLastWriteTimeUtc(PrefabPath));
        }

        private static JObject EditPrefab(string component, JToken properties) => Call("edit_prefab_asset",
            new JObject { ["path"] = PrefabPath, ["component_name"] = component, ["properties"] = properties });

        private static JObject Set(Object target, string property, JToken value, JToken component = null)
        {
            var parameters = new JObject { ["instance_id"] = target.GetRawId(), ["property_name"] = property, ["value"] = value };
            if (component != null) parameters["component_name"] = component;
            return Call("set_property", parameters);
        }

        private static JObject Result(JObject response)
        {
            Assert.IsNull(response["error"], response.ToString(Formatting.None));
            return (JObject)response["result"];
        }

        private static string ErrorOf(JObject response)
        {
            Assert.IsNotNull(response["error"], response.ToString(Formatting.None));
            return (string)response["error"]["message"];
        }

        private static JObject Call(string method, JToken parameters)
        {
            var request = new JObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = method, ["params"] = parameters };
            return JObject.Parse(MCPServerMethods.ProcessJsonRpc(request.ToString(Formatting.None)));
        }
    }
}
