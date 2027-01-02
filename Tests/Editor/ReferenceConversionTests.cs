// Tests that an object reference finds the object that the field needs, and that it never guesses between several.
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Object = UnityEngine.Object;

namespace UnityMCP.Editor.Tests
{
    public class ReferenceConversionTests
    {
        internal const string Folder = "Assets/NexusReferenceTests";
        private const string SheetPath = Folder + "/Sheet.asset";
        private const string TwinsPath = Folder + "/Twins.asset";
        private const string LampPath = Folder + "/Lamp.prefab";
        private readonly List<Object> _made = new List<Object>();
        private NexusReferenceProbe _probe;

        [SetUp]
        public void SetUp()
        {
            MCPServerMethods.Init();
            _probe = ScriptableObject.CreateInstance<NexusReferenceProbe>();
        }

        [TearDown]
        public void TearDown()
        {
            AssetDatabase.DeleteAsset(Folder);
            foreach (Object made in _made.Append(_probe))
                if (made != null) Object.DestroyImmediate(made);
            _made.Clear();
        }

        [Test]
        public void SpriteByGuidString_AssignsTheSprite()
        {
            string ring = CreateTexture("Ring", TextureImporterType.Sprite);
            string guid = AssetDatabase.AssetPathToGUID(ring);
            foreach (string value in new[] { $"\"{guid}\"", $"\"{guid.ToUpperInvariant()}\"", $"{{\"guid\":\"{guid}\"}}", $"{{\"path\":\"{ring}\"}}" })
            {
                _probe.icon = null;
                AssertWritten("icon", value, Load<Sprite>(ring), () => _probe.icon);
            }
        }

        [Test]
        public void SpriteByPath_TextureNotSprite_FailsAndKeepsOldReference()
        {
            _probe.icon = Load<Sprite>(CreateTexture("Ring", TextureImporterType.Sprite));
            string plain = CreateTexture("Plain", TextureImporterType.Default);
            string id = IdOf(Load<Texture2D>(plain));
            foreach (string value in new[] { $"\"{plain}\"", id, $"{{\"path\":\"{plain}\",\"name\":\"x\"}}" })
                Assert.AreEqual($"'icon' needs a Sprite; '{plain}' has only: Texture2D. The texture is not imported as a sprite. Nexus cannot change "
                    + $"import settings: in '{plain}.meta' set textureType to 8 and spriteMode to 1, call refresh_assets, then send the value again.",
                    AssertFails("icon", value));
            StringAssert.EndsWith("has only: Texture2D.", AssertFails("lamp", $"\"{plain}\""));
        }

        [Test]
        public void SeveralSprites_FailsAndListsTheNames()
        {
            CreateSheet(SheetPath, "b", "a");
            _probe.icon = SpriteIn(SheetPath, "b");
            Assert.AreEqual($"'icon' needs a Sprite; '{SheetPath}' has 2 that fit: a, b. Send {{\"path\": \"{SheetPath}\", \"name\": \"a\"}}.",
                AssertFails("icon", $"\"{SheetPath}\""));
        }

        [Test]
        public void SpriteByPathAndName_AssignsThatSprite()
        {
            CreateSheet(SheetPath, "a", "b");
            Sprite b = SpriteIn(SheetPath, "b");
            string guid = AssetDatabase.AssetPathToGUID(SheetPath);
            foreach (string file in new[] { $"\"path\":\"{SheetPath}\"", $"\"guid\":\"{guid}\"", $"\"type\":\"Sprite\",\"path\":\"{SheetPath}\"" })
            {
                _probe.icon = null;
                AssertWritten("icon", $"{{{file},\"name\":\"b\"}}", b, () => _probe.icon);
            }
            foreach (string name in new[] { "x", "B" })
                Assert.AreEqual($"'icon': '{SheetPath}' has no Sprite with the name \"{name}\". It has: a, b.",
                    AssertFails("icon", PathAndName(SheetPath, name)));
            StringAssert.EndsWith("has only: Sprite, Texture2D.", AssertFails("lamp", PathAndName(SheetPath, "a")));
        }

