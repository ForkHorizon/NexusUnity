// Tests that read_scriptable_object shows every field of an asset, or says which one it could not read.
using System;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace UnityMCP.Editor.Tests
{
    public class ScriptableObjectReadTests
    {
        private const string FolderName = "NexusDataAssetRead";
        private const string Folder = "Assets/" + FolderName;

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
        public void FieldThatFails_IsListedInErrors()
        {
            NexusValueProbe probe = ScriptableObjectUpdateTests.SavedProbe(Folder, "Probe");

            JObject partial = MCPServerMethods.ReadAssetFields(probe, false, NamesExcept("curve"));
            Assert.AreEqual("Partial", (string)partial["status"]);
            Assert.AreEqual(1, ((JArray)partial["errors"]).Count);
            Assert.AreEqual("curve", (string)partial["errors"][0]["field"]);
            Assert.AreEqual("cannot read curve", (string)partial["errors"][0]["error"]);
            Assert.AreEqual("number", (string)partial["number"]);

            JObject complete = MCPServerMethods.ReadAssetFields(probe, false, NamesExcept(null));
            Assert.AreEqual("Success", (string)complete["status"]);
            Assert.IsNull(complete["errors"]);
        }

        [Test]
        public void FieldNamedLikeAnAnswerKey_IsNotLost()
        {
            NexusValueProbe probe = ScriptableObjectUpdateTests.SavedProbe(Folder, "Sword", p => p.type = "Sword");
            string path = AssetDatabase.GetAssetPath(probe);

            JToken result = ScriptableObjectUpdateTests.Send("read_scriptable_object", new JObject { ["path"] = path })["result"];

            Assert.AreEqual(nameof(NexusValueProbe), (string)result["type"]);
            Assert.AreEqual("Sword", (string)result["fields_with_reserved_names"]?["type"]);
            Assert.AreEqual(path, (string)result["path"]);
        }

        [Test]
        public void EveryReservedName_IsThereOnce()
        {
            var probe = ScriptableObject.CreateInstance<ReservedNamesProbe>();
            try
            {
                JObject complete = MCPServerMethods.ReadAssetFields(probe, false, (prop, _) => TextOf(prop));
                Assert.AreEqual("Success", (string)complete["status"]);
                Assert.AreEqual("my path", (string)complete["path"]);
                Assert.AreEqual("my errors", (string)complete["errors"]);
                AssertMoved(complete, "status", "name");

                JObject partial = MCPServerMethods.ReadAssetFields(probe, false, (prop, _) =>
                    prop.name == "other" ? throw new Exception("cannot read other") : TextOf(prop));
                Assert.AreEqual("other", (string)partial["errors"][0]["field"]);
                Assert.AreEqual("my path", (string)partial["path"]);
                AssertMoved(partial, "status", "name", "errors");
            }
            finally
            {
                Object.DestroyImmediate(probe);
            }
        }

        private static void AssertMoved(JObject result, params string[] names)
        {
            var moved = (JObject)result["fields_with_reserved_names"];
            Assert.IsNotNull(moved, result.ToString());
            Assert.AreEqual(names.Length, moved.Count, moved.ToString());
            foreach (string name in names) Assert.AreEqual("my " + name, (string)moved[name]);
        }

        private static JToken TextOf(SerializedProperty prop) =>
            prop.propertyType == SerializedPropertyType.String ? prop.stringValue : prop.type;

        private static Func<SerializedProperty, bool, JToken> NamesExcept(string failing) =>
            (prop, _) => prop.name == failing ? throw new Exception("cannot read " + failing) : prop.name;
    }

    internal sealed class ReservedNamesProbe : ScriptableObject
    {
        public string status = "my status";
        public string path = "my path";
        public string errors = "my errors";
        public string other = "my other";
        public new string name = "my name";
    }
}
