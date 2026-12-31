// Tests that a text which looks like a date reaches every method, answer and config file as it was sent.
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;

namespace UnityMCP.Editor.Tests
{
    public class DateTextTests
    {
        // Every way of changing this text shows: the fraction ends with a zero, and it has a time zone.
        private const string Date = "2026-12-24T15:02:11.120+05:00";
        private const string UtcDate = "2026-12-24T15:02:11Z";

        private GameObject _go;
        private TextMesh _textMesh;

        [SetUp]
        public void CreateProbe()
        {
            MCPServerMethods.Init();
            _go = new GameObject("DateTextProbe", typeof(MeshRenderer), typeof(TextMesh));
            _textMesh = _go.GetComponent<TextMesh>();
        }

        [TearDown]
        public void DestroyProbe() => UnityEngine.Object.DestroyImmediate(_go);

        [Test]
        public void Rename_StoresTheNameAsSent()
        {
            Send("set_property", SetPropertyParams(_go, "m_Name"));
            Assert.AreEqual(Date, _go.name);
            StringAssert.Contains($"\"name\":\"{Date}\"", Send("get_game_object", new JObject { ["instance_id"] = _go.GetRawId() }));
        }

        [Test]
        public void FindByPath_FindsAnObjectNamedLikeADate()
        {
            _go.name = Date;
            StringAssert.Contains($"\"name\":\"{Date}\"", Send("find_by_path", new JObject { ["path"] = Date }));
        }

        [TestCase(UtcDate)]
        [TestCase("2026-12-24T15:02:11")]
        [TestCase(Date)]
        [TestCase("/Date(1234567890)/")]
        [TestCase("2026-12-24")]
        public void PlayerPref_KeepsTheText(string text)
        {
            string key = "NexusTest_Date_" + Guid.NewGuid().ToString("N");
            try
            {
                Send("set_player_pref", new JObject { ["key"] = key, ["value"] = text });
                Assert.AreEqual(text, PlayerPrefs.GetString(key));
                StringAssert.Contains($"\"{text}\"", Send("get_player_pref", new JObject { ["key"] = key }));
                var missing = new JObject { ["key"] = key + "_missing", ["default"] = text };
                StringAssert.Contains($"\"{text}\"", Send("get_player_pref", missing));
            }
            finally
            {
                PlayerPrefs.DeleteKey(key);
                PlayerPrefs.Save();
            }
        }

        [TestCase("set_property")]
        [TestCase("properties")]
        [TestCase("json_data")]
        [TestCase("batch_execute")]
        [TestCase("invoke_method")]
        public void StringField_KeepsTheText(string route)
        {
            string answer = SetTextBy(route);
            Assert.AreEqual(Date, _textMesh.text, answer);
        }

        [Test]
        public void ReadLogs_FindsADateText()
        {
            string marker = Guid.NewGuid().ToString("N");
            MCPServer.AddLog(new LogEntry(1, marker + " saved at " + Date, "", LogType.Log));
            StringAssert.Contains(marker, Send("read_logs", new JObject { ["search_text"] = Date }));
        }

        [Test]
        public void Lint_ReportsTheObjectNameAsItIs()
        {
            _go.name = Date;
            _go.GetComponent<MeshRenderer>().sharedMaterials = new Material[1];
            StringAssert.Contains($"\"object\":\"{Date}\"", Send("lint_project", new JObject()));
        }

        [Test]
        public void EveryEntrance_ReturnsTheIdAsSent()
        {
            string request = Request("ping_main_thread", new JObject());
            string expected = $"\"id\":\"{Date}\"";
            StringAssert.Contains(expected, MCPServerMethods.ProcessJsonRpc(request));
            StringAssert.Contains(expected, MCPServerMethods.ProcessJsonRpc(new StringReader(request)));
            StringAssert.Contains(expected, MCPServerMethods.ProcessJsonRpcAsync(request).GetAwaiter().GetResult());
        }

        [Test]
        public void RequestId_MayLookLikeADate()
        {
            string answer = Send("nexus.group_compile_errors", new JObject { ["request_id"] = Date });
            StringAssert.Contains($"\"request_id\":\"{Date}\"", answer);
        }