        [Test]
        public void MainObjectStillWins()
        {
            string ring = CreateTexture("Ring", TextureImporterType.Sprite);
            var texture = Load<Texture2D>(ring);
            AssertWritten("picture", $"\"{ring}\"", texture, () => _probe.picture);
            AssertWritten("anything", $"\"{ring}\"", texture, () => _probe.anything);
            AssertWritten("anything", IdOf(Load<Sprite>(ring)), Load<Sprite>(ring), () => _probe.anything);
            AssertWritten("anything", $"\"{AssetDatabase.AssetPathToGUID(ring)}\"", texture, () => _probe.anything);
        }

        [Test]
        public void PrefabPath_AssignsItsComponent()
        {
            GameObject lamp = CreateLampPrefab();
            AssertWritten("lamp", $"\"{LampPath}\"", lamp.GetComponent<Light>(), () => _probe.lamp);
            AssertWritten("target", $"\"{LampPath}\"", lamp, () => _probe.target);
            string hint = $"these children have one: Bulb. Send {{\"path\": \"{LampPath}\", \"name\": \"Bulb\"}}.";
            Assert.AreEqual($"'shape' needs a Collider; the root of '{LampPath}' has none, but {hint}", AssertFails("shape", $"\"{LampPath}\""));
            AssertWritten("shape", PathAndName(LampPath, "Bulb"), lamp.GetComponentInChildren<Collider>(), () => _probe.shape);
            Assert.AreEqual($"'mesh' needs a Mesh; '{LampPath}' has only: BoxCollider, GameObject, Light, Transform.", AssertFails("mesh", $"\"{LampPath}\""));
        }

        [Test]
        public void PrefabRootWithSeveralThatFit_IsNotGuessed()
        {
            GameObject lamp = CreateLampPrefab(typeof(BoxCollider), typeof(SphereCollider));
            string path = AssertFails("shape", $"\"{LampPath}\"");
            StringAssert.Contains("the GameObject 'Lamp' has 2 that fit: BoxCollider", path);
            StringAssert.Contains(IdOf(lamp.GetComponent<SphereCollider>()), path);
            AssetDatabase.TryGetGUIDAndLocalFileIdentifier(lamp, out string guid, out long fileId);
            Assert.AreEqual(path, AssertFails("shape", $"{{\"guid\":\"{guid}\",\"file_id\":{fileId}}}"));
        }

        [Test]
        public void OtherObjectsOfAPrefabFile_AndHelperClips()
        {
            CreateLampPrefab();
            var mesh = new Mesh { name = "Glass" };
            AssetDatabase.AddObjectToAsset(mesh, LampPath);
            AssetDatabase.SaveAssets();
            AssertWritten("mesh", $"\"{LampPath}\"", mesh, () => _probe.mesh);

            CreateSheet(SheetPath, "a", "__preview__a");
            AssertWritten("icon", $"\"{SheetPath}\"", SpriteIn(SheetPath, "a"), () => _probe.icon);
            StringAssert.EndsWith("It has: a.", AssertFails("icon", PathAndName(SheetPath, "__preview__a")));
        }

        [Test]
        public void CreateHierarchy_PrefabPath_AssignsItsComponent()
        {
            Rigidbody body = CreateLampPrefab(typeof(Rigidbody)).GetComponent<Rigidbody>();
            JObject answer = Result(Call("create_hierarchy", "{\"tree\":{\"name\":\"NexusReferenceJoint\",\"components\":[\"HingeJoint\"],"
                + $"\"properties\":{{\"HingeJoint\":{{\"m_ConnectedBody\":\"{LampPath}\"}}}}}}}}"));
            GameObject made = GameObject.Find("NexusReferenceJoint");
            _made.Add(made);
            Assert.AreEqual(body, made.GetComponent<HingeJoint>().connectedBody, answer.ToString(Formatting.None));
        }

