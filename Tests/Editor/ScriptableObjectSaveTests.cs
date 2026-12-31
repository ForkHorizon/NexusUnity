// Tests that update_scriptable_object says Success only when the new value is really in the file.
using System.IO;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace UnityMCP.Editor.Tests
{
    public class ScriptableObjectSaveTests
    {
        private const string FolderName = "NexusDataAssetSave";
        private const string Folder = "Assets/" + FolderName;
        private const string LockedFolder = Folder + "/Locked";

        [SetUp]
        public void SetUp()
        {
            MCPServerMethods.Init();
            AssetDatabase.CreateFolder("Assets", FolderName);
        }

        [TearDown]
        public void TearDown()
        {
            SetMode("755");
            AssetDatabase.DeleteAsset(Folder);
        }

        [Test]
        public void Update_SaveThatUnityCannotWrite_IsAnError()
        {
            LogAssert.ignoreFailingMessages = true; // Unity logs that it could not write the file
            if (Application.platform == RuntimePlatform.WindowsEditor) Assert.Ignore("needs a folder that chmod can lock");
            AssetDatabase.CreateFolder(Folder, "Locked");
            NexusValueProbe probe = ScriptableObjectUpdateTests.SavedProbe(LockedFolder, "Probe", p => p.number = 1);
            string path = AssetDatabase.GetAssetPath(probe), before = File.ReadAllText(path);
            SetMode("555");

            var error = (string)Update("path", path, 4)["error"]?["message"];

            StringAssert.StartsWith("The asset may be changed in memory, but it was not saved: Unity did not write the file", error);
            StringAssert.DoesNotContain("Nothing was changed", error);
            Assert.AreEqual(before, File.ReadAllText(path));
            Assert.AreEqual(4, probe.number);
            Assert.IsTrue(EditorUtility.IsDirty(probe), "the change must still count as unsaved");
            SetMode("755");
            AssetDatabase.SaveAssets();
            StringAssert.Contains("  number: 4\n", File.ReadAllText(path));
        }

        [Test]
        public void Update_SameValueManyTimes_StaysSuccess()
        {
            NexusValueProbe probe = ScriptableObjectUpdateTests.SavedProbe(Folder, "Repeated", p => p.number = 5);
            string path = AssetDatabase.GetAssetPath(probe), before = File.ReadAllText(path);
            for (int i = 0; i < 10; i++) AssertSuccess(Update("path", path, 5));
            Assert.AreEqual(before, File.ReadAllText(path));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void Update_ScriptableObjectInsidePrefab_IsSaved(bool byPath)
        {
            const string path = Folder + "/Holder.prefab";
            var root = new GameObject("Holder");
            PrefabUtility.SaveAsPrefabAsset(root, path);
            Object.DestroyImmediate(root);
            var part = ScriptableObject.CreateInstance<NexusValueProbe>();
            part.name = "Part";
            part.number = 1234;
            AssetDatabase.AddObjectToAsset(part, path);
            AssetDatabase.SaveAssets();
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            string before = File.ReadAllText(path);
            StringAssert.Contains("  number: 1234\n", before, "starting state");

            AssertSuccess(byPath
                ? Update("path", path, 777)
                : Update("instance_id", AssetDatabase.LoadAssetAtPath<NexusValueProbe>(path).GetRawId(), 777));

            Assert.AreEqual(before.Replace("  number: 1234\n", "  number: 777\n"), File.ReadAllText(path));
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            Assert.AreEqual(777, AssetDatabase.LoadAssetAtPath<NexusValueProbe>(path).number);
        }

        /// <summary>Sets the rights of the folder in which a save has to fail; does nothing if a test did not make it.</summary>
        private static void SetMode(string mode)
        {
            if (!Directory.Exists(LockedFolder)) return;
            using (var chmod = System.Diagnostics.Process.Start("/bin/chmod", $"{mode} {LockedFolder}")) chmod.WaitForExit();
        }

        private static JObject Update(string key, JToken target, int number) => ScriptableObjectUpdateTests.Send("update_scriptable_object",
            new JObject { [key] = target, ["properties"] = new JObject { ["number"] = number } });

        private static void AssertSuccess(JObject answer)
        {
            Assert.AreEqual("Success", (string)answer["result"]?["status"], answer.ToString());
            Assert.AreEqual(1, (int)answer["result"]["updated_count"]);
        }

        [Test]
        public void Update_FailedSaveInsidePrefab_KeepsTheNewValue()
        {
            LogAssert.ignoreFailingMessages = true; // Unity logs that it could not write the file
            string path = LockedPrefab();
            string before = File.ReadAllText(path);

            var error = (string)Update("path", path, 4)["error"]?["message"];

            StringAssert.Contains("Unity did not write the file. The new values are in memory and count as unsaved", error);
            Assert.AreEqual(before, File.ReadAllText(path));
            var part = AssetDatabase.LoadAssetAtPath<NexusValueProbe>(path);
            Assert.AreEqual(4, part.number);
            Assert.IsTrue(EditorUtility.IsDirty(part), "the change must still count as unsaved");
            Assert.AreEqual(AssetDatabase.LoadAssetAtPath<GameObject>(path), part.target);
            Assert.AreEqual("kept", part.stages[0].title);
            SetMode("755");
            AssetDatabase.SaveAssets();
            Assert.AreEqual(before.Replace("  number: 1234\n", "  number: 4\n"), File.ReadAllText(path));
        }

        [Test]
        public void Update_AfterFailedSaveInsidePrefab_WritesTheFile()
        {
            LogAssert.ignoreFailingMessages = true;
            string path = LockedPrefab();
            string before = File.ReadAllText(path);
            Assert.IsNotNull(Update("path", path, 4)["error"]);
            SetMode("755");
            var other = new JObject { ["path"] = path, ["properties"] = new JObject { ["price"] = 9 } };

            AssertSuccess(ScriptableObjectUpdateTests.Send("update_scriptable_object", other));

            string expected = before.Replace("  number: 1234\n", "  number: 4\n").Replace("  price: 0\n", "  price: 9\n");
            Assert.AreEqual(expected, File.ReadAllText(path));
        }

        [Test]
        public void Update_LockThatGoesAwayDuringTheSave_NeverSavesTheOldValue()
        {
            LogAssert.ignoreFailingMessages = true;
            string path = LockedPrefab();
            JObject answer;
            using (var unlock = System.Diagnostics.Process.Start("/bin/sh", $"-c \"sleep 3; chmod 755 {LockedFolder}\""))
            {
                answer = Update("path", path, 4);
                unlock.WaitForExit();
            }

            if (answer["error"] == null) StringAssert.Contains("  number: 4\n", File.ReadAllText(path), answer.ToString());
            Assert.AreEqual(4, AssetDatabase.LoadAssetAtPath<NexusValueProbe>(path).number);
        }

        /// <summary>A prefab with a probe inside, in a folder where no file can be written until SetMode("755").</summary>
        private static string LockedPrefab()
        {
            if (Application.platform == RuntimePlatform.WindowsEditor) Assert.Ignore("needs a folder that chmod can lock");
            AssetDatabase.CreateFolder(Folder, "Locked");
            const string path = LockedFolder + "/Holder.prefab";
            var root = new GameObject("Holder");
            GameObject prefab = PrefabUtility.SaveAsPrefabAsset(root, path);
            Object.DestroyImmediate(root);
            NexusValueProbe part = ScriptableObject.CreateInstance<NexusValueProbe>();
            part.name = "Part";
            part.number = 1234;
            part.target = prefab;
            part.stages = new[] { new NexusValueProbe.Stage { stones = 1, title = "kept" } };
            AssetDatabase.AddObjectToAsset(part, path);
            AssetDatabase.SaveAssets();
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            SetMode("555");
            return path;
        }
    }
}
