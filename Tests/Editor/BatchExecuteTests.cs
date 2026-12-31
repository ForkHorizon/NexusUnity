// EditMode tests: batch_execute counts the requests that failed, and starts nothing after a stop or its time limit.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;

namespace UnityMCP.Editor.Tests
{
    public class BatchExecuteTests
    {
        private const string ProbeMethod = "test_batch_probe";
        private const int NoSuchId = 999999999;

        private string _prefix;
        private int _reserveMs;
        private int _minimumMs;

        [SetUp]
        public void SetUp()
        {
            MCPServerMethods.Init();
            _prefix = "NexusBatch_" + Guid.NewGuid().ToString("N") + "_";
            _reserveMs = MCPServerMethods.BatchReserveMs;
            _minimumMs = MCPServerMethods.BatchMinimumMs;
        }

        [TearDown]
        public void TearDown()
        {
            Methods().Remove(ProbeMethod);
            MCPServerMethods.BatchReserveMs = _reserveMs;
            MCPServerMethods.BatchMinimumMs = _minimumMs;
            foreach (GameObject made in Resources.FindObjectsOfTypeAll<GameObject>().Where(go => go.name.StartsWith(_prefix, StringComparison.Ordinal)))
                UnityEngine.Object.DestroyImmediate(made);
        }

        [Test]
        public void InnerError_IsCountedAndListed()
        {
            JObject result = Batch("continue", Create("A"), Deactivate(NoSuchId), Create("B"));

            AssertCounts(result, "Partial", 2, 1, 0);
            CollectionAssert.AreEqual(new[] { 1 }, Failed(result));
            Assert.AreEqual("partial", (string)result["code"]);
            Assert.AreEqual("partial", (string)result["outcome"]);
            Assert.AreEqual(false, (bool)result["retryable"]);
            Assert.AreEqual(3, ((JArray)result["results"]).Count);
            StringAssert.Contains("1 of 3 operations failed: 1", (string)result["message"]);
            StringAssert.Contains("The others were applied", (string)result["message"]);
            Assert.IsTrue(Exists("A") && Exists("B"));

            result = Batch("continue", Deactivate(NoSuchId), Deactivate(NoSuchId));
            AssertCounts(result, "Partial", 0, 2, 0);
            StringAssert.Contains("2 of 2 operations failed: 0, 1", (string)result["message"]);
            StringAssert.DoesNotContain("The others", (string)result["message"]);
        }

        [Test]
        public void Stop_KeepsEarlierAndSkipsLater()
        {
            JObject result = Batch("stop", Create("A"), Deactivate(NoSuchId), Create("B"));

            AssertCounts(result, "Partial", 1, 1, 1);
            CollectionAssert.AreEqual(new[] { 1 }, Failed(result));
            Assert.IsTrue(Exists("A"), "What was applied before the failure stays.");
            Assert.IsFalse(Exists("B"), "Nothing may run after the failure.");
            Assert.AreEqual("Skipped", (string)result["results"][2]["status"]);
            StringAssert.Contains("Operation 1 failed", (string)result["message"]);
            StringAssert.Contains("Not run: operation 2.", (string)result["message"]);
        }

        [TestCase(10, 3, "Applied and kept: operations 0-2. Not run: operations 4-9. Correct operation 3, then send only operations 3-9 again.")]
        [TestCase(10, 0, "in part. Not run: operations 1-9. Correct operation 0, then send only operations 0-9 again.")]
        [TestCase(10, 9, "Applied and kept: operations 0-8. Correct operation 9, then send only operation 9 again.")]
        [TestCase(1, 0, "in part. Correct operation 0, then send only operation 0 again.")]
        public void Stop_MessageNamesTheRanges(int count, int failing, string end)
        {
            Methods()[ProbeMethod] = p => (int)p["n"] == failing ? throw new Exception("no") : "ok";

            JObject result = Batch("stop", Enumerable.Range(0, count).Select(n => Request(ProbeMethod, new JObject { ["n"] = n })).ToArray());

            AssertCounts(result, "Partial", failing, 1, count - failing - 1);
            StringAssert.StartsWith($"Operation {failing} failed, see its entry in results; it may have been applied in part.", (string)result["message"]);
            StringAssert.EndsWith(end, (string)result["message"]);
        }