        [Test]
        public void ObjectInsideAPrefabFile_ById()
        {
            GameObject lamp = CreateLampPrefab();
            Collider bulb = lamp.GetComponentInChildren<Collider>();
            AssertWritten("shape", IdOf(bulb), bulb, () => _probe.shape);
            _probe.shape = null;
            AssertWritten("shape", IdOf(bulb.gameObject), bulb, () => _probe.shape);
            StringAssert.StartsWith("'lamp' needs a Light, not the GameObject 'Bulb'.", AssertFails("lamp", IdOf(bulb.gameObject)));
            StringAssert.StartsWith("'target' needs a GameObject, not the BoxCollider 'Bulb'.", AssertFails("target", IdOf(bulb)));
        }

        [Test]
        public void GameObjectId_AssignsItsComponent()
        {
            GameObject door = Make("Door", typeof(Light));
            Light light = door.GetComponent<Light>();
            AssertWritten("lamp", IdOf(door), light, () => _probe.lamp);
            AssertWritten("target", IdOf(light), door, () => _probe.target);
            AssertWritten("place", IdOf(light), door.transform, () => _probe.place);
            AssertWritten("any", IdOf(light), light, () => _probe.any);
        }

        [Test]
        public void GameObjectWithoutTheComponent_FailsAndListsWhatItHas()
        {
            _probe.lamp = Make("Old", typeof(Light)).GetComponent<Light>();
            GameObject door = Make("Door", typeof(BoxCollider), typeof(BoxCollider));
            Assert.AreEqual("'lamp' needs a Light; the GameObject 'Door' has: Transform, BoxCollider.", AssertFails("lamp", IdOf(door)));
        }

        [TestCase(typeof(BoxCollider), typeof(SphereCollider))]
        [TestCase(typeof(BoxCollider), typeof(BoxCollider))]
        public void SeveralComponents_FailsAndListsTheirIds(Type first, Type second)
        {
            Collider[] both = Make("Door", first, second).GetComponents<Collider>();
            _probe.shape = Make("Old", typeof(BoxCollider)).GetComponent<Collider>();
            Assert.AreEqual($"'shape' needs a Collider; the GameObject 'Door' has 2 that fit: {first.Name} (instance_id {IdOf(both[0])}), "
                + $"{second.Name} (instance_id {IdOf(both[1])}). Send the instance_id of one of them.", AssertFails("shape", IdOf(both[0].gameObject)));
            AssertWritten("shape", IdOf(both[1]), both[1], () => _probe.shape);
        }

        [Test]
        public void LongLists_AreCut()
        {
            GameObject door = Make("Door", Enumerable.Repeat(typeof(BoxCollider), 22).ToArray());
            StringAssert.EndsWith(" and 2 more. Send the instance_id of one of them.", AssertFails("shape", IdOf(door)));
            CreateSheet(SheetPath, Enumerable.Range(10, 23).Select(i => $"s{i}").ToArray());
            string error = AssertFails("icon", $"\"{SheetPath}\"");
            StringAssert.Contains("has 23 that fit: s10, s11,", error);
            StringAssert.Contains("s28, s29 and 3 more. Send ", error);
        }

