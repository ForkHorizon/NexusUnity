// Checks the server side of what the bridge action read_logs relies on: filter_type and search_text.
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;

namespace UnityMCP.Editor.Tests
{
    public class ReadLogsFilterTests
    {
        private List<LogEntry> _kept;

        [SetUp]
        public void SetUp()
        {
            MCPServerMethods.Init();
            _kept = MCPServer.GetLogs(int.MaxValue, null, null);
            MCPServer.ClearLogs();
        }

        [TearDown]
        public void TearDown()
        {
            MCPServer.ClearLogs();
            foreach (LogEntry entry in Enumerable.Reverse(_kept)) MCPServer.AddLog(entry);
        }

        [Test]
        public void FilterType_IgnoresCaseAndReturnsOnlyThisType()
        {
            var types = new Dictionary<string, LogType>
            {
                ["error"] = LogType.Error,
                ["Exception"] = LogType.Exception,
                ["WARNING"] = LogType.Warning,
                ["log"] = LogType.Log
            };
            var messages = types.ToDictionary(pair => pair.Key, pair => Add(pair.Value));

            foreach (var pair in types)
            {
                List<JToken> logs = CallRaw(new JObject { ["count"] = 100, ["filter_type"] = pair.Key });
                Assert.That(logs.Select(l => (string)l["Type"]), Is.All.EqualTo(pair.Value.ToString()), pair.Key);
                Assert.That(logs.Select(l => (string)l["Message"]), Has.Member(messages[pair.Key]), pair.Key);
            }
        }

        [Test]
        public void SearchText_FindsTheEntryBehindNewerOnes()
        {
            string wanted = Add(LogType.Log);
            for (int i = 0; i < 5; i++) Add(LogType.Log);

            List<JToken> logs = CallRaw(new JObject { ["count"] = 1, ["search_text"] = wanted });

            Assert.That(logs.Select(l => (string)l["Message"]), Is.EqualTo(new[] { wanted }));
        }

        private static string Add(LogType type)
        {
            string message = "read_logs filter test " + Guid.NewGuid().ToString("N");
            MCPServer.AddLog(new LogEntry(1, message, "", type));
            return message;
        }

        private static List<JToken> CallRaw(JObject parameters)
        {
            JObject response = JObject.Parse(MCPServerMethods.ProcessJsonRpc(
                new JObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "read_logs", ["params"] = parameters }.ToString()));
            Assert.That(response["error"], Is.Null, response.ToString());
            return response["result"]["logs"].ToList();
        }
    }
}
