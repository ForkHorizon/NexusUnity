// Tests how work reaches Unity's main thread, and when the server starts after a script load.
using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using NUnit.Framework;
using UnityEditor;
using UnityEngine.TestTools;

namespace UnityMCP.Editor.Tests
{
    public class MainThreadDispatchTests
    {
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