        [Test]
        public void IdLongerThan32Bits_IsNotCut()
        {
            GameObject door = Make("Door");
            string tooLong = (door.GetRawId() + 4294967296L).ToString(CultureInfo.InvariantCulture);
            foreach (string value in new[] { tooLong, $"\"{tooLong}\"", $"{{\"instance_id\":{tooLong}}}" })
                StringAssert.StartsWith($"'target': no object has the instance_id {tooLong.Trim('"')}", AssertFails("target", value).Replace("\"", ""));
        }

        [Test]
        public void SceneObjectInSavedAsset_Fails()
        {
            GameObject lamp = CreateLampPrefab();
            GameObject door = Make("Door", typeof(Light));
            string path = Folder + "/Probe.asset";
            AssetDatabase.CreateAsset(_probe, path);
            const string reason = " is saved in a file, but 'Door' is an object of a scene or was never saved. Unity would store null.";
            Assert.AreEqual("'target'" + reason, AssertFails("target", IdOf(door)));
            Assert.AreEqual("'target'" + reason, AssertFails("target", IdOf(door.GetComponent<Light>())));
            Assert.AreEqual("'lamp'" + reason, AssertFails("lamp", IdOf(door)));
            AssertWritten("target", IdOf(lamp), lamp, () => _probe.target);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            Assert.AreEqual(Load<GameObject>(LampPath), Load<NexusReferenceProbe>(path).target);
        }

        [Test]
        public void SceneObjectInPrefabEdit_Fails()
        {
            string path = Folder + "/Joint.prefab";
            MakeFolder();
            PrefabUtility.SaveAsPrefabAsset(Make("Joint", typeof(HingeJoint)), path);
            GameObject door = Make("Door", typeof(Rigidbody));
            string answer = Call("edit_prefab_asset", $"{{\"path\":\"{path}\",\"component_name\":\"HingeJoint\",\"properties\":{{\"m_ConnectedBody\":{IdOf(door)}}}}}")
                .ToString(Formatting.None);
            StringAssert.Contains("'m_ConnectedBody' is saved in a file, but 'Door' is an object of a scene", answer);
        }

        [Test]
        public void OpenPrefab_TakesItsOwnObjectsOnly()
        {
            string path = Folder + "/Joint.prefab";
            MakeFolder();
            GameObject joint = Make("Joint", typeof(HingeJoint));
            new GameObject("Part", typeof(Rigidbody)).transform.SetParent(joint.transform);
            PrefabUtility.SaveAsPrefabAsset(joint, path);
            GameObject door = Make("Door", typeof(Rigidbody));
            try
            {
                GameObject root = PrefabStageUtility.OpenPrefab(path).prefabContentsRoot;
                Rigidbody part = root.transform.Find("Part").GetComponent<Rigidbody>();
                JObject Send(Object body) => Result(Call("update_component", $"{{\"instance_id\":{IdOf(root)},\"component_name\":\"HingeJoint\","
                    + $"\"properties\":{{\"m_ConnectedBody\":{IdOf(body)}}}}}"));
                Assert.AreEqual(1, (int)Send(part.gameObject)["updated_count"]);
                Assert.AreEqual(part, root.GetComponent<HingeJoint>().connectedBody);
                StringAssert.Contains("Unity would store null", Send(door).ToString(Formatting.None));
                Assert.AreEqual(part, root.GetComponent<HingeJoint>().connectedBody);
            }
            finally
            {
                StageUtility.GoToMainStage();
            }
        }

        [Test]
        public void ReadAnswer_CanBeSentBack()
        {
            CreateSheet(SheetPath, "a", "b");
            Sprite b = SpriteIn(SheetPath, "b");
            GameObject door = Make("Door");
            _probe.icon = b;
            _probe.target = door;
            JObject read = Read();
            Assert.AreEqual(SheetPath, (string)read["icon"]["path"]);
            CollectionAssert.AreEqual(new[] { "instance_id", "name", "type", "path" }, ((JObject)read["icon"]).Properties().Select(p => p.Name));
            CollectionAssert.AreEqual(new[] { "instance_id", "name", "type" }, ((JObject)read["target"]).Properties().Select(p => p.Name));

            _probe.icon = null;
            _probe.target = null;
            AssertWritten("icon", read["icon"].ToString(Formatting.None), b, () => _probe.icon);
            AssertWritten("target", read["target"].ToString(Formatting.None), door, () => _probe.target);
            _probe.icon = null;
            AssertWritten("icon", PathAndName((string)read["icon"]["path"], (string)read["icon"]["name"]), b, () => _probe.icon);
        }

        [Test]
        public void ReferencesInsideAnArray_AreFound()
        {
            CreateSheet(SheetPath, "a", "b");
            string ring = CreateTexture("Ring", TextureImporterType.Sprite);
            string plain = CreateTexture("Plain", TextureImporterType.Default);
            string second = PathAndName(SheetPath, "a");
            JObject answer = Update("icons", $"[\"{ring}\",{second}]");
            Assert.AreEqual(1, (int)answer["updated_count"], answer.ToString(Formatting.None));
            var expected = new[] { Load<Sprite>(ring), SpriteIn(SheetPath, "a") };
            CollectionAssert.AreEqual(expected, _probe.icons);

            StringAssert.StartsWith("'icons.Array.data[1]' needs a Sprite", AssertFails("icons", $"[{second},\"{plain}\",null]"));
            CollectionAssert.AreEqual(expected, _probe.icons);
        }

        [Test]
        public void FormsThatMeanNothing_Fail()
        {
            CreateSheet(SheetPath, "a", "b");
            _probe.icon = SpriteIn(SheetPath, "a");
            string path = $"\"path\":\"{SheetPath}\"";
            string guid = $"\"guid\":\"{AssetDatabase.AssetPathToGUID(SheetPath)}\"";
            foreach (string value in new[]
            {
                $"{{{path},{guid}}}", $"{{{path},\"file_id\":1}}", $"{{{path},\"colour\":1}}", $"{{{path},\"name\":\"\"}}", $"{{{path},\"name\":5}}",
                $"{{{path},\"name\":null}}", "{\"name\":\"a\"}", "{\"file_id\":1}", "{\"type\":\"Sprite\"}", "{\"path\":\"\"}", "{\"path\":null}",
                "{\"guid\":5}", "{\"guid\":null,\"file_id\":1}", "{}", "true", "1.5", "[1]"
            })
            {
                string error = AssertFails("icon", value);
                StringAssert.StartsWith("'icon' needs a reference: an instance_id, an asset path, a GUID, {\"path\", \"name\"}, {\"guid\", \"name\"}, {\"guid\", \"file_id\"} or null, not ", error);
            }
            StringAssert.IsMatch("needs a reference|with the name", AssertFails("icon", $"{{{path},\"name\":\"2026-12-24T15:02:11Z\"}}"));
        }

        [Test]
        public void NoAssetThere_Fails()
        {
            StringAssert.StartsWith("'icon': no asset at \"Assets/None.png\".", AssertFails("icon", PathAndName("Assets/None.png", "a")));
            StringAssert.StartsWith("'icon': no asset at \"Assets/None.unity\".", AssertFails("icon", "\"Assets/None.unity\""));
            foreach (string text in new[] { "+5", " 5", "0x10", "5\\n" })
                StringAssert.StartsWith($"'icon': no asset at \"{text}\".", AssertFails("icon", $"\"{text}\""));
            string ring = CreateTexture("Ring", TextureImporterType.Sprite);
            string guid = AssetDatabase.AssetPathToGUID(ring);
            AssetDatabase.DeleteAsset(ring);
            foreach (string value in new[] { $"\"{guid}\"", $"{{\"guid\":\"{guid}\",\"name\":\"Ring\"}}", $"{{\"guid\":\"{guid}\",\"file_id\":1}}" })
                Assert.AreEqual($"'icon': no asset has the guid \"{guid}\".", AssertFails("icon", value));
        }

        [Test]
        public void GuidAndFileId_IgnoreOtherKeys()
        {
            CreateSheet(SheetPath, "a", "b");
            Sprite b = SpriteIn(SheetPath, "b");
            AssetDatabase.TryGetGUIDAndLocalFileIdentifier(b, out string guid, out long fileId);
            string file = $"\"guid\":\"{guid}\",\"file_id\":";
            foreach (string value in new[] { $"{{{file}{fileId}}}", $"{{{file}\"{fileId}\"}}", $"{{{file}{fileId},\"name\":\"a\",\"type\":\"Texture2D\",\"path\":5}}" })
            {
                _probe.icon = null;
                AssertWritten("icon", value, b, () => _probe.icon);
            }
        }

        [Test]
        public void MainAssetId_WorksLikeItsPath()
        {
            CreateSheet(SheetPath, "a", "b");
            string ring = CreateTexture("Ring", TextureImporterType.Sprite);
            AssertWritten("icon", IdOf(Load<Texture2D>(ring)), Load<Sprite>(ring), () => _probe.icon);
            GameObject lamp = CreateLampPrefab();
            AssertWritten("lamp", IdOf(lamp), lamp.GetComponent<Light>(), () => _probe.lamp);
            StringAssert.Contains("needs a Texture2D, not the Sprite 'a'", AssertFails("picture", IdOf(SpriteIn(SheetPath, "a"))));
        }

        [Test]
        public void NegativeIdInAnotherCulture_IsFound()
        {
            GameObject door = Make("Door");
            string id = IdOf(door);
            string[] values = { id, $"\"{id}\"", $"{{\"instance_id\":{id}}}" };
            var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
            culture.NumberFormat.NegativeSign = "\u2212";
            CultureInfo before = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = culture;
                foreach (string value in values)
                {
                    _probe.target = null;
                    AssertWritten("target", value, door, () => _probe.target);
                }
                StringAssert.Contains("instance_id -5.", AssertFails("target", "-5"));
            }
            finally
            {
                CultureInfo.CurrentCulture = before;
            }
            TestContext.WriteLine($"The id of the living object was {id}.");
        }

