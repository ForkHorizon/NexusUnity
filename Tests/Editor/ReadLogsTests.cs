// Tests that the Nexus log list stores each Unity log message exactly once.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace UnityMCP.Editor.Tests
{
    public class ReadLogsTests
    {
        [Test]
        public void OneDebugLog_IsStoredOnce()
        {
            string text = UniqueText();
            LogAssert.Expect(LogType.Warning, text);

            Debug.LogWarning(text);

            Assert.AreEqual(1, Stored(text).Count);
            CollectionAssert.AreEqual(new[] { 1 }, CountsOf(text));
        }

        [Test]
        public void BackgroundThreadLog_IsStoredOnce()
        {
            string text = UniqueText();
            var thread = new Thread(() => Debug.LogWarning(text));

            thread.Start();
            thread.Join();

            Assert.AreEqual(1, Stored(text).Count);
        }

        [Test]
        public void TwoEqualLogs_AreStoredTwice()
        {
            string text = UniqueText();
            LogAssert.Expect(LogType.Warning, text);
            LogAssert.Expect(LogType.Warning, text);

            Debug.LogWarning(text);
            Debug.LogWarning(text);

            List<LogEntry> stored = Stored(text);
            Assert.AreEqual(2, stored.Count);
            Assert.AreNotEqual(stored[0].Id, stored[1].Id);
            CollectionAssert.AreEqual(new[] { 2 }, CountsOf(text));
        }

        [Test]
        public void SubscribingAgain_DoesNotStoreTwice()
        {
            string text = UniqueText();
            LogAssert.Expect(LogType.Warning, text);

            InvokeServerMethod("SubscribeEditorEvents");
            InvokeServerMethod("RuntimeInitLogs");
            Debug.LogWarning(text);

            Assert.AreEqual(1, Stored(text).Count);
        }

        // Unique, so other messages cannot disturb the counts and the list of an open Editor is never cleared.
        private static string UniqueText() => "nexus-log-" + Guid.NewGuid().ToString("N");

        private static List<LogEntry> Stored(string text) => MCPServer.GetLogs(int.MaxValue, "Warning", text);

        private static int[] CountsOf(string text)
        {
            var request = new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = 1,
                ["method"] = "read_logs",
                ["params"] = new JObject
                {
                    ["count"] = 10,
                    ["filter_type"] = "Warning",
                    ["search_text"] = text,
                    ["structured"] = true
                }
            };
            JObject answer = JObject.Parse(MCPServerMethods.ProcessJsonRpc(request.ToString()));
            return answer["result"]["logs"].Select(log => (int)log["Count"]).ToArray();
        }

        private static void InvokeServerMethod(string name)
        {
            MethodInfo method = typeof(MCPServer).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static);
            Assert.IsNotNull(method, name);
            method.Invoke(null, null);
        }
    }
}
