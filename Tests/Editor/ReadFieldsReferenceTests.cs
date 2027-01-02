// Tests that a reference read over a member path can be written back whole, also when its id is outdated.
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace UnityMCP.Editor.Tests
{
    public class ReadFieldsReferenceTests
    {
        private GameObject _holder;
        private NexusReferenceProbe _probe;
        private Sprite _ring;

        [SetUp]
        public void CreateObjects()
        {
            MCPServerMethods.Init();
            _ring = AssetDatabase.LoadAssetAtPath<Sprite>(ReferenceConversionTests.CreateTexture("Ring", TextureImporterType.Sprite));
            _holder = new GameObject("Holder", typeof(SpriteRenderer));
            _holder.GetComponent<SpriteRenderer>().sprite = _ring;
            _probe = ScriptableObject.CreateInstance<NexusReferenceProbe>();
        }

        [TearDown]
        public void DeleteObjects()
        {
            Object.DestroyImmediate(_probe);
            Object.DestroyImmediate(_holder);
            AssetDatabase.DeleteAsset(ReferenceConversionTests.Folder);
        }

        [Test]
        public void Asset_IsReadWithItsPathAndComesBack()
        {
            JObject texture = (JObject)ReadField("sprite.texture");
            Assert.AreEqual(AssetDatabase.GetAssetPath(_ring), (string)texture["path"]);
            AssertComesBack(_ring.texture, texture);
            texture["instance_id"] = _holder.GetRawId();
            AssertComesBack(_ring.texture, texture);

            Material material = _holder.GetComponent<SpriteRenderer>().sharedMaterial;
            JToken listed = ReadField("sharedMaterials")[0];
            Assert.AreEqual(AssetDatabase.GetAssetPath(material), (string)listed["path"]);
            AssertComesBack(material, (JObject)listed);
        }

        [Test]
        public void SceneObject_HasNoPathAndComesBack()
        {
            JObject holder = (JObject)ReadField("transform.gameObject");
            Assert.IsNull(holder["path"]);
            AssertComesBack(_holder, holder);
            AssertComesBack(_holder.transform, (JObject)ReadField("gameObject.transform"));
        }

        private JToken ReadField(string name)
        {
            var parameters = new JObject { ["instance_id"] = _holder.GetRawId(), ["component_name"] = nameof(SpriteRenderer), ["fields"] = new JArray(name) };
            JObject answer = Call("component_values", parameters);
            Assert.IsNotNull(answer[name], answer.ToString());
            return answer[name];
        }

        private void AssertComesBack(Object expected, JObject sent)
        {
            _probe.anything = null;
            var properties = new JObject { ["anything"] = sent.DeepClone() };
            JObject answer = Call("update_scriptable_object", new JObject { ["instance_id"] = _probe.GetRawId(), ["properties"] = properties });
            Assert.AreEqual(1, (int)answer["updated_count"], sent + answer.ToString());
            Assert.AreEqual(expected, _probe.anything, sent.ToString());
        }

        private static JObject Call(string method, JObject parameters)
        {
            var request = new JObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = method, ["params"] = parameters };
            return (JObject)JObject.Parse(MCPServerMethods.ProcessJsonRpc(request.ToString(Formatting.None)))["result"];
        }
    }
}
