// Tests how work reaches Unity's main thread, and when the server starts after a script load.
// Tests how work reaches Unity's main thread: a call runs at most once, and never after its caller was told so.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace UnityMCP.Editor.Tests
{
    /// <summary>
    /// A test runs on the main thread, so nothing empties the queue while it waits. A task plays the client, and the
    /// test empties the queue by hand.
    /// </summary>
    public class MainThreadDispatchTests
    {
        private const string ProbeObjectName = "NexusDispatchProbe_7c1f";
        private const string ProbeMethod = "test_dispatch_probe";

        private int _defaultWaitMs;

        [SetUp]
        public void PrepareDispatch()
        {
            MCPServerMethods.Init();
            _defaultWaitMs = MCPServerMethods.MainThreadWaitMs;
        }

        [TearDown]
        public void RestoreDispatch()
        {
            SyncMethods().Remove(ProbeMethod);
            MCPServerMethods.MainThreadWaitMs = _defaultWaitMs;
            MCPServer.HandleMainThreadQueue();
            foreach (GameObject probe in ProbeObjects()) UnityEngine.Object.DestroyImmediate(probe);
        }

        [Test]
        public void TimedOutQueuedCall_IsNotExecutedLater()
        {
            string json = Request("create_game_object", new JObject { ["name"] = ProbeObjectName });
            MCPServerMethods.MainThreadWaitMs = 200;
            Task<string> client = Task.Run(() => MCPServerMethods.ProcessJsonRpc(json));
            Assert.IsTrue(client.Wait(5000), "The caller must get its answer although the queue stands still.");

            MCPServer.HandleMainThreadQueue();
            Assert.AreEqual(0, ProbeObjects().Length, "The call ran after its caller was told that it timed out.");
            AssertTimeout(client.Result, "not_applied", true,
                "Unity was busy for 1 s and did not start 'create_game_object'. It was NOT applied and will not run later. "
                + "Wait with unity_wait(condition=\"editor_idle\"), then send it again.");

            MCPServerMethods.MainThreadWaitMs = _defaultWaitMs;
            Task<string> again = Task.Run(() => MCPServerMethods.ProcessJsonRpc(json));
            Pump(again);
            Assert.IsNotNull(JObject.Parse(again.Result)["result"], again.Result);
            Assert.AreEqual(1, ProbeObjects().Length);
        }

        [Test]
        public void TimedOutRunningCall_SaysStillRunning()
        {
            int runs = 0;
            bool answeredWhileRunning = false;
            var answered = new ManualResetEventSlim(false);
            SyncMethods()[ProbeMethod] = _ =>
            {
                runs++;
                answeredWhileRunning = answered.Wait(5000);
                return "late";
            };

            // Long enough that a stall of this thread before the first pump does not end the wait of a queued call.
            MCPServerMethods.MainThreadWaitMs = 2000;
            Task<string> client = Task.Run(() => MCPServerMethods.ProcessJsonRpc(Request(ProbeMethod)));
            client.ContinueWith(_ => answered.Set(), TaskScheduler.Default);
            Pump(client);

            Assert.IsTrue(answeredWhileRunning, "The answer must come while the method still runs.");
            string seconds = System.Text.RegularExpressions.Regex.Match(client.Result, "running for ([1-5]) s ").Groups[1].Value;
            AssertTimeout(client.Result, "unknown", false,
                "'" + ProbeMethod + "' has been running for " + seconds + " s and is STILL RUNNING. Do not send it again; it may still be applied. "
                + "Call unity_editor_controller(action=\"get_server_status\") until mainThreadResponsive is true, then read the target back.");
            MCPServer.HandleMainThreadQueue();
            Assert.AreEqual(1, runs);
        }

        [Test]
        public void CompletedCall_ReturnsResult()
        {
            int remaining = -1;
            bool innerWasCurrent = false, outerCameBack = false;
            SyncMethods()[ProbeMethod] = _ =>
            {
                PendingCall outer = PendingCall.Current;
                remaining = outer.RemainingMs;
                PendingCall inner = null;
                inner = new PendingCall(() =>
                {
                    innerWasCurrent = ReferenceEquals(inner, PendingCall.Current);
                    throw new InvalidOperationException("inner");
                }, 1000);
                inner.Run();
                outerCameBack = ReferenceEquals(outer, PendingCall.Current) && inner.Failure?.Message == "inner";
                return "ok";
            };

            Task<string> client = Task.Run(() => MCPServerMethods.ProcessJsonRpc(Request(ProbeMethod)));
            Pump(client);

            JObject answer = JObject.Parse(client.Result);
            Assert.AreEqual("ok", answer["result"]?.ToString(), client.Result);
            Assert.IsNull(answer["error"]);
            Assert.That(remaining, Is.GreaterThan(0).And.LessThanOrEqualTo(MCPServerMethods.MainThreadWaitMs));
            Assert.IsTrue(innerWasCurrent, "Current must be the innermost call.");
            Assert.IsTrue(outerCameBack, "Current must be the outer call again.");
            Assert.IsNull(PendingCall.Current);
        }

        [Test]
        public void FailedCall_KeepsStackTraceOnly()
        {
            SyncMethods()[ProbeMethod] = _ => throw new InvalidOperationException("probe failed");
            Task<string> client = Task.Run(() => MCPServerMethods.ProcessJsonRpc(Request(ProbeMethod)));
            Pump(client);

            JToken error = JObject.Parse(client.Result)["error"];
            Assert.AreEqual("probe failed", error["message"].ToString());
            CollectionAssert.AreEqual(new[] { "stackTrace" }, ((JObject)error["data"]).Properties().Select(p => p.Name));
        }

        [Test]
        public void CallOnTheMainThread_HasNoPendingCall()
        {
            bool hadPendingCall = true;
            SyncMethods()[ProbeMethod] = _ =>
            {
                hadPendingCall = PendingCall.Current != null;
                return "direct";
            };

            JObject answer = JObject.Parse(MCPServerMethods.ProcessJsonRpc(Request(ProbeMethod)));
            Assert.AreEqual("direct", answer["result"]?.ToString());
            Assert.IsFalse(hadPendingCall);
        }

        [Test]
        public void RacingRunAndWait_NeverLoseOrRepeatAWork()
        {
            const int rounds = 5000;
            const int limitMs = 5000;
            PendingCall call = null;
            bool hasAnswer = false, toldStarted = false, inTime = true;
            using var barrier = new Barrier(2);
            Task caller = Task.Factory.StartNew(() =>
            {
                for (int i = 0; i < rounds; i++)
                {
                    if (!barrier.SignalAndWait(limitMs)) return;
                    Thread.SpinWait(i / 40 % 40);
                    hasAnswer = call.Wait();
                    toldStarted = call.WasStarted; // Read at once, as the real caller does: this decides what it is told.
                    if (!barrier.SignalAndWait(limitMs)) return;
                }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

            for (int i = 0; i < rounds && inTime; i++)
            {
                int runs = 0;
                call = new PendingCall(() => ++runs, 0);
                inTime = barrier.SignalAndWait(limitMs);
                Thread.SpinWait(i % 40);
                call.Run();
                inTime = inTime && barrier.SignalAndWait(limitMs);

                int expected = hasAnswer || toldStarted ? 1 : 0;
                Assert.AreEqual(expected, runs, $"Round {i}: answer {hasAnswer}, told started {toldStarted}");
                if (hasAnswer) Assert.AreEqual(1, (int)call.Result, $"Round {i}: the result was lost.");
            }

            Assert.IsTrue(inTime, "The two threads did not meet in time.");
            Assert.IsTrue(caller.Wait(limitMs));
        }

        [Test]
        public void AbandonedCall_NeverRuns()
        {
            int runs = 0;
            var abandoned = new PendingCall(() => ++runs, 0);
            Assert.IsFalse(abandoned.Wait());
            Assert.IsFalse(abandoned.WasStarted);
            abandoned.Run();
            abandoned.Run();
            Assert.AreEqual(0, runs);

            var done = new PendingCall(() => ++runs, 0);
            done.Run();
            Assert.IsTrue(done.Wait(), "A result that is there wins over a wait that has ended.");
            done.Run();
            Assert.AreEqual(1, runs);
        }

        [TestCase(null, 40000)]
        [TestCase("", 40000)]
        [TestCase("abc", 40000)]
        [TestCase("0", 40000)]
        [TestCase("-5", 40000)]
        [TestCase("99999999999", 40000)]
        [TestCase("5e3", 40000)]
        [TestCase("5,000", 40000)]
        [TestCase("5000,6000", 40000)]
        [TestCase("600000", 40000)]
        [TestCase("10000", 8000)]
        [TestCase("+5000", 3000)]
        [TestCase(" 5000 ", 3000)]
        [TestCase("2500", 1000)]
        [TestCase("1", 1000)]
        public void MainThreadWaitFor_ReadsTheHeader(string header, int expectedMs)
        {
            Assert.AreEqual(expectedMs, MCPServerMethods.MainThreadWaitFor(header));
        }

        private static void AssertTimeout(string answer, string outcome, bool retryable, string message)
        {
            JToken error = JObject.Parse(answer)["error"];
            Assert.IsNotNull(error, answer);
            Assert.AreEqual(message, error["message"].ToString());
            Assert.AreEqual(-32000, (int)error["code"]);
            var data = new JObject { ["code"] = "timeout", ["outcome"] = outcome, ["retryable"] = retryable };
            Assert.IsTrue(JToken.DeepEquals(data, error["data"]), answer);
        }

        /// <summary>Plays the Editor's update loop until the client has its answer.</summary>
        private static void Pump(Task client)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (!client.IsCompleted && clock.ElapsedMilliseconds < 5000)
            {
                MCPServer.HandleMainThreadQueue();
                Thread.Sleep(5);
            }

            Assert.IsTrue(client.IsCompleted, "No answer within 5 s.");
        }

        private static string Request(string method, JObject parameters = null) =>
            new JObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = method, ["params"] = parameters ?? new JObject() }.ToString();

        private static Dictionary<string, Func<JToken, JToken>> SyncMethods()
        {
            FieldInfo table = typeof(MCPServerMethods).GetField("_methods", BindingFlags.NonPublic | BindingFlags.Static);
            return (Dictionary<string, Func<JToken, JToken>>)table.GetValue(null);
        }

        private static GameObject[] ProbeObjects() =>
            Resources.FindObjectsOfTypeAll<GameObject>().Where(found => found.name == ProbeObjectName).ToArray();

        [Test]
        public void ImportWorker_DoesNotStart()
        {
            foreach (ServerState state in Enum.GetValues(typeof(ServerState)))
            {
                bool closed = state != ServerState.Running && state != ServerState.Starting;
                Assert.AreEqual(closed, MCPServer.ShouldAutoStart(false, true, state), $"Editor, wanted, {state}");
                Assert.IsFalse(MCPServer.ShouldAutoStart(false, false, state), $"Editor, not wanted, {state}");
                Assert.IsFalse(MCPServer.ShouldAutoStart(true, true, state), $"Worker, wanted, {state}");
                Assert.IsFalse(MCPServer.ShouldAutoStart(true, false, state), $"Worker, not wanted, {state}");
            }
        }

        // A test cannot be an import worker, so the place of the two guards is checked in the source.
        [Test]
        public void ImportWorker_GuardComesFirst()
        {
            AssertGuardBefore("Editor/MCPServer.cs", "internal static void Init()", "_mainThreadId");
            AssertGuardBefore("Editor/MCPServer.Networking.cs", "public static void Start()", "lock (_startLock)");
        }

        [Test]
        public void StopDuringTheDelay_CancelsTheAutoStart()
        {
            LogAssert.ignoreFailingMessages = true;
            WithStoppedServer(() =>
            {
                MCPServer.AutoStartWanted = true;
                MCPServer.ScheduleAutoStart();
                MCPServer.Stop();
                for (int i = 0; i < MCPServer.AutoStartTick; i++) MCPServer.HandleAutoStartTick();

                Assert.AreEqual(ServerState.Stopped, MCPServer.State);
                Assert.IsFalse(MCPServer.AutoStartWanted, "The server must also stay closed after the next reload.");
            });
        }

        [Test]
        public void AutoStart_StartsOnTheChosenTick()
        {
            LogAssert.ignoreFailingMessages = true;
            Assert.LessOrEqual(MCPServer.AutoStartTick, 5);
            WithStoppedServer(() =>
            {
                int port = MCPServer.Port;
                MCPServer.AutoStartWanted = true;
                // A script load and a Play start both schedule; the second replaces the first.
                MCPServer.ScheduleAutoStart();
                MCPServer.ScheduleAutoStart();
                Assert.AreEqual(1, AutoStartHandlers());

                for (int i = 1; i < MCPServer.AutoStartTick; i++) MCPServer.HandleAutoStartTick();
                Assert.AreEqual(ServerState.Stopped, MCPServer.State, "Too early.");

                MCPServer.HandleAutoStartTick();
                Assert.AreNotEqual(ServerState.Stopped, MCPServer.State);
                Assert.AreEqual(0, AutoStartHandlers(), "The handler must remove itself.");
                WaitUntilStarted();
                Assert.AreEqual(ServerState.Running, MCPServer.State, MCPServer.LastError);
                Assert.AreEqual(port, MCPServer.Port);
            });
        }

        // The Editor does not tick while a void test runs, so only the test itself calls the handler.
        private static void WithStoppedServer(Action body)
        {
            int savedPort = MCPServer.Port;
            bool savedWish = MCPServer.AutoStartWanted;
            try
            {
                if (MCPServer.State != ServerState.Stopped) MCPServer.Stop();
                var probe = new TcpListener(IPAddress.Loopback, 0);
                probe.Start();
                MCPServer.Port = ((IPEndPoint)probe.LocalEndpoint).Port;
                probe.Stop();
                body();
            }
            finally
            {
                EditorApplication.update -= MCPServer.HandleAutoStartTick;
                WaitUntilStarted();
                MCPServer.Stop();
                MCPServer.Port = savedPort;
                MCPServer.AutoStartWanted = savedWish;
                LogAssert.ignoreFailingMessages = false;
            }
        }

        private static void WaitUntilStarted() =>
            SpinWait.SpinUntil(() => MCPServer.State != ServerState.Starting, 5000);

        private static int AutoStartHandlers() =>
            Array.FindAll(EditorApplication.update?.GetInvocationList() ?? Array.Empty<Delegate>(),
                entry => entry.Method.Name == nameof(MCPServer.HandleAutoStartTick)).Length;

        private static void AssertGuardBefore(string file, string method, string later)
        {
            string source = File.ReadAllText(Path.Combine(TestPaths.PackageRoot, file));
            int start = source.IndexOf(method, StringComparison.Ordinal);
            Assert.GreaterOrEqual(start, 0, method);
            int guard = source.IndexOf("IsAssetImportWorkerProcess()", start, StringComparison.Ordinal);
            int next = source.IndexOf(later, start, StringComparison.Ordinal);
            Assert.GreaterOrEqual(guard, 0, $"{file}: no import worker guard.");
            Assert.Less(guard, next, $"{file}: the guard must come before {later}.");
        }
    }
}
