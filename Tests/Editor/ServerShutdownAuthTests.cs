// Checks over real HTTP that shutdown_server needs the auth token and get_server_status does not.
using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Reflection;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine.TestTools;

namespace UnityMCP.Editor.Tests
{
    /// <summary>
    /// Tests for the auth token check of the shutdown_server method.
    /// </summary>
    public class ServerShutdownAuthTests
    {
        [Test]
        public void ShutdownServer_IsNotAnAuthExemptProbe()
        {
            var isProbe = typeof(MCPServer).GetMethod("IsProbeMethod", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.IsNotNull(isProbe);
            Assert.IsFalse((bool)isProbe.Invoke(null, new object[] { "{\"method\":\"shutdown_server\"}" }));
        }

        [Test]
        public async Task ShutdownServer_WithoutToken_Returns401AndKeepsRunning()
        {
            LogAssert.ignoreFailingMessages = true;
            await WithRunningServerAsync(async port =>
            {
                Assert.AreEqual(HttpStatusCode.Unauthorized, await PostRpcAsync(port, "shutdown_server", null), "no token");
                Assert.AreEqual(HttpStatusCode.Unauthorized, await PostRpcAsync(port, "shutdown_server", "wrong"), "wrong token");
                Assert.AreEqual(ServerState.Running, MCPServer.State, "A rejected request must not stop the server.");
                Assert.AreEqual(HttpStatusCode.OK, await PostRpcAsync(port, "get_server_status", null), "status stays open");
            });
        }

        [Test]
        public async Task ShutdownServer_WithToken_Stops()
        {
            LogAssert.ignoreFailingMessages = true;
            await WithRunningServerAsync(async port =>
            {
                // The call closes the listener while it is being answered, so any other status, or none, is fine.
                Assert.AreNotEqual(HttpStatusCode.Unauthorized, await PostRpcAsync(port, "shutdown_server", MCPServer.AuthToken));
                await WaitForStateAsync(ServerState.Stopped, 3000);
            });
        }

        // Runs the body against a server on a free port, never the default one, then restores port and log checks.
        private static async Task WithRunningServerAsync(Func<int, Task> body)
        {
            int originalPort = MCPServer.Port;
            try
            {
                await StopAndSettleAsync();
                var probe = new TcpListener(IPAddress.Loopback, 0);
                probe.Start();
                int port = MCPServer.Port = ((IPEndPoint)probe.LocalEndpoint).Port;
                probe.Stop();
                MCPServer.Start();
                await WaitForStateAsync(ServerState.Running, 5000);
                await body(port);
            }
            finally
            {
                await StopAndSettleAsync();
                MCPServer.Port = originalPort;
                LogAssert.ignoreFailingMessages = false;
            }
        }

        // The pause lets the old accept loop end (it would mark the next server as stopped) and a late error be logged.
        private static async Task StopAndSettleAsync()
        {
            MCPServer.Stop();
            await Task.Delay(300);
        }

        private static async Task WaitForStateAsync(ServerState expected, int timeoutMs)
        {
            for (int waited = 0; waited < timeoutMs && MCPServer.State != expected; waited += 100) await Task.Delay(100);
            Assert.AreEqual(expected, MCPServer.State);
        }

        // Returns the HTTP status, or null when the connection breaks before an answer arrives.
        private static async Task<HttpStatusCode?> PostRpcAsync(int port, string method, string token)
        {
            using (var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) })
            using (var content = new StringContent($"{{\"jsonrpc\":\"2.0\",\"method\":\"{method}\",\"id\":1}}"))
            {
                if (token != null) content.Headers.Add("X-Nexus-Unity-Token", token);
                try
                {
                    using (var response = await client.PostAsync($"http://127.0.0.1:{port}/", content)) return response.StatusCode;
                }
                catch (Exception e) when (e is HttpRequestException || e is TaskCanceledException
                    || e is IOException || e is WebException || e is ObjectDisposedException)
                {
                    return null;
                }
            }
        }
    }
}
