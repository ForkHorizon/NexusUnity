// EditMode tests: a request that meets MCPServerMethods.Init() still finds every method.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityMCP.Editor.Commands;

namespace UnityMCP.Editor.Tests
{
    public class MethodRegistryTests
    {
        private const string ProbeId = "nexus_test.table_probe";

        [SetUp]
        public void SetUp()
        {
            MCPServerMethods.Init();
        }

        [Test]
        public void InitWhileReading_NeverMissesAMethod()
        {
            string[] requests =
            {
                Request("get_server_status"),
                Request("attach_existing_session"),
                Request("wait_for_asset_import_idle", new JObject { ["timeout_seconds"] = 0 }),
                Request("wait_for_asset_import_idle", new JObject { ["timeout_seconds"] = 0 })
            };
            string bad = null;
            bool stop = false;
            int inits = 0;
            bool ended;
            var running = new CountdownEvent(requests.Length);
            Task[] readers = requests.Select(request => Task.Factory.StartNew(() =>
            {
                running.Signal();
                while (!Volatile.Read(ref stop))
                {
                    string answer = Ask(request);
                    if (HasResult(answer)) continue;
                    Interlocked.CompareExchange(ref bad, answer, null);
                    return;
                }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();

            try
            {
                Assert.IsTrue(running.Wait(5000), "The reading threads did not start.");
                Stopwatch watch = Stopwatch.StartNew();
                while (watch.ElapsedMilliseconds < 10000 && Volatile.Read(ref bad) == null
                       && (inits < 200 || watch.ElapsedMilliseconds < 2000))
                {
                    MCPServerMethods.Init();
                    inits++;
                }
            }
            finally
            {
                Volatile.Write(ref stop, true);
                ended = Task.WaitAll(readers, 5000);
            }

            Assert.IsNull(bad, $"Bad answer after {inits} calls of Init: {bad}");
            Assert.IsTrue(ended, "A reading thread is stuck.");
            Assert.GreaterOrEqual(inits, 200);
        }

        [Test]
        public void HeldTable_IsNotTouchedByInit()
        {
            foreach (string name in new[] { "_methods", "_asyncMethods" })
            {
                FieldInfo field = typeof(MCPServerMethods).GetField(name, BindingFlags.NonPublic | BindingFlags.Static);
                var held = (IDictionary)field.GetValue(null);
                int count = held.Count;
                IDictionaryEnumerator entries = held.GetEnumerator();
                Assert.IsTrue(entries.MoveNext(), name);

                MCPServerMethods.Init();

                int seen = 1;
                while (entries.MoveNext()) seen++;
                Assert.AreEqual(count, seen, name);
                Assert.AreEqual(count, held.Count, name);
                Assert.AreNotSame(held, field.GetValue(null), name);
            }
        }

        [Test]
        public void RequestInTheMiddleOfInit_IsAnswered()
        {
            WithPublishedProbe(probe =>
            {
                string answer = null;
                probe.OnNextDescriptor = () => answer = AskFromAnotherThread();
                MCPServerMethods.Init();
                AssertProbeAnswered(answer);
            });
        }

        [Test]
        public void FailedInit_KeepsTheOldTables()
        {
            WithPublishedProbe(probe =>
            {
                probe.OnNextDescriptor = () => throw new InvalidOperationException("table probe");
                Assert.Throws<InvalidOperationException>(() => MCPServerMethods.Init());
                AssertProbeAnswered(AskFromAnotherThread());
            });
        }

        private static void WithPublishedProbe(Action<TableProbe> body)
        {
            NexusCommandRegistry.EnsureCreated();
            var commands = (List<INexusCommand>)typeof(NexusCommandRegistry)
                .GetField("Unique", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
            var probe = new TableProbe();
            commands.Insert(0, probe);
            try
            {
                MCPServerMethods.Init();
                body(probe);
            }
            finally
            {
                commands.Remove(probe);
                MCPServerMethods.Init();
                // A request that missed the table waits in this queue; this lets its thread go.
                MCPServer.HandleMainThreadQueue();
            }
        }

        private static string AskFromAnotherThread()
        {
            Task<string> call = Task.Run(() => Ask(Request(ProbeId)));
            return call.Wait(3000) ? call.Result : null;
        }

        private static void AssertProbeAnswered(string answer)
        {
            Assert.IsNotNull(answer, "No answer within 3 s.");
            Assert.AreEqual(true, (bool?)JObject.Parse(answer).SelectToken("result.probe"), answer);
        }

        private static string Ask(string request) =>
            MCPServerMethods.ProcessJsonRpcAsync(request).GetAwaiter().GetResult();

        private static bool HasResult(string answer) =>
            JObject.Parse(answer)["result"] is JToken result && result.Type != JTokenType.Null;

        private static string Request(string method, JObject parameters = null) =>
            new JObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = method, ["params"] = parameters ?? new JObject() }
                .ToString(Newtonsoft.Json.Formatting.None);

        /// <summary>A command that runs an action once, at the moment Init() registers it.</summary>
        private sealed class TableProbe : INexusCommand
        {
            private readonly NexusCommandDescriptor _descriptor =
                new NexusCommandDescriptor { Id = ProbeId, DispatchAsync = true };

            internal Action OnNextDescriptor;

            public NexusCommandDescriptor Descriptor
            {
                get
                {
                    Action action = OnNextDescriptor;
                    OnNextDescriptor = null;
                    action?.Invoke();
                    return _descriptor;
                }
            }

            public Task<JToken> ExecuteAsync(JToken parameters, CancellationToken cancellationToken) =>
                Task.FromResult<JToken>(new JObject { ["probe"] = true });
        }
    }
}
