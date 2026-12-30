// Checks that a server started right after a stop keeps its Running state.
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine.TestTools;

namespace UnityMCP.Editor.Tests
{
    /// <summary>
    /// Tests for stopping and starting the server without a pause.
    /// </summary>
    public class ServerRestartTests
    {
        [Test]
        public async Task Restart_WithoutPause_StaysRunning()
        {
            LogAssert.ignoreFailingMessages = true;
            int originalPort = MCPServer.Port;
            try
            {
                for (int restart = 0; restart < 15; restart++)
                {
                    MCPServer.Stop();
                    MCPServer.Port = FreePort();
                    MCPServer.Start();
                    for (int i = 0; i < 250 && MCPServer.State == ServerState.Starting; i++) await Task.Delay(20);
                    await Task.Delay(50); // Time for the accept loop of the previous server to end.
                    Assert.AreEqual(ServerState.Running, MCPServer.State, $"restart {restart}");
                }
            }
            finally
            {
                MCPServer.Stop();
                await Task.Delay(300);
                MCPServer.Port = originalPort;
                LogAssert.ignoreFailingMessages = false;
            }
        }

        private static int FreePort()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            return port;
        }
    }
}
