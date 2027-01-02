// Tests that a name or an outdated id never leads to another object than the one that was read.
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace UnityMCP.Editor.Tests
{
    public class ReferenceNameTests
    {
        private const string Folder = ReferenceConversionTests.Folder;
        private readonly List<GameObject> _made = new List<GameObject>();
        private NexusReferenceProbe _probe;

        [SetUp]
        public void CreateProbe()
        {
            MCPServerMethods.Init();
            AssetDatabase.CreateFolder("Assets", Folder.Substring("Assets/".Length));
            _probe = ScriptableObject.CreateInstance<NexusReferenceProbe>();
        }

        [TearDown]
        public void DeleteProbe()
        {
            Object.DestroyImmediate(_probe);
            foreach (GameObject made in _made.Where(m => m != null)) Object.DestroyImmediate(made);
            _made.Clear();
            Selection.activeObject = null;
            AssetDatabase.DeleteAsset(Folder);
        }

        [Test]
        public void MainObjectWithTheSameName_IsNotGuessed()
        {
            foreach (Sprite sprite in new[] { Ring("Ring"), Sheet("Main", "Main")[0] })
            {
                string path = AssetDatabase.GetAssetPath(sprite);
                AssertComesBack("anything", sprite, WithoutId(Read("anything", sprite)));
                foreach (JObject sent in new[]
                {
                    new JObject { ["path"] = path }, new JObject { ["guid"] = AssetDatabase.AssetPathToGUID(path) }, new JObject { ["path"] = path, ["type"] = "Mesh" }
                })
                {
                    sent["name"] = sprite.name;
                    string error = Refused("anything", sent);
                    StringAssert.StartsWith($"'anything' needs a Object; '{path}' has 2 with the name \"{sprite.name}\": Sprite (file_id {FileIdOf(sprite)}), Texture2D (file_id ", error);
                    StringAssert.EndsWith("). Send {\"guid\", \"file_id\"} of one of them; unity_asset_manager explore lists them.", error);
                }
            }
        }

        [Test]
        public void ChildWithTheNameOfItsPrefab_IsNotGuessed()
        {
            GameObject made = Make("Tree", typeof(Light));
            new GameObject("Tree", typeof(BoxCollider)).transform.SetParent(made.transform);
            GameObject tree = PrefabUtility.SaveAsPrefabAsset(made, Folder + "/Tree.prefab");
            JObject child = WithoutId(Read("target", tree.transform.GetChild(0).gameObject));
            StringAssert.Contains("has 2 with the name \"Tree\": GameObject (file_id ", Refused("target", child));
            AssertComesBack("anything", tree.GetComponent<Light>(), WithoutId(Read("anything", tree.GetComponent<Light>())));
        }

        [Test]
        public void OutdatedId_GivesWayToThePath()
        {
            Sprite ring = Ring("Ring");
            Sprite other = Ring("Other");
            GameObject gone = Make("Gone");
            JToken dead = gone.GetRawId();
            Object.DestroyImmediate(gone);
            JObject read = Read("icon", ring);
            string guid = AssetDatabase.AssetPathToGUID((string)read["path"]);
            foreach (JToken id in new JToken[] { other.texture.GetRawId(), other.GetRawId(), Make("Door").GetRawId(), dead })
            {
                read["instance_id"] = id;
                AssertComesBack("icon", ring, read);
                AssertComesBack("icon", ring, new JObject { ["instance_id"] = id, ["guid"] = guid, ["name"] = "Ring" });
                AssertComesBack("icon", ring, new JObject { ["instance_id"] = id, ["guid"] = guid, ["file_id"] = FileIdOf(ring) });
            }
            read["name"] = "";
            StringAssert.Contains("needs a reference", Refused("icon", read));
            StringAssert.Contains("no asset at", Refused("icon", new JObject { ["instance_id"] = ring.GetRawId(), ["name"] = "Ring", ["path"] = "Assets/None.png" }));
        }

        [Test]
        public void IdOfAnotherObjectInTheFile_GivesWayToTheName()
        {
            Sprite[] sheet = Sheet("Sheet", "a", "b");
            JObject read = Read("icon", sheet[1]);
            read["instance_id"] = sheet[0].GetRawId();
            AssertComesBack("icon", sheet[1], read);
            read.Remove("name");
            AssertComesBack("icon", sheet[0], read);
            read["name"] = "c";
            StringAssert.Contains("has no Sprite with the name \"c\". It has: a, b.", Refused("icon", read));
        }

        [Test]
        public void IdOfAnotherTypeWithTheSameName_GivesWayToTheType()
        {
            Sprite ring = Ring("Ring");
            GameObject lamp = PrefabUtility.SaveAsPrefabAsset(Make("Lamp", typeof(Light)), Folder + "/Lamp.prefab");
            foreach (var (right, wrong) in new (Object, Object)[] { (ring, ring.texture), (lamp.GetComponent<Light>(), lamp.transform) })
            {
                JObject read = Read("anything", right);
                read["instance_id"] = wrong.GetRawId();
                AssertComesBack("anything", right, read);
                read.Remove("type");
                AssertComesBack("anything", wrong, read);
            }
        }

        [Test]
        public void NameThatIsNull_CountsAsNotSentNextToAnId()
        {
            Sprite ring = Ring("Ring");
            JObject read = Read("icon", ring);
            read["name"] = null;
            AssertComesBack("icon", ring, read);
            read["instance_id"] = Make("Door").GetRawId();
            AssertComesBack("icon", ring, read);
            StringAssert.Contains("needs a reference", Refused("icon", WithoutId(read)));
        }

        [Test]
        public void IdThatIsNullOrZero_ClearsNextToOtherKeys()
        {
            Sprite ring = Ring("Ring");
            foreach (JObject sent in NextToOtherKeys(ring, JValue.CreateNull(), 0, "0"))
            {
                _probe.icon = ring;
                Assert.AreEqual(1, (int)Write("icon", sent)["updated_count"], sent.ToString());
                Assert.IsTrue(_probe.icon == null, sent.ToString());
            }
        }

        [Test]
        public void IdThatIsNoWholeNumber_IsAnErrorNextToOtherKeys()
        {
            foreach (JObject sent in NextToOtherKeys(Ring("Ring"), 1.5, "abc", true))
                StringAssert.Contains("no object has the instance_id", Refused("icon", sent));
        }

        [Test]
        public void IdNextToThePathOfAnAsset_IsNotGuessed()
        {
            var door = Make("Door").GetRawId();
            StringAssert.Contains("no asset at", Refused("target", new JObject { ["instance_id"] = door, ["path"] = "Assets/Gone.prefab", ["name"] = "Door" }));
            var sprite = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/UISprite.psd");
            JObject read = Read("icon", sprite);
            AssertComesBack("icon", sprite, read);
            read["instance_id"] = Ring("Ring").GetRawId();
            AssertComesBack("icon", sprite, read);
        }

        [Test]
        public void SceneObjectWithItsHierarchyPath_ComesBack()
        {
            GameObject canvas = Make("Canvas"), button = Make("Btn", typeof(Light)), group = Make("Assets");
            foreach (GameObject parent in new[] { null, canvas, group })
            {
                button.transform.SetParent(parent == null ? null : parent.transform);
                foreach (JObject answer in new[] { Found(button), Selected(button) })
                {
                    Assert.AreEqual(parent == null ? "Btn" : parent.name + "/Btn", (string)answer["path"]);
                    AssertComesBack("target", button, answer);
                    AssertComesBack("lamp", button.GetComponent<Light>(), answer);
                }
            }
            AssertComesBack("target", canvas, Found(canvas));

            button.transform.SetParent(canvas.transform);
            JObject old = Found(button);
            button.transform.SetParent(null);
            AssertComesBack("target", button, old);
            button.name = "Renamed";
            AssertComesBack("lamp", button.GetComponent<Light>(), old);
            Object.DestroyImmediate(button);
            StringAssert.Contains("no object has the instance_id", Refused("target", old));
        }

        [Test]
        public void SelectedPrefab_ComesBack()
        {
            GameObject made = Make("Tree", typeof(Light));
            new GameObject("Branch").transform.SetParent(made.transform);
            GameObject tree = PrefabUtility.SaveAsPrefabAsset(made, Folder + "/Tree.prefab");
            AssertComesBack("lamp", tree.GetComponent<Light>(), Selected(tree));
            AssertComesBack("target", tree.transform.GetChild(0).gameObject, Selected(tree.transform.GetChild(0).gameObject));
        }

        [Test]
        public void EveryAnswerWithAnId_CanBeWrittenBack()
        {
            GameObject canvas = Make("Canvas", typeof(HingeJoint)), button = Make("Btn", typeof(Rigidbody), typeof(Light));
            button.transform.SetParent(canvas.transform);
            canvas.GetComponent<HingeJoint>().connectedBody = button.GetComponent<Rigidbody>();
            GameObject broken = Make("Broken", typeof(HingeJoint)), gone = Make("Gone", typeof(Rigidbody));
            broken.GetComponent<HingeJoint>().connectedBody = gone.GetComponent<Rigidbody>();
            Object.DestroyImmediate(gone);
            var canvasId = canvas.GetRawId();
            var buttonId = button.GetRawId();

            Selection.activeGameObject = button;
            AssertAllComeBack("get_active_game_object", new JObject());
            AssertAllComeBack("get_selected_object_full_context", new JObject());
            AssertAllComeBack("get_game_object", new JObject { ["instance_id"] = buttonId });
            AssertAllComeBack("get_root_game_objects", new JObject());
            AssertAllComeBack("find_objects", new JObject { ["name"] = "Btn" });
            AssertAllComeBack("find_by_path", new JObject { ["path"] = "Canvas/Btn" });
            AssertAllComeBack("semantic_find", new JObject { ["query"] = "Btn" });
            AssertAllComeBack("find_references", new JObject { ["target_id"] = button.GetComponent<Rigidbody>().GetRawId() });
            AssertAllComeBack("show_unresolved_missing_references", new JObject());
            AssertAllComeBack("get_children", new JObject { ["instance_id"] = canvasId });
            AssertAllComeBack("dump_scene_graph", new JObject { ["root_id"] = canvasId, ["include_all_properties"] = true });
            AssertAllComeBack("compact_scene_snapshot", new JObject { ["root_id"] = canvasId });
            AssertAllComeBack("inspect_object", new JObject { ["instance_id"] = buttonId });
            AssertAllComeBack("inspect_object", new JObject { ["instance_id"] = button.GetComponent<Light>().GetRawId() });
            AssertAllComeBack("duplicate_object", new JObject { ["instance_id"] = buttonId });

            AssertAllComeBack("create_game_object", new JObject { ["name"] = "New", ["parent_id"] = canvasId });
            AssertAllComeBack("create_primitive", new JObject { ["primitive_type"] = "Cube", ["parent_id"] = canvasId });
            AssertAllComeBack("create_hierarchy", new JObject { ["tree"] = new JObject { ["name"] = "New" }, ["parent_id"] = canvasId });
            string stamp = AssetDatabase.GetAssetPath(PrefabUtility.SaveAsPrefabAsset(Make("Stamp"), Folder + "/Stamp.prefab"));
            Object.DestroyImmediate(_made.Last());
            AssertAllComeBack("instantiate_prefab", new JObject { ["path"] = stamp });
            _made.Add(GameObject.Find("Stamp"));

            Sprite ring = Ring("Ring");
            AssertAllComeBack("explore_asset", new JObject { ["path"] = AssetDatabase.GetAssetPath(ring) });
            AssertAllComeBack("inspect_object", new JObject { ["instance_id"] = ring.GetRawId() });
            string made = Folder + "/Made.asset";
            AssertAllComeBack("create_scriptable_object_asset", new JObject { ["type"] = nameof(NexusReferenceProbe), ["path"] = made });
            AssertAllComeBack("duplicate_scriptable_object_asset", new JObject { ["source_path"] = made, ["dest_path"] = Folder + "/Copy.asset" });
        }

        [Test]
        public void IdOfTheNamedFile_StaysExact()
        {
            foreach (Sprite twin in Sheet("Twins", "twin", "twin", "")) AssertComesBack("icon", twin, Read("icon", twin));
        }

        private static IEnumerable<JObject> NextToOtherKeys(Sprite sprite, params JToken[] ids)
        {
            string path = AssetDatabase.GetAssetPath(sprite), guid = AssetDatabase.AssetPathToGUID(path);
            foreach (JToken id in ids)
            {
                yield return new JObject { ["instance_id"] = id, ["path"] = path, ["name"] = sprite.name, ["type"] = "Sprite" };
                yield return new JObject { ["instance_id"] = id, ["guid"] = guid, ["file_id"] = FileIdOf(sprite) };
                yield return new JObject { ["instance_id"] = id, ["path"] = "Canvas/Btn" };
            }
        }

        private static Sprite Ring(string name) =>
            AssetDatabase.LoadAssetAtPath<Sprite>(ReferenceConversionTests.CreateTexture(name, TextureImporterType.Sprite));

        private static Sprite[] Sheet(string file, params string[] names)
        {
            var texture = new Texture2D(4, 4);
            AssetDatabase.CreateAsset(texture, $"{Folder}/{file}.asset");
            Sprite[] sprites = names.Select(_ => Sprite.Create(texture, new Rect(0, 0, 2, 2), Vector2.zero)).ToArray();
            for (int i = 0; i < names.Length; i++)
            {
                sprites[i].name = names[i];
                AssetDatabase.AddObjectToAsset(sprites[i], texture);
            }
            AssetDatabase.SaveAssets();
            return sprites;
        }

        private GameObject Make(string name, params System.Type[] components)
        {
            _made.Add(new GameObject(name, components));
            return _made.Last();
        }

        private static long FileIdOf(Object obj) => AssetDatabase.TryGetGUIDAndLocalFileIdentifier(obj, out _, out long id) ? id : 0;

        private static JObject WithoutId(JObject read)
        {
            read.Remove("instance_id");
            return read;
        }

        /// <summary>Puts the object into the field, and returns what a read answers for it.</summary>
        private JObject Read(string field, Object value)
        {
            typeof(NexusReferenceProbe).GetField(field).SetValue(_probe, value);
            return (JObject)Call("read_scriptable_object", new JObject())[field];
        }

        private JObject Found(GameObject go) => (JObject)Call("find_by_path", new JObject { ["path"] = MCPServerMethods.HierarchyPath(go) })["data"];

        private JObject Selected(GameObject go)
        {
            Selection.activeGameObject = go;
            return Call("get_selected_object_full_context", new JObject());
        }

        /// <summary>Writes every object with an id in the answer of a tool back as it is.</summary>
        private void AssertAllComeBack(string method, JObject parameters)
        {
            JObject[] objects = Call(method, parameters).DescendantsAndSelf().OfType<JObject>().Where(o => o["instance_id"] != null).ToArray();
            Assert.IsNotEmpty(objects, method);
            foreach (JObject sent in objects)
            {
                Object expected = MCPServerMethods.IdToObject(MCPServerMethods.ExtractId(sent));
                Assert.IsTrue(expected != null, method + sent);
                AssertComesBack("anything", expected, sent);
            }
        }

        private void AssertComesBack(string field, Object expected, JObject sent)
        {
            var info = typeof(NexusReferenceProbe).GetField(field);
            info.SetValue(_probe, null);
            JObject answer = Write(field, sent);
            Assert.AreEqual(1, (int)answer["updated_count"], sent + answer.ToString());
            Assert.AreEqual(expected, info.GetValue(_probe), sent.ToString());
        }

        private string Refused(string field, JObject sent)
        {
            string before = EditorJsonUtility.ToJson(_probe);
            JObject answer = Write(field, sent);
            Assert.AreEqual("Failed", (string)answer["status"], sent + answer.ToString());
            Assert.AreEqual(before, EditorJsonUtility.ToJson(_probe));
            return (string)answer["errors"].Single()["error"];
        }

        private JObject Write(string field, JObject sent) =>
            Call("update_scriptable_object", new JObject { ["properties"] = new JObject { [field] = sent.DeepClone() } });

        private JObject Call(string method, JObject parameters)
        {
            if (parameters["instance_id"] == null) parameters["instance_id"] = _probe.GetRawId();
            var request = new JObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = method, ["params"] = parameters };
            return (JObject)JObject.Parse(MCPServerMethods.ProcessJsonRpc(request.ToString(Formatting.None)))["result"];
        }
    }
}
