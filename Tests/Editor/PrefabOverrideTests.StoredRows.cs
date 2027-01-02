// EditMode tests: a revert of one path leaves every other override in the scene file exactly as it was stored.
using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.TestTools;
using UnityMCP.Tests;
using static UnityMCP.Tests.NexusGraphProbe;

namespace UnityMCP.Editor.Tests
{
    public partial class PrefabOverrideTests
    {
        private const string SceneFile = "Assets/" + FolderName + "/Level.unity";
        private const string GraphFile = "Assets/" + FolderName + "/Graph.prefab";
        private const string MaterialFile = "Assets/" + FolderName + "/Ice.physicMaterial";

        /// <summary>An open scene whose file is deleted would disturb the tests that look at open scenes.</summary>
        [TearDown]
        public void CloseLevel()
        {
            if (UnityEngine.SceneManagement.SceneManager.GetActiveScene().path == SceneFile)
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        }

        [TestCase("script")]
        [TestCase("asset")]
        [TestCase("object")]
        [TestCase("prefab")]
        public void RevertLink_BesideOverridesOfSomethingMissing_KeepsThemAsStored(string missing)
        {
            OpenBrokenLevel(missing);
            string[] before = StoredOverrides();

            string message = RefusedWithoutATrace(() => Revert(_instance, "a"));

            StringAssert.StartsWith("This prefab instance has overrides on a script, an object or an asset that is missing now: ", message);
            CollectionAssert.AreEqual(before, StoredOverrides());

            Done(Revert(_instance, "a.label"));
            string[] after = StoredOverrides();
            StringAssert.Contains("value: A2", before.Except(after).Single());
            CollectionAssert.AreEqual(before.Intersect(after), after);

            Undo.PerformUndo();
            CollectionAssert.AreEqual(before, StoredOverrides());
            Undo.PerformRedo();
            CollectionAssert.AreEqual(after, StoredOverrides());
        }

        [Test]
        public void RevertLink_BesideARowOfAFieldThatIsGone_KeepsItAsStored()
        {
            OpenBrokenLevel("field");
            string[] before = StoredOverrides();

            Done(Revert(_instance, "a"));

            string[] after = StoredOverrides();
            CollectionAssert.AreEqual(before.Where(row => !row.Contains("value: A2") && !row.Contains("value: K2")), after);
            Assert.AreEqual(1, after.Count(row => row.Contains("propertyPath: gone")));
            Assert.AreEqual(1, after.Count(row => row.Contains(AssetDatabase.AssetPathToGUID(MaterialFile))));

            Undo.PerformUndo();
            CollectionAssert.AreEqual(before, StoredOverrides());
            Undo.PerformRedo();
            CollectionAssert.AreEqual(after, StoredOverrides());
        }

        /// <summary>A saved scene with one instance that has overrides everywhere. Then something is taken away while it is closed.</summary>
        private void OpenBrokenLevel(string missing)
        {
            LogAssert.ignoreFailingMessages = true;
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var original = new GameObject("Graph", typeof(BoxCollider));
            original.AddComponent<NexusShapeProbe>();
            NexusGraphProbe probe = original.AddComponent<NexusGraphProbe>();
            ParentAndChild(probe);
            probe.b = New("B");
            SaveAndPlace(original);
            AssetDatabase.CreateAsset(new PhysicsMaterial(), MaterialFile);
            Change(_instance.GetComponent<BoxCollider>(), "m_Material", property =>
                property.objectReferenceValue = AssetDatabase.LoadAssetAtPath<PhysicsMaterial>(MaterialFile));
            Change(_instance.GetComponent<NexusShapeProbe>(), "m_Enabled", property => property.boolValue = false);
            EditGraph(graph =>
            {
                graph.a.label = "A2";
                graph.a.kids[0].label = "K2";
            });
            EditorSceneManager.SaveScene(_instance.scene, SceneFile);

            string script = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(
                MonoScript.FromMonoBehaviour(_instance.GetComponent<NexusShapeProbe>())));
            string prefab = AssetDatabase.AssetPathToGUID(GraphFile);
            string graphId = GlobalObjectId.GetGlobalObjectIdSlow(PrefabUtility.GetCorrespondingObjectFromSource(Graph)).targetObjectId.ToString();
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            const string nobody = "0123456789abcdef0123456789abcdef";
            if (missing == "script") EditFile(GraphFile, text => text.Replace(script, nobody));
            if (missing == "asset") AssetDatabase.DeleteAsset(MaterialFile);
            if (missing == "object") AddRowToLevel("123456789", prefab);
            if (missing == "prefab") AddRowToLevel("123456789", nobody);
            if (missing == "field") AddRowToLevel(graphId, prefab);
            EditorSceneManager.OpenScene(SceneFile);
            _instance = GameObject.Find("Graph");
        }

        private static void AddRowToLevel(string objectId, string file) =>
            EditFile(SceneFile, text => text.Replace("    m_Modifications:\n", "    m_Modifications:\n"
                + $"    - target: {{fileID: {objectId}, guid: {file}, type: 3}}\n"
                + "      propertyPath: gone\n      value: 77\n      objectReference: {fileID: 0}\n"));

        private static void EditFile(string path, Func<string, string> edit)
        {
            string text = File.ReadAllText(path), changed = edit(text);
            Assert.AreNotEqual(text, changed, "precondition: the file is changed");
            File.WriteAllText(path, changed);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
        }

        /// <summary>Saves the scene and reads the overrides of the instance from the file.</summary>
        private string[] StoredOverrides()
        {
            EditorSceneManager.MarkSceneDirty(_instance.scene);
            EditorSceneManager.SaveScene(_instance.scene, SceneFile);
            string rows = Regex.Match(File.ReadAllText(SceneFile), @"m_Modifications:\n(.*?)\n    m_RemovedComponents:", RegexOptions.Singleline)
                .Groups[1].Value;
            return Regex.Split(rows, @"^    - target: ", RegexOptions.Multiline).Skip(1).Select(row => row.Trim()).ToArray();
        }
    }
}
