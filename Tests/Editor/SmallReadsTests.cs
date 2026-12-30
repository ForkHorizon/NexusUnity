// EditMode tests for the raw answers that the bridge actions read_fields and get are built from.
using NUnit.Framework;
using Newtonsoft.Json.Linq;
using System.Linq;
using UnityEngine;

namespace UnityMCP.Editor.Tests
{
    public class SmallReadsTests
    {
        private GameObject _shop;

        [SetUp]
        public void CreateShop()
        {
            MCPServerMethods.Init();
            _shop = new GameObject("nexus-small-reads");
            _shop.transform.localPosition = new Vector3(1, 2, 3);
        }

        [TearDown]
        public void DestroyShop() => Object.DestroyImmediate(_shop);

        private static JObject CallRaw(string method, JObject parameters)
        {
            var answer = JObject.Parse(MCPServerMethods.ProcessJsonRpc(
                new JObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = method, ["params"] = parameters }.ToString()));
            Assert.IsNull(answer["error"], answer.ToString());
            return (JObject)answer["result"];
        }

        private static void AssertPosition(JToken position)
        {
            Assert.AreEqual(1f, position["x"].Value<float>());
            Assert.AreEqual(2f, position["y"].Value<float>());
            Assert.AreEqual(3f, position["z"].Value<float>());
        }

        [Test]
        public void ComponentValues_ReturnsNamesAsAsked_AndNullForUnknown()
        {
            var values = CallRaw("component_values", new JObject
            {
                ["instance_id"] = _shop.GetRawId(),
                ["component_name"] = "Transform",
                ["fields"] = new JArray("m_LocalPosition", "localPosition", "doesNotExist")
            });
            AssertPosition(values["m_LocalPosition"]);
            AssertPosition(values["localPosition"]);
            Assert.IsTrue(values.ContainsKey("doesNotExist"));
            Assert.AreEqual(JTokenType.Null, values["doesNotExist"].Type);
        }

        [Test]
        public void GetChildren_ReturnsDirectChildrenInOrder()
        {
            var buy = new GameObject("Buy");
            buy.transform.SetParent(_shop.transform);
            var sell = new GameObject("Sell");
            sell.transform.SetParent(_shop.transform);
            sell.SetActive(false);
            new GameObject("Label").transform.SetParent(buy.transform);

            var children = (JArray)CallRaw("get_children", new JObject { ["instance_id"] = _shop.GetRawId() })["children"];

            var buyId = buy.GetRawId();
            var sellId = sell.GetRawId();
            var expected = new JArray(
                new JObject { ["name"] = "Buy", ["instance_id"] = buyId, ["active"] = true },
                new JObject { ["name"] = "Sell", ["instance_id"] = sellId, ["active"] = false });
            Assert.IsTrue(JToken.DeepEquals(expected, children), children.ToString());
        }

        [Test]
        public void GetGameObject_ReturnsDataWithComponents()
        {
            var id = _shop.GetRawId();
            var result = CallRaw("get_game_object", new JObject { ["instance_id"] = id });
            var data = result["data"];
            Assert.AreEqual("Success", result["status"].Value<string>());
            Assert.AreEqual("nexus-small-reads", data["name"].Value<string>());
            Assert.IsTrue(JToken.DeepEquals(new JValue(id), data["instance_id"]), data.ToString());
            AssertPosition(data["transform"]["position"]);
            Assert.IsTrue(data["components"].Any(row => row["type"].Value<string>() == "Transform"), data.ToString());
        }
    }
}