        [Test]
        public void WithoutOnError_ContinuesAsToday()
        {
            foreach (JToken onError in new[] { null, JValue.CreateNull() })
            {
                JObject result = Batch(onError, Create("A"), Deactivate(NoSuchId), Create("B"));

                AssertCounts(result, "Partial", 2, 1, 0);
                var entries = (JArray)result["results"];
                Assert.AreEqual(3, entries.Count);
                Assert.AreEqual(_prefix + "A", (string)entries[0]["data"]["name"]);
                Assert.IsTrue(JToken.DeepEquals(new JObject { ["status"] = "Error", ["message"] = "Object not found" }, entries[1]), entries[1].ToString());
                Assert.AreEqual(_prefix + "B", (string)entries[2]["data"]["name"]);
                Assert.IsTrue(Exists("A") && Exists("B"));
            }
        }

        [Test]
        public void FailedStatusResult_CountsAsFailure()
        {
            JToken id = Batch(null, Create("Lamp"))["results"][0]["data"]["instance_id"];
            Batch(null, Request("add_component", new JObject { ["instance_id"] = id, ["component_name"] = "Light" }));

            JObject result = Batch("continue",
                UpdateLight(id, new JObject { ["m_NoSuchField"] = 1 }),
                UpdateLight(id, new JObject { ["m_Intensity"] = 2.5, ["m_NoSuchField"] = 1 }),
                UpdateLight(id, null));

            AssertCounts(result, "Partial", 0, 3, 0);
            Assert.AreEqual("Failed", (string)result["results"][0]["status"]);
            Assert.AreEqual("Partial", (string)result["results"][1]["status"]);
            Assert.AreEqual("No data provided", (string)result["results"][2]);
        }

        [TestCase("any", "{\"status\":\"Failed\"}", true)]
        [TestCase("any", "{\"status\":\"Error\"}", true)]
        [TestCase("any", "{\"status\":\"Timeout\"}", true)]
        [TestCase("any", "{\"status\":\"Partial\"}", true)]
        [TestCase("any", "{\"status\":\"RolledBack\"}", true)]
        [TestCase("any", "{\"status\":\"NotEntering\"}", true)]
        [TestCase("any", "{\"ok\":false}", true)]
        [TestCase("update_component", "\"No data provided\"", true)]
        [TestCase("any", "{\"status\":\"Success\"}", false)]
        [TestCase("any", "{\"status\":\"Submitted\"}", false)]
        [TestCase("any", "{\"status\":\"failed\"}", false)]
        [TestCase("any", "{\"status\":3}", false)]
        [TestCase("any", "{\"name\":\"A\"}", false)]
        [TestCase("any", "{\"ok\":true}", false)]
        [TestCase("any", "{\"ok\":\"false\"}", false)]
        [TestCase("inspect_component", "{\"ok\":false,\"status\":\"Success\"}", false)]
        [TestCase("set_player_pref", "\"Success\"", false)]
        [TestCase("get_player_pref", "\"No data provided\"", false)]
        [TestCase("invoke_method", "{\"status\":\"Failed\"}", false)]
        [TestCase("invoke_method", "{\"ok\":false}", false)]
        [TestCase("component_values", "{\"status\":\"Failed\"}", false)]
        [TestCase("component_values", "{\"ok\":false}", false)]
        [TestCase("any", "null", false)]
        [TestCase("any", "7", false)]
        [TestCase("any", "[{\"status\":\"Failed\"}]", false)]
        public void IsFailedResult_ReadsOnlyOurAnswers(string method, string answer, bool failed)
        {
            Assert.AreEqual(failed, MCPServerMethods.IsFailedResult(method, JToken.Parse(answer)));
            Assert.IsFalse(MCPServerMethods.IsFailedResult(method, null));
        }

        [Test]
        public void AllSucceed_HasNoMessage()
        {
            JObject two = Batch("stop", Create("A"), Create("B"));
            AssertCounts(two, "Success", 2, 0, 0);
            JObject none = Batch("stop");
            AssertCounts(none, "Success", 0, 0, 0);
            Assert.AreEqual(0, ((JArray)none["results"]).Count);

            foreach (JObject result in new[] { two, none })
            {
                Assert.AreEqual(0, Failed(result).Length);
                foreach (string key in new[] { "message", "code", "outcome", "retryable" })
                    Assert.IsFalse(result.ContainsKey(key), key);
            }
        }