        [Test]
        public void NumbersAsText_AreNotGuessed()
        {
            GameObject door = Make("Door");
            foreach (string zero in new[] { "\"0\"", "\"-0\"", "\"00\"", "0", "{\"instance_id\":\"00\"}" })
            {
                _probe.target = door;
                Assert.AreEqual(1, (int)Update("target", zero)["updated_count"], zero);
                Assert.IsTrue(_probe.target == null, zero);
            }
            _probe.target = door;
            const string tooLong = "99999999999999999999";
            foreach (string value in new[] { $"\"{tooLong}\"", tooLong, $"{{\"instance_id\":\"{tooLong}\"}}", "{\"instance_id\":1.5}", "{\"instance_id\":true}" })
                StringAssert.Contains("no object has the instance_id", AssertFails("target", value));
            StringAssert.Contains("no asset has the guid", AssertFails("target", "\"00000000000000000000000000000001\""));
        }

        [Test]
        public void SeveralWithTheSameName_Fails()
        {
            CreateSheet(TwinsPath, "twin", "twin");
            string error = AssertFails("icon", PathAndName(TwinsPath, "twin"));
            StringAssert.StartsWith($"'icon' needs a Sprite; '{TwinsPath}' has 2 with the name \"twin\": Sprite (file_id ", error);
            StringAssert.EndsWith("). Send {\"guid\", \"file_id\"} of one of them; unity_asset_manager explore lists them.", error);
            StringAssert.Contains("has 2 that fit: twin. Send ", AssertFails("icon", $"\"{TwinsPath}\""));
        }

