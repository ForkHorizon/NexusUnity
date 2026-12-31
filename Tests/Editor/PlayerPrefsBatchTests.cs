// EditMode tests: raw PlayerPrefs calls keep the saved value on a bad request, and batches store each type.
using System;
using System.Globalization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;

namespace UnityMCP.Editor.Tests
{
    public class PlayerPrefsBatchTests
    {
        [SetUp]
        public void SetUp()
        {
            MCPServerMethods.Init();
        }

        [Test]
        public void SetPlayerPref_NullOrMissingValue_IsAnErrorAndKeepsTheOldValue()
        {
            string key = NewKey();
            try
            {
                foreach (string type in new[] { null, "string", "int", "float" })
                {
                    var withoutValue = new JObject { ["key"] = key };
                    if (type != null) withoutValue["type"] = type;
                    var nullValue = new JObject(withoutValue) { ["value"] = JValue.CreateNull() };
                    foreach (JObject parameters in new[] { withoutValue, nullValue })
                    {
                        PlayerPrefs.SetString(key, "keep");
                        StringAssert.Contains("value is required", ErrorOf("set_player_pref", parameters));
                        Assert.AreEqual("keep", PlayerPrefs.GetString(key));
                    }
                }
            }
            finally
            {
                PlayerPrefs.DeleteKey(key);
            }
        }

        [Test]
        public void GetAndSetPlayerPref_WithoutKey_SayWhatIsMissing()
        {
            try
            {
                foreach (string method in new[] { "get_player_pref", "set_player_pref" })
                {
                    StringAssert.Contains("key is required", ErrorOf(method, new JObject { ["value"] = "x" }));
                    foreach (JToken key in new JToken[] { JValue.CreateNull(), "" })
                    {
                        var parameters = new JObject { ["key"] = key, ["value"] = "x" };
                        StringAssert.Contains("key is required", ErrorOf(method, parameters));
                    }
                }
            }
            finally
            {
                PlayerPrefs.DeleteKey("");
            }
        }

        [Test]
        public void SetPlayerPref_NumberAsText_KeepsThePoint()
        {
            string key = NewKey();
            CultureInfo before = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = new CultureInfo("de-DE");
                Assert.AreEqual("Success", ResultOf("set_player_pref", new JObject { ["key"] = key, ["value"] = 1.5 }).ToString());
                Assert.AreEqual("1.5", PlayerPrefs.GetString(key));
            }
            finally
            {
                CultureInfo.CurrentCulture = before;
                PlayerPrefs.DeleteKey(key);
            }
        }

        [Test]
        public void SetPlayerPref_EmptyText_IsStored()
        {
            string key = NewKey();
            try
            {
                Assert.AreEqual("Success", ResultOf("set_player_pref", new JObject { ["key"] = key, ["value"] = "" }).ToString());
                Assert.IsTrue(PlayerPrefs.HasKey(key));
                Assert.AreEqual("", PlayerPrefs.GetString(key, "default"));
            }
            finally
            {
                PlayerPrefs.DeleteKey(key);
            }
        }

        [Test]
        public void Batch_StoresEachTypeAsSent()
        {
            string key = NewKey();
            try
            {
                JArray results = Batch(
                    Set(key + "int", 5, "int"),
                    Set(key + "float", 0.5, "float"),
                    Set(key + "whole", 1, "float"),
                    Set(key + "text", "Ann", "string"));

                CollectionAssert.AreEqual(new[] { "Success", "Success", "Success", "Success" }, results.ToObject<string[]>());
                Assert.AreEqual(5, PlayerPrefs.GetInt(key + "int"));
                Assert.AreEqual(0.5f, PlayerPrefs.GetFloat(key + "float"));
                Assert.AreEqual(1f, PlayerPrefs.GetFloat(key + "whole"));
                Assert.AreEqual("Ann", PlayerPrefs.GetString(key + "text"));
            }
            finally
            {
                DeleteKeys(key + "int", key + "float", key + "whole", key + "text");
            }
        }

        [Test]
        public void Batch_OneBadEntry_DoesNotStopTheOthers()
        {
            string key = NewKey();
            try
            {
                JArray results = Batch(Set(key + "a", 1, "int"), Set(key + "b", null, "int"), Set(key + "c", 3, "int"));

                Assert.AreEqual(3, results.Count);
                Assert.AreEqual("Error", results[1]["status"].ToString());
                StringAssert.Contains("value is required", results[1]["message"].ToString());
                Assert.AreEqual(1, PlayerPrefs.GetInt(key + "a"));
                Assert.IsFalse(PlayerPrefs.HasKey(key + "b"));
                Assert.AreEqual(3, PlayerPrefs.GetInt(key + "c"));
            }
            finally
            {
                DeleteKeys(key + "a", key + "b", key + "c");
            }
        }

        [Test]
        public void Batch_DeletesTheNamedKeysOnly()
        {
            string key = NewKey();
            try
            {
                foreach (string end in new[] { "a", "b", "c" }) PlayerPrefs.SetInt(key + end, 1);

                JArray results = Batch(Delete(key + "a"), Delete(key + "b"));

                CollectionAssert.AreEqual(new[] { "Success", "Success" }, results.ToObject<string[]>());
                Assert.IsFalse(PlayerPrefs.HasKey(key + "a"));
                Assert.IsFalse(PlayerPrefs.HasKey(key + "b"));
                Assert.IsTrue(PlayerPrefs.HasKey(key + "c"));
            }
            finally
            {
                DeleteKeys(key + "a", key + "b", key + "c");
            }
        }

        private static string NewKey() => "NexusTest_Batch_" + Guid.NewGuid().ToString("N");

        private static void DeleteKeys(params string[] keys)
        {
            foreach (string key in keys) PlayerPrefs.DeleteKey(key);
        }

        /// <summary>One batch entry; a null value is left out of the request.</summary>
        private static JObject Set(string key, JToken value, string type)
        {
            var parameters = new JObject { ["key"] = key, ["type"] = type };
            if (value != null) parameters["value"] = value;
            return new JObject { ["method"] = "set_player_pref", ["params"] = parameters };
        }

        private static JObject Delete(string key) =>
            new JObject { ["method"] = "delete_player_pref", ["params"] = new JObject { ["key"] = key } };

        private static JArray Batch(params JObject[] requests) =>
            (JArray)ResultOf("batch_execute", new JObject { ["requests"] = new JArray(requests) })["results"];

        private static JToken ResultOf(string method, JObject parameters)
        {
            JObject answer = CallRaw(method, parameters);
            Assert.IsNull(answer["error"], answer.ToString());
            return answer["result"];
        }

        private static string ErrorOf(string method, JObject parameters)
        {
            JObject answer = CallRaw(method, parameters);
            Assert.IsNotNull(answer["error"], answer.ToString());
            return answer["error"]["message"].ToString();
        }

        private static JObject CallRaw(string method, JObject parameters) =>
            JObject.Parse(MCPServerMethods.ProcessJsonRpc(new JObject
            {
                ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = method, ["params"] = parameters
            }.ToString(Formatting.None)));
    }
}
