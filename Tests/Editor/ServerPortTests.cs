using NUnit.Framework;
using UnityEngine;
using UnityEditor;
using System.IO;
using System;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine.TestTools;

namespace UnityMCP.Editor.Tests
{
    /// <summary>
    /// Tests for the MCPServer port management and state transitions.
    /// </summary>
    public class ServerPortTests
    {
        private const int TEST_PORT = 9999;

        [TearDown]
        public void Cleanup()
        {
            // Reset state if we touched it, but only if it's not the default port server
            // to avoid stopping the main session.
            if (MCPServer.State != ServerState.Stopped && MCPServer.Port != 8081)
            {
                MCPServer.Stop();
            }
        }

        [Test]
        public void IsPortBusy_DetectsLocalListener()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, TEST_PORT);
            try
            {
                listener.Start();
                
                // The new logic should catch it via TcpClient connect.
                bool isBusy = (bool)InvokePrivateMethod("IsPortBusy", TEST_PORT);
                Assert.IsTrue(isBusy, "IsPortBusy should detect the active TcpListener on Loopback");
            }
            finally
            {
                listener.Stop();
            }
        }

        [Test]
        public void AuthToken_IsRequiredForNetworkRequests()
        {
            string token = MCPServer.AuthToken;

            Assert.IsFalse((bool)InvokePrivateMethod("IsAuthorizedToken", (object)null));
            Assert.IsFalse((bool)InvokePrivateMethod("IsAuthorizedToken", ""));
            Assert.IsFalse((bool)InvokePrivateMethod("IsAuthorizedToken", "wrong-token"));
            Assert.IsTrue((bool)InvokePrivateMethod("IsAuthorizedToken", token));
        }

        [Test]
        public void AuthToken_PersistsAcrossSessionStateReset()
        {
            string initialToken = MCPServer.AuthToken;
            Assert.IsFalse(string.IsNullOrEmpty(initialToken), "Auth token should be non-empty");

            var authTokenField = typeof(MCPServer).GetField("_authToken", BindingFlags.NonPublic | BindingFlags.Static);
            authTokenField?.SetValue(null, null);

            var sessionKeyField = typeof(MCPServer).GetField("AuthSessionStateKey", BindingFlags.NonPublic | BindingFlags.Static);
            string sessionKey = (string)sessionKeyField?.GetValue(null) ?? "NexusUnity_AuthToken";
            SessionState.SetString(sessionKey, string.Empty);

            string restoredToken = MCPServer.AuthToken;
            Assert.AreEqual(initialToken, restoredToken, "AuthToken should persist across SessionState resets");
        }

        [Test]
        public void GetPortOwner_IdentifiesProcess()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, TEST_PORT);
            try
            {
                listener.Start();
                string owner = (string)InvokePrivateMethod("GetPortOwner", TEST_PORT);
                
                // Should contain "Unity" on Mac/Windows if running from Editor
                Assert.IsFalse(string.IsNullOrEmpty(owner), "GetPortOwner should not return empty string");
                Assert.AreNotEqual("Unknown Process", owner, "Should identify the process");
            }
            finally
            {
                listener.Stop();
            }
        }

        [Test]
        public async Task Start_OnFreeLoopbackPort_BindsThatPort()
        {
            LogAssert.ignoreFailingMessages = true;
            int originalPort = MCPServer.Port;
            try
            {
                int port = await StartTestServerAsync();
                Assert.AreEqual(port, MCPServer.Port, "Server should bind the port it was given.");
                Assert.IsTrue(IsPortBusy(port), "Server should listen on its port.");
            }
            finally
            {
                MCPServer.Stop();
                MCPServer.Port = originalPort;
                LogAssert.ignoreFailingMessages = false;
            }
        }

        [Test]
        public async Task ServerState_Lifecycle()
        {
            // Wait for any background activity to settle
            await Task.Delay(500);
            
            // This is a loose test because background auto-start might be happening
            Assert.That(MCPServer.State, Is.Not.EqualTo(ServerState.Starting), "Should not be stuck in Starting");
        }

        [Test]
        public async Task WebSocketConnection_DoesNotBlockConcurrentHttpRequests()
        {
            LogAssert.ignoreFailingMessages = true;
            int originalPort = MCPServer.Port;
            try
            {
                int port = await StartTestServerAsync();
                string token = MCPServer.AuthToken;

                using (var ws = new System.Net.WebSockets.ClientWebSocket())
                {
                    ws.Options.SetRequestHeader("X-Nexus-Unity-Token", token);
                    var connectTask = ws.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/"), CancellationToken.None);
                    var completedTask = await Task.WhenAny(connectTask, Task.Delay(2000));
                    Assert.AreEqual(connectTask, completedTask, "WebSocket should connect within 2s");

                    await VerifyConcurrentHttpRequestAsync(port, token);

                    if (ws.State == System.Net.WebSockets.WebSocketState.Open)
                    {
                        await ws.CloseAsync(System.Net.WebSockets.WebSocketCloseStatus.NormalClosure, "Test done", CancellationToken.None);
                    }
                }
            }
            finally
            {
                MCPServer.Stop();
                MCPServer.Port = originalPort;
                LogAssert.ignoreFailingMessages = false;
            }
        }

        /// <summary>
        /// Starts the server on a free loopback port, never the default one, so another Editor that owns the default
        /// port (with Pipeline selected, Start then stays Stopped by design) cannot fail these tests.
        /// </summary>
        /// <returns>The port the test server was given.</returns>
        private async Task<int> StartTestServerAsync()
        {
            if (MCPServer.State != ServerState.Stopped)
            {
                MCPServer.Stop();
                await Task.Delay(200);
            }

            int port = FreeLoopbackPort();
            MCPServer.Port = port;
            MCPServer.Start();
            int timeout = 50;
            while (MCPServer.State == ServerState.Starting && timeout-- > 0)
            {
                await Task.Delay(100);
            }

            Assert.AreEqual(ServerState.Running, MCPServer.State, "Server should be running");
            return port;
        }

        private static int FreeLoopbackPort()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        private static bool IsPortBusy(int port)
        {
            try
            {
                using (var client = new TcpClient())
                {
                    client.Connect(IPAddress.Loopback, port);
                    return true;
                }
            }
            catch (SocketException)
            {
                return false;
            }
        }

        private async Task VerifyConcurrentHttpRequestAsync(int port, string token)
        {
            using (var httpClient = new System.Net.Http.HttpClient())
            {
                var requestContent = new System.Net.Http.StringContent(
                    "{\"jsonrpc\":\"2.0\",\"method\":\"get_server_status\",\"id\":1}",
                    System.Text.Encoding.UTF8,
                    "application/json"
                );
                requestContent.Headers.Add("X-Nexus-Unity-Token", token);

                var httpTask = httpClient.PostAsync($"http://127.0.0.1:{port}/", requestContent);
                var finished = await Task.WhenAny(httpTask, Task.Delay(2000));

                Assert.AreEqual(httpTask, finished, "HTTP request should respond while WebSocket connection is active");
                var response = await httpTask;
                Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
            }
        }

        private object InvokePrivateMethod(string methodName, params object[] args)
        {
            var method = typeof(MCPServer).GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Static);
            if (method == null) throw new Exception($"Method {methodName} not found in MCPServer");
            return method.Invoke(null, args);
        }

        [Test]
        public void ProbeMethodBypassOnlyAppliesToActualRpcMethod()
        {
            var isProbe = typeof(MCPServer).GetMethod("IsProbeMethod", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.IsNotNull(isProbe);
            Assert.IsTrue((bool)isProbe.Invoke(null, new object[] { "{\"method\":\"get_server_status\"}" }));
            Assert.IsFalse((bool)isProbe.Invoke(null, new object[] { "{\"method\":\"capture_game_view_screenshot\",\"params\":{\"x\":\"get_server_status\"}}" }));
            Assert.IsFalse((bool)isProbe.Invoke(null, new object[] { "not json get_server_status" }));
        }

        [Test]
        public async Task Start_OffMainThread_IsQueuedOnTheUpdateLoop()
        {
            LogAssert.ignoreFailingMessages = true;
            int savedPort = MCPServer.Port;
            try
            {
                if (MCPServer.State != ServerState.Stopped) MCPServer.Stop();
                await Task.Delay(200);
                int port = FreeLoopbackPort();
                MCPServer.Port = port;

                Assert.IsTrue(Task.Run(() => MCPServer.Start()).Wait(2000), "Start must return at once.");
                // No await before this check: delayCall does run in a test run and would empty its list.
                Assert.IsFalse(IsStartInDelayCall(), "delayCall does not run while Unity is in the background.");

                for (int i = 0; i < 50 && MCPServer.State != ServerState.Running; i++) await Task.Delay(100);
                Assert.AreEqual(ServerState.Running, MCPServer.State);
                Assert.IsTrue(IsPortBusy(port), "Server should listen on its port.");
            }
            finally
            {
                // A Start that is still queued must run now, not later on the restored port.
                EditorApplication.delayCall -= MCPServer.Start;
                MCPServer.HandleMainThreadQueue();
                MCPServer.Stop();
                MCPServer.Port = savedPort;
                LogAssert.ignoreFailingMessages = false;
            }
        }

        private static bool IsStartInDelayCall()
        {
            Delegate[] entries = EditorApplication.delayCall?.GetInvocationList() ?? Array.Empty<Delegate>();
            return Array.Exists(entries, e => e.Method.Name == "Start" && e.Method.DeclaringType == typeof(MCPServer));
        }

        [Test]
        public async Task TimeoutHeader_ShortensTheMainThreadWait()
        {
            LogAssert.ignoreFailingMessages = true;
            int savedPort = MCPServer.Port;
            try
            {
                int port = await StartTestServerAsync();
                string token = MCPServer.AuthToken;
                Task<string> call = Task.Run(() => PostPingAsync(port, token, 3000));

                // Blocks the main thread on purpose: with an await the Editor would empty the queue and the call would succeed.
                Assert.IsTrue(call.Wait(10000), "The server must answer before the client gives up.");
                var answer = Newtonsoft.Json.Linq.JObject.Parse(call.Result);
                Assert.AreEqual("not_applied", answer.SelectToken("error.data.outcome")?.ToString(), call.Result);
            }
            finally
            {
                MCPServer.Stop();
                MCPServer.Port = savedPort;
                LogAssert.ignoreFailingMessages = false;
            }
        }

        private static async Task<string> PostPingAsync(int port, string token, int timeoutMs)
        {
            using var client = new System.Net.Http.HttpClient();
            client.DefaultRequestHeaders.Add("X-Nexus-Unity-Token", token);
            client.DefaultRequestHeaders.Add("X-Nexus-Timeout-Ms", timeoutMs.ToString(System.Globalization.CultureInfo.InvariantCulture));
            var body = new System.Net.Http.StringContent("{\"jsonrpc\":\"2.0\",\"method\":\"ping_main_thread\",\"id\":1}");
            var response = await client.PostAsync($"http://127.0.0.1:{port}/", body).ConfigureAwait(false);
            return await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        }
    }
}