        [Test]
        public void FolderAndSceneFile_Fail()
        {
            MakeFolder();
            string scene = Folder + "/Empty.unity";
            File.WriteAllText(scene, "%YAML 1.1\n%TAG !u! tag:unity3d.com,2011:\n");
            AssetDatabase.ImportAsset(scene);
            AssetDatabase.TryGetGUIDAndLocalFileIdentifier(AssetDatabase.LoadMainAssetAtPath(scene), out string guid, out long fileId);
            Assert.AreEqual($"'icon' needs a Sprite; '{Folder}' has only: DefaultAsset.", AssertFails("icon", $"\"{Folder}\""));
            Assert.AreEqual($"'icon' needs a Sprite; '{scene}' has only: SceneAsset.", AssertFails("icon", $"\"{scene}\""));
            AssertWritten("anything", $"{{\"guid\":\"{guid}\",\"file_id\":{fileId}}}", AssetDatabase.LoadMainAssetAtPath(scene), () => _probe.anything);
        }

        [Test]
        public void BuiltInSprite_CanBeSentBack()
        {
            var sprite = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/UISprite.psd");
            _probe.icon = sprite;
            JToken read = Read()["icon"];
            _probe.icon = null;
            AssertWritten("icon", PathAndName((string)read["path"], (string)read["name"]), sprite, () => _probe.icon);
        }

