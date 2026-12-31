// Tests that update_scriptable_object saves exactly the asset it changed, and says so honestly.
using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace UnityMCP.Editor.Tests
{
    public class ScriptableObjectUpdateTests
    {
        private const string FolderName = "NexusDataAssetUpdate";
        private const string Folder = "Assets/" + FolderName;
        private const string Unchanged = " Nothing was changed.";

        /// <summary>Sends one raw call and returns the whole answer, an error included.</summary>
        internal static JObject Send(string method, JObject parameters)
        {
            var request = new JObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = method, ["params"] = parameters };
            return JObject.Parse(MCPServerMethods.ProcessJsonRpc(request.ToString(Formatting.None)));
        }

        /// <summary>Makes a probe and saves it as an asset in <paramref name="folder"/>.</summary>
        internal static NexusValueProbe SavedProbe(string folder, string name, Action<NexusValueProbe> fill = null)
        {
            var probe = ScriptableObject.CreateInstance<NexusValueProbe>();
            fill?.Invoke(probe);
            AssetDatabase.CreateAsset(probe, $"{folder}/{name}.asset");
            AssetDatabase.SaveAssetIfDirty(probe);
            return probe;
        }

        [SetUp]
        public void SetUp()
        {
            MCPServerMethods.Init();
            AssetDatabase.DeleteAsset(Folder);
            AssetDatabase.CreateFolder("Assets", FolderName);
        }

        [TearDown]
        public void TearDown() => AssetDatabase.DeleteAsset(Folder);

        [Test]
        public void Update_DoesNotSaveOtherDirtyAssets()
        {
            NexusValueProbe first = SavedProbe(Folder, "First");
            NexusValueProbe second = SavedProbe(Folder, "Second");
            second.number = 77;
            EditorUtility.SetDirty(second);

            JObject result = Update(first, new JObject { ["number"] = 5 });

            AssertAnswer(result, "Success", 1);
            Assert.AreEqual(PathOf(first), (string)result["path"]);
            Assert.IsEmpty((JArray)result["errors"]);
            StringAssert.Contains("  number: 5\n", TextOf(first));
            StringAssert.DoesNotContain("number: 77", TextOf(second));
            Assert.IsTrue(EditorUtility.IsDirty(second), "the other asset must keep its unsaved change");
        }

        [Test]
        public void Update_DoesNotSaveTheOpenScene()
        {
            const string scenePath = Folder + "/Open.unity";
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            try
            {
                EditorSceneManager.SaveScene(scene, scenePath);
                NexusValueProbe probe = SavedProbe(Folder, "BesideScene");
                string before = File.ReadAllText(scenePath);
                new GameObject("Unsaved");
                EditorSceneManager.MarkSceneDirty(scene);

                AssertAnswer(Update(probe, new JObject { ["number"] = 5 }), "Success", 1);

                Assert.IsTrue(scene.isDirty, "the scene must keep its unsaved change");
                Assert.AreEqual(before, File.ReadAllText(scenePath));
            }
            finally
            {
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            }
        }

        [Test]
        public void Update_SameValue_StillWritesTheFile()
        {
            string path = PathOf(SavedProbe(Folder, "Renamed", p => p.price = 100));
            File.WriteAllText(path, File.ReadAllText(path).Replace("  price: 100", "  oldPrice: 100"));
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
            var probe = AssetDatabase.LoadAssetAtPath<NexusValueProbe>(path);
            Assert.AreEqual(100, probe.price);
            StringAssert.Contains("oldPrice", File.ReadAllText(path), "starting state");

            AssertAnswer(Update(probe, new JObject { ["price"] = 100 }), "Success", 1);

            StringAssert.Contains("  price: 100", File.ReadAllText(path));
            StringAssert.DoesNotContain("oldPrice", File.ReadAllText(path));
        }

        [Test]
        public void Update_NestedArrayPath_IsApplied()
        {
            NexusValueProbe probe = SavedProbe(Folder, "Nested", p => p.stages = new[]
            {
                new NexusValueProbe.Stage { stones = 4, title = "first" },
                new NexusValueProbe.Stage { stones = 5, title = "second" }
            });

            JObject result = Update(probe, new JObject { ["stages.Array.data[1].stones"] = 7, ["number"] = 3 });

            AssertAnswer(result, "Success", 2);
            StringAssert.Contains("- stones: 7", TextOf(probe));
            StringAssert.Contains("  number: 3\n", TextOf(probe));
            StringAssert.Contains("- stones: 4", TextOf(probe));
            Assert.AreEqual("first", probe.stages[0].title);
        }

        [TestCase("{\"noSuchField\":1}")]
        [TestCase("{}")]
        public void NothingUpdated_ReturnsFailed(string properties)
        {
            NexusValueProbe probe = SavedProbe(Folder, "Same");
            string before = TextOf(probe);

            JObject result = Update(probe, JObject.Parse(properties));

            AssertAnswer(result, "Failed", 0);
            Assert.AreEqual("Nothing was changed.", (string)result["message"]);
            Assert.AreEqual(before, TextOf(probe));
            Assert.IsFalse(EditorUtility.IsDirty(probe));
        }

        [Test]
        public void Update_SomeWritten_AnswersConsistently()
        {
            NexusValueProbe probe = SavedProbe(Folder, "Some");
            string before = TextOf(probe);

            JObject result = Update(probe, new JObject { ["number"] = 5, ["noSuchField"] = 1 });

            bool written = (int)result["updated_count"] == 1;
            AssertAnswer(result, written ? "Partial" : "Failed", written ? 1 : 0);
            if (written) StringAssert.Contains("  number: 5\n", TextOf(probe));
            else Assert.AreEqual(before, TextOf(probe));
        }

        [Test]
        public void Update_SubAsset_IsSaved()
        {
            NexusValueProbe main = SavedProbe(Folder, "Main");
            var part = ScriptableObject.CreateInstance<NexusValueProbe>();
            part.name = "Part";
            AssetDatabase.AddObjectToAsset(part, main);
            AssetDatabase.SaveAssetIfDirty(main);

            JObject result = UpdateById(part, new JObject { ["number"] = 4321 });

            AssertAnswer(result, "Success", 1);
            StringAssert.Contains("  number: 4321\n", TextOf(main));
        }

        [Test]
        public void Update_ObjectWithoutFile_ChangesOnlyMemory()
        {
            var probe = ScriptableObject.CreateInstance<NexusValueProbe>();
            try
            {
                JObject result = UpdateById(probe, new JObject { ["number"] = 5 });

                AssertAnswer(result, "Success", 1);
                Assert.IsNull(result["path"]);
                Assert.AreEqual(5, probe.number);
            }
            finally
            {
                Object.DestroyImmediate(probe);
            }
        }

        [Test]
        public void Update_WithoutPropertiesObject_IsRefused(
            [Values("update_scriptable_object", "patch_scriptable_object")] string method,
            [Values(null, "null", "\"number=5\"", "[1]")] string properties)
        {
            NexusValueProbe probe = SavedProbe(Folder, "Refused");
            string before = TextOf(probe);
            var parameters = new JObject { ["path"] = PathOf(probe) };
            if (properties != null) parameters["properties"] = JToken.Parse(properties);

            Assert.AreEqual("'properties' object required." + Unchanged, ErrorOf(Send(method, parameters)));
            Assert.AreEqual(before, TextOf(probe));
        }

        [Test]
        public void Update_ImportedAsset_IsRefused()
        {
            const string path = Folder + "/x.uss";
            File.WriteAllText(path, ".a { width: 1px; }");
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);

            string error = UpdateError(path, new JObject { ["m_Name"] = "y" });

            StringAssert.Contains("imported", error);
            StringAssert.EndsWith(Unchanged, error);
        }

        [Test]
        public void Update_FileChangedOutside_KeepsThatChange()
        {
            NexusValueProbe probe = SavedProbe(Folder, "Outside", p => { p.number = 1; p.price = 100; });
            string path = PathOf(probe);
            File.WriteAllText(path, File.ReadAllText(path).Replace("  number: 1\n", "  number: 12345\n"));

            AssertAnswer(UpdateAt(path, new JObject { ["price"] = 200 }), "Success", 1);
            StringAssert.Contains("  number: 12345\n", File.ReadAllText(path));
            StringAssert.Contains("  price: 200\n", File.ReadAllText(path));

            probe = AssetDatabase.LoadAssetAtPath<NexusValueProbe>(path);
            probe.number = 7;
            EditorUtility.SetDirty(probe);
            AssertAnswer(UpdateAt(path, new JObject { ["price"] = 300 }), "Success", 1);
            StringAssert.Contains("  number: 7\n", File.ReadAllText(path));
            StringAssert.Contains("  price: 300\n", File.ReadAllText(path));
        }

        [Test]
        public void Update_ValueInMemoryWithoutDirtyMark_IsKept()
        {
            NexusValueProbe probe = SavedProbe(Folder, "Running", p => p.number = 1);
            probe.number = 7; // as a running game does it: no SetDirty

            AssertAnswer(Update(probe, new JObject { ["price"] = 200 }), "Success", 1);

            Assert.AreEqual(7, probe.number);
            StringAssert.Contains("  number: 7\n", TextOf(probe));
        }

        [Test]
        public void Update_FileGoneOrReadOnly_IsRefused()
        {
            NexusValueProbe locked = SavedProbe(Folder, "Locked");
            string path = PathOf(locked);
            string before = File.ReadAllText(path);
            File.SetAttributes(path, FileAttributes.ReadOnly);
            try
            {
                string error = UpdateError(path, new JObject { ["number"] = 5 });
                StringAssert.Contains("write-protected", error);
                StringAssert.EndsWith(Unchanged, error);
            }
            finally
            {
                File.SetAttributes(path, FileAttributes.Normal);
            }
            Assert.AreEqual(before, File.ReadAllText(path));
            Assert.IsFalse(EditorUtility.IsDirty(locked));

            NexusValueProbe gone = SavedProbe(Folder, "Gone");
            string gonePath = PathOf(gone);
            File.Delete(gonePath);
            StringAssert.EndsWith(Unchanged, ErrorOf(Send("update_scriptable_object", ById(gone, new JObject { ["number"] = 5 }))));
            Assert.IsFalse(File.Exists(gonePath));
        }

        [Test]
        public void Update_WrongAssetType_SaysWhatItIs()
        {
            const string picture = Folder + "/X.png", prefab = Folder + "/X.prefab", material = Folder + "/X.mat", nothing = Folder + "/None.asset";
            MakePicture(picture);
            MakePrefabWithLight(prefab);
            AssetDatabase.CreateAsset(new Material(Shader.Find("Hidden/Internal-Colored")), material);
            string pictureText = $"'{picture}' is a Texture2D, not a ScriptableObject asset. Nexus cannot change import settings yet: "
                + $"edit '{picture}.meta', then call refresh_assets.";
            var change = new JObject { ["number"] = 5 };

            Assert.AreEqual(pictureText + Unchanged, UpdateError(picture, change));
            Assert.AreEqual($"'{prefab}' is a prefab, not a ScriptableObject asset. Use explore to get the instance_id of a GameObject in it, "
                + "then unity_component_manager." + Unchanged, UpdateError(prefab, change));
            Assert.AreEqual($"'{material}' is a Material, not a ScriptableObject asset." + Unchanged, UpdateError(material, change));
            Assert.AreEqual($"ScriptableObject not found at path: {nothing}." + Unchanged, UpdateError(nothing, change));
            Assert.AreEqual(pictureText, ErrorOf(Send("read_scriptable_object", new JObject { ["path"] = picture })));
        }

        [Test]
        public void Update_AssetWithMissingScript_SaysSo()
        {
            const string path = Folder + "/Broken.asset";
            string text = TextOf(SavedProbe(Folder, "Whole"));
            int guid = text.IndexOf("guid: ", text.IndexOf("m_Script:", StringComparison.Ordinal), StringComparison.Ordinal) + "guid: ".Length;
            File.WriteAllText(path, text.Remove(guid, 32).Insert(guid, "0123456789abcdef0123456789abcdef"));
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            string before = File.ReadAllText(path);

            string error = UpdateError(path, new JObject { ["number"] = 5 });

            StringAssert.Contains("could not be loaded", error);
            StringAssert.EndsWith(Unchanged, error);
            Assert.AreEqual(before, File.ReadAllText(path));
        }

        [Test]
        public void ExploredPrefabChild_CanBeUpdatedById()
        {
            const string path = Folder + "/Lamp.prefab";
            MakePrefabWithLight(path);
            JObject explored = (JObject)Send("explore_asset", new JObject { ["path"] = path })["result"];
            JToken child = explored.Descendants().OfType<JObject>()
                .First(o => (string)o["name"] == "Bulb" && (string)o["type"] == "GameObject");

            JObject answer = Send("update_component", new JObject
            {
                ["instance_id"] = child["instance_id"],
                ["component_name"] = "Light",
                ["properties"] = new JObject { ["m_Intensity"] = 3 }
            });

            Assert.AreEqual("Success", (string)answer["result"]?["status"], answer.ToString());
            Assert.AreEqual(3f, AssetDatabase.LoadAssetAtPath<GameObject>(path).GetComponentInChildren<Light>().intensity);
        }

        private static string PathOf(Object asset) => AssetDatabase.GetAssetPath(asset);

        private static string TextOf(Object asset) => File.ReadAllText(PathOf(asset));

        private static JObject ById(Object target, JObject properties) =>
            new JObject { ["instance_id"] = target.GetRawId(), ["properties"] = properties };

        private static JObject Update(Object asset, JObject properties) => UpdateAt(PathOf(asset), properties);

        private static JObject UpdateAt(string path, JObject properties) =>
            ResultOf(Send("update_scriptable_object", new JObject { ["path"] = path, ["properties"] = properties }));

        private static JObject UpdateById(Object target, JObject properties) =>
            ResultOf(Send("update_scriptable_object", ById(target, properties)));

        private static string UpdateError(string path, JObject properties) =>
            ErrorOf(Send("update_scriptable_object", new JObject { ["path"] = path, ["properties"] = properties }));

        private static JObject ResultOf(JObject answer)
        {
            Assert.IsInstanceOf<JObject>(answer["result"], answer.ToString());
            return (JObject)answer["result"];
        }

        private static string ErrorOf(JObject answer)
        {
            Assert.IsInstanceOf<JObject>(answer["error"], answer.ToString());
            return (string)answer["error"]["message"];
        }

        private static void AssertAnswer(JObject result, string status, int updatedCount)
        {
            Assert.AreEqual(status, (string)result["status"], result.ToString());
            Assert.AreEqual(updatedCount, (int)result["updated_count"], result.ToString());
        }

        private static void MakePicture(string path)
        {
            var texture = new Texture2D(2, 2);
            File.WriteAllBytes(path, texture.EncodeToPNG());
            Object.DestroyImmediate(texture);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
        }

        private static void MakePrefabWithLight(string path)
        {
            var root = new GameObject("Lamp");
            new GameObject("Bulb", typeof(Light)).transform.SetParent(root.transform);
            PrefabUtility.SaveAsPrefabAsset(root, path);
            Object.DestroyImmediate(root);
        }
    }
}