        [Test]
        public void UnknownOnError_RunsNothing()
        {
            foreach (JToken onError in new JToken[] { "maybe", "Stop", "", 3, new JArray("stop") })
            {
                JObject response = Send(onError, Create("A"));
                StringAssert.Contains("Nothing was changed", (string)response["error"]?["message"], onError.ToString());
                Assert.IsFalse(Exists("A"));
            }
        }

        [Test]
        public void RequestThatIsNoObject_CountsAsFailure()
        {
            JObject result = Batch("continue", Create("A"), "x", JValue.CreateNull(), new JArray(), new JObject(), new JObject { ["method"] = "" }, Create("B"));

            AssertCounts(result, "Partial", 2, 5, 0);
            CollectionAssert.AreEqual(new[] { 1, 2, 3, 4, 5 }, Failed(result));
            StringAssert.Contains("must be an object with method and params", (string)result["results"][1]["message"]);
            Assert.IsTrue(Exists("A") && Exists("B"));
        }

        [Test]
        public void TimeBudget_SkipsTheRest()
        {
            int runs = 0;
            bool fails = false;
            Methods()[ProbeMethod] = _ =>
            {
                runs++;
                Thread.Sleep(80);
                return fails ? throw new Exception("late") : "ok";
            };
            MCPServerMethods.BatchMinimumMs = 0;
            MCPServerMethods.BatchReserveMs = MCPServerMethods.MainThreadWaitMs - 100;
            JToken[] four = Enumerable.Range(0, 4).Select(_ => (JToken)Request(ProbeMethod, null)).ToArray();

            JObject result = Batch("continue", four);
            Assert.AreEqual("Partial", (string)result["status"]);
            Assert.AreEqual("timeout", (string)result["code"]);
            Assert.AreEqual(0, (int)result["failed"]);
            Assert.GreaterOrEqual((int)result["skipped"], 1);
            Assert.AreEqual(4, (int)result["applied"] + (int)result["skipped"]);
            Assert.AreEqual((int)result["applied"], runs);
            Assert.AreEqual(4, ((JArray)result["results"]).Count);
            StringAssert.Contains("(1 s)", (string)result["message"]);
            StringAssert.Contains("Not run: operation", (string)result["message"]);

            AssertCounts(Batch(null, four), "Success", 4, 0, 0);

            fails = true;
            result = Batch("continue", four);
            Assert.AreEqual("timeout", (string)result["code"]);
            Assert.AreEqual(0, (int)result["applied"]);
            Assert.GreaterOrEqual((int)result["failed"], 1);
            StringAssert.Contains("Failed: 0", (string)result["message"]);
            StringAssert.Contains("Not run:", (string)result["message"]);
        }

        [Test]
        public void TooLittleTime_StartsNothing()
        {
            JObject fromTheCaller = null;
            new PendingCall(() => fromTheCaller = Batch("stop", Create("A")), MCPServerMethods.BatchReserveMs + 1000).Run();
            MCPServerMethods.BatchReserveMs = MCPServerMethods.MainThreadWaitMs - 1000;
            JObject withoutACaller = Batch("stop", Create("A"));

            foreach (JObject result in new[] { fromTheCaller, withoutACaller })
            {
                AssertCounts(result, "Failed", 0, 0, 1);
                Assert.AreEqual("busy", (string)result["code"]);
                Assert.AreEqual("not_applied", (string)result["outcome"]);
                Assert.AreEqual(true, (bool)result["retryable"]);
                StringAssert.Contains("NOT applied", (string)result["message"]);
                Assert.AreEqual("Skipped", (string)result["results"][0]["status"]);
            }
            Assert.IsFalse(Exists("A"));
            AssertCounts(Batch(null, Create("A")), "Success", 1, 0, 0);
        }

        [Test]
        public void TimeBudget_LastOperationMayEndAfterIt()
        {
            Methods()[ProbeMethod] = _ =>
            {
                Thread.Sleep(150);
                return "ok";
            };
            MCPServerMethods.BatchMinimumMs = 0;
            MCPServerMethods.BatchReserveMs = MCPServerMethods.MainThreadWaitMs - 100;

            AssertCounts(Batch("stop", Request(ProbeMethod, null)), "Success", 1, 0, 0);
        }