        /// <summary>Writes a small PNG, imports it with this type, and returns its path. Delete <see cref="Folder"/> afterwards.</summary>
        internal static string CreateTexture(string name, TextureImporterType type)
        {
            MakeFolder();
            string path = $"{Folder}/{name}.png";
            var texture = new Texture2D(4, 4);
            File.WriteAllBytes(path, texture.EncodeToPNG());
            Object.DestroyImmediate(texture);
            AssetDatabase.ImportAsset(path);
            var importer = (TextureImporter)AssetImporter.GetAtPath(path);
            importer.textureType = type;
            if (type == TextureImporterType.Sprite) importer.spriteImportMode = SpriteImportMode.Single;
            importer.SaveAndReimport();
            return path;
        }

        private static void CreateSheet(string path, params string[] names)
        {
            MakeFolder();
            var texture = new Texture2D(4, 4);
            AssetDatabase.CreateAsset(texture, path);
            foreach (string name in names)
            {
                Sprite sprite = Sprite.Create(texture, new Rect(0, 0, 2, 2), Vector2.zero);
                sprite.name = name;
                AssetDatabase.AddObjectToAsset(sprite, path);
            }
            AssetDatabase.SaveAssets();
        }

        private GameObject CreateLampPrefab(params Type[] extra)
        {
            MakeFolder();
            GameObject lamp = Make("Lamp", extra.Append(typeof(Light)).ToArray());
            new GameObject("Bulb", typeof(BoxCollider)).transform.SetParent(lamp.transform);
            return PrefabUtility.SaveAsPrefabAsset(lamp, LampPath);
        }

        private static void MakeFolder()
        {
            if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder("Assets", Path.GetFileName(Folder));
        }

        private GameObject Make(string name, params Type[] components)
        {
            var go = new GameObject(name, components);
            _made.Add(go);
            return go;
        }

        private static T Load<T>(string path) where T : Object => AssetDatabase.LoadAssetAtPath<T>(path);

        private static Sprite SpriteIn(string path, string name) => AssetDatabase.LoadAllAssetsAtPath(path).OfType<Sprite>().First(s => s.name == name);

        private static string IdOf(Object obj) => obj.GetRawId().ToString(CultureInfo.InvariantCulture);

        private static string PathAndName(string path, string name) => $"{{\"path\":\"{path}\",\"name\":\"{name}\"}}";

        private void AssertWritten(string field, string value, Object expected, Func<Object> stored)
        {
            JObject answer = Update(field, value);
            Assert.AreEqual(1, (int)answer["updated_count"], answer.ToString(Formatting.None));
            Assert.AreEqual(0, answer["errors"].Count());
            Assert.IsTrue(expected != null);
            Assert.AreEqual(expected, stored(), value);
        }

        /// <summary>Sends one value that must be refused, checks that nothing changed, and returns the error text.</summary>
        private string AssertFails(string field, string value)
        {
            string before = EditorJsonUtility.ToJson(_probe);
            JObject answer = Update(field, value);
            string text = answer.ToString(Formatting.None);
            Assert.AreEqual(0, (int)answer["updated_count"], text);
            Assert.AreEqual(field, (string)answer["errors"].Single()["field"], text);
            Assert.AreEqual(before, EditorJsonUtility.ToJson(_probe));
            return (string)answer["errors"][0]["error"];
        }

        private JObject Update(string field, string value) =>
            Result(Call("update_scriptable_object", $"{{\"instance_id\":\"{IdOf(_probe)}\",\"properties\":{{\"{field}\":{value}}}}}"));

        private JObject Read() => Result(Call("read_scriptable_object", $"{{\"instance_id\":{IdOf(_probe)}}}"));

        private static JObject Result(JObject response)
        {
            Assert.IsNotNull(response["result"], response.ToString(Formatting.None));
            return (JObject)response["result"];
        }

        private static JObject Call(string method, string parameters) =>
            JObject.Parse(MCPServerMethods.ProcessJsonRpc($"{{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"{method}\",\"params\":{parameters}}}"));
    }
}