        [Test]
        public void DateParameter_StaysUtc()
        {
            var value = (DateTime)CallPrivate(typeof(MCPServerMethods), "ConvertJsonArgument", typeof(DateTime), new JValue(UtcDate));
            Assert.AreEqual(new DateTime(2026, 12, 24, 15, 2, 11), value);
            Assert.AreEqual(DateTimeKind.Utc, value.Kind);
        }

        [Test]
        public void DateOverload_IsStillFound()
        {
            Assert.IsTrue(CanMap(typeof(int), new JArray(UtcDate, 1)));
            Assert.IsFalse(CanMap(typeof(string), new JArray(UtcDate, 1)));
            Assert.IsFalse(CanMap(typeof(int), new JArray("abc", 1)));
        }

        [Test]
        public void ConfigFiles_KeepForeignTexts()
        {
            string root = Path.Combine(Path.GetTempPath(), "NexusDateTextTests_" + Guid.NewGuid().ToString("N"));
            try
            {
                var cursor = NexusMcpConfigGenerator.BuildAll("/bridge.py", "/python3", Path.Combine(root, "Project"), Path.Combine(root, "Home"))
                    .First(client => client.Kind == NexusMcpClientKind.Cursor);
                Directory.CreateDirectory(Path.GetDirectoryName(cursor.ConfigPath));
                File.WriteAllText(cursor.ConfigPath, "{ \"mcpServers\": { \"other\": { \"env\": { \"SINCE\": \"" + Date + "\" } } } }");

                var loaded = (JObject)CallPrivate(typeof(MCPCliInstaller), "LoadOrCreateJsonObject", cursor.ConfigPath);
                StringAssert.Contains(Date, loaded.ToString(Formatting.None));

                // The written file holds the real auth token, so a failure must not print it.
                Assert.IsTrue(NexusMcpConfigGenerator.WriteConfig(cursor).Success);
                string written = File.ReadAllText(cursor.ConfigPath);
                Assert.IsTrue(written.Contains(Date), "the text of the other server");
                Assert.IsTrue(written.Contains("nexus-unity"), "the nexus-unity entry");
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
        }

        [Test]
        public void TextAfterTheRequest_IsStillAParseError()
        {
            string answer = MCPServerMethods.ProcessJsonRpc(Request("ping_main_thread", new JObject()) + "{}");
            StringAssert.Contains("-32700", answer);
        }

        private static string Request(string method, JObject parameters) =>
            new JObject { ["jsonrpc"] = "2.0", ["id"] = Date, ["method"] = method, ["params"] = parameters }.ToString(Formatting.None);

        // Returns the raw answer on purpose: JObject.Parse in a test would change the text itself.
        private static string Send(string method, JObject parameters) => MCPServerMethods.ProcessJsonRpc(Request(method, parameters));

        private static JObject SetPropertyParams(UnityEngine.Object target, string property) =>
            new JObject { ["instance_id"] = target.GetRawId(), ["property_name"] = property, ["value"] = Date };

        private string SetTextBy(string route)
        {
            var target = new JObject { ["instance_id"] = _go.GetRawId(), ["component_name"] = "TextMesh" };
            var text = new JObject { ["m_Text"] = Date };
            switch (route)
            {
                case "set_property":
                    return Send(route, SetPropertyParams(_textMesh, "m_Text"));
                case "invoke_method":
                    target["method_name"] = "set_text";
                    target["arguments"] = new JArray(Date);
                    return Send(route, target);
                case "json_data":
                    target["json_data"] = text.ToString(Formatting.None);
                    return Send("update_component", target);
                case "batch_execute":
                    target["json_data"] = text.ToString(Formatting.None);
                    var entry = new JObject { ["method"] = "update_component", ["params"] = target };
                    return Send(route, new JObject { ["requests"] = new JArray(entry) });
                default:
                    target["properties"] = text;
                    return Send("update_component", target);
            }
        }

        private static object CallPrivate(Type type, string method, params object[] arguments) =>
            type.GetMethod(method, BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, arguments);

        private static bool CanMap(Type secondParameter, JArray arguments)
        {
            MethodInfo stamp = typeof(DateTextTests).GetMethod(nameof(Stamp), BindingFlags.NonPublic | BindingFlags.Static,
                null, new[] { typeof(DateTime), secondParameter }, null);
            return (bool)CallPrivate(typeof(MCPServerMethods), "CanMapArguments", stamp.GetParameters(), arguments);
        }

        private static void Stamp(DateTime when, int count) { }

        private static void Stamp(DateTime when, string note) { }
    }
}