        [Test]
        public void FailedCreate_IsNamedWithTheIdOfItsObject()
        {
            JObject result = Batch("stop", Create("A"), CreateDimLamp("Lamp"), Create("B"));

            AssertCounts(result, "Partial", 1, 1, 1);
            Assert.IsTrue(Exists("Lamp"), "The object is made although a value could not be written.");
            StringAssert.EndsWith("Correct operation 1, then send only operations 1-2 again." + ExistingObjects(result, 1)
                + ", then send only operation 2.", (string)result["message"]);

            result = Batch("stop", CreateDimLamp("Lamp"));
            StringAssert.EndsWith("send only operation 0 again." + ExistingObjects(result, 0) + ".", (string)result["message"]);

            result = Batch("continue", CreateDimLamp("C"), Deactivate(NoSuchId), CreateDimLamp("D"), Create("E"));
            AssertCounts(result, "Partial", 1, 3, 0);
            StringAssert.EndsWith("send only them again." + ExistingObjects(result, 0, 2) + ".", (string)result["message"]);
        }

        [Test]
        public void FailureWithoutAnObject_SaysNothingAboutObjects()
        {
            foreach (string onError in new[] { "stop", "continue" })
                StringAssert.DoesNotContain("already exist", (string)Batch(onError, Create("A"), Deactivate(NoSuchId), Create("B"))["message"]);
        }

        [Test]
        public void TimeBudget_NamesTheObjectOfAFailedCreate()
        {
            Methods()[ProbeMethod] = _ =>
            {
                Thread.Sleep(150);
                return new JObject { ["status"] = "Partial", ["data"] = new JObject { ["instance_id"] = -7 } };
            };
            MCPServerMethods.BatchMinimumMs = 0;
            MCPServerMethods.BatchReserveMs = MCPServerMethods.MainThreadWaitMs - 100;

            JObject result = Batch("continue", Request(ProbeMethod, null), Create("A"));

            Assert.AreEqual("timeout", (string)result["code"]);
            StringAssert.EndsWith("as a new batch." + ExistingObjects(result, 0) + ".", (string)result["message"]);
        }

        private JObject CreateDimLamp(string name) => Request("create_hierarchy", new JObject
        {
            ["tree"] = JObject.Parse("{\"name\":\"" + _prefix + name + "\",\"components\":[\"Light\"],\"properties\":{\"Light\":{\"m_Intensity\":\"dim\"}}}")
        });

        private static string ExistingObjects(JObject result, params int[] indexes) =>
            " But these objects already exist: "
            + string.Join(", ", indexes.Select(index => $"operation {index} (instance_id {result["results"][index]["data"]["instance_id"]})"))
            + ". Do not create them again; repair each by its instance_id";

        private JObject Create(string name) => Request("create_game_object", new JObject { ["name"] = _prefix + name });

        private bool Exists(string name) => GameObject.Find(_prefix + name) != null;

        private static JObject Deactivate(JToken id) => Request("set_active", new JObject { ["instance_id"] = id, ["active"] = false });

        private static JObject UpdateLight(JToken id, JObject properties)
        {
            var parameters = new JObject { ["instance_id"] = id, ["component_name"] = "Light" };
            if (properties != null) parameters["properties"] = properties;
            return Request("update_component", parameters);
        }

        private static JObject Request(string method, JObject parameters) => new JObject { ["method"] = method, ["params"] = parameters };

        private static JObject Send(JToken onError, params JToken[] requests)
        {
            var parameters = new JObject { ["requests"] = new JArray(requests) };
            if (onError != null) parameters["on_error"] = onError;
            return JObject.Parse(MCPServerMethods.ProcessJsonRpc(new JObject { ["id"] = 1, ["method"] = "batch_execute", ["params"] = parameters }.ToString()));
        }

        private static JObject Batch(JToken onError, params JToken[] requests)
        {
            JObject response = Send(onError, requests);
            Assert.IsNotNull(response["result"], response.ToString());
            return (JObject)response["result"];
        }

        private static void AssertCounts(JObject result, string status, int applied, int failed, int skipped)
        {
            string found = $"{result["status"]} {result["applied"]}/{result["failed"]}/{result["skipped"]}";
            Assert.AreEqual($"{status} {applied}/{failed}/{skipped}", found, result.ToString());
        }

        private static int[] Failed(JObject result) => result["failed_indexes"].Select(index => (int)index).ToArray();

        private static Dictionary<string, Func<JToken, JToken>> Methods() =>
            (Dictionary<string, Func<JToken, JToken>>)typeof(MCPServerMethods).GetField("_methods", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
    }
}
