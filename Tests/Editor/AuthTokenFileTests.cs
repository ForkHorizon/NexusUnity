// EditMode tests for the access rights and the content of the auth token file.
using System;
using System.Diagnostics;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace UnityMCP.Editor.Tests
{
    public class AuthTokenFileTests
    {
        private const string Token = "test-token";
        private string _folder;
        private string _path;

        [SetUp]
        public void SetUp()
        {
            if (Application.platform == RuntimePlatform.WindowsEditor)
                Assert.Ignore("File modes are a macOS and Linux feature.");
            _folder = Path.Combine(Path.GetTempPath(), "nexus-token-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_folder);
            _path = Path.Combine(_folder, "token.txt");
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
        }

        [Test]
        public void TokenFile_IsOwnerOnly()
        {
            MCPServer.WriteTokenFile(_path, Token, MCPServerMethods.RestrictToOwner);

            Assert.AreEqual("600", ModeOf(_path));
            Assert.AreEqual(Token, File.ReadAllText(_path));
        }

        [Test]
        public void TokenFile_ExistingWideModeIsRepaired()
        {
            File.WriteAllText(_path, "old");
            RunTool("/bin/chmod", "644 \"" + _path + "\"");
            Assert.AreEqual("644", ModeOf(_path));

            MCPServer.WriteTokenFile(_path, Token, MCPServerMethods.RestrictToOwner);

            Assert.AreEqual("600", ModeOf(_path));
            Assert.AreEqual(Token, File.ReadAllText(_path));
        }

        [Test]
        public void TokenFile_IsRestrictedBeforeTheTokenIsWritten()
        {
            foreach (string before in new[] { string.Empty, "old" })
            {
                if (before.Length > 0) File.WriteAllText(_path, before);
                int calls = 0;
                string seen = null;

                MCPServer.WriteTokenFile(_path, Token, p =>
                {
                    calls++;
                    seen = File.ReadAllText(p);
                    return 0;
                });

                Assert.AreEqual(1, calls);
                Assert.AreEqual(before, seen);
                Assert.AreEqual(Token, File.ReadAllText(_path));
            }
        }

        [Test]
        public void RestrictToOwner_MissingFile_ReturnsErrno()
        {
            Assert.AreEqual(2, MCPServerMethods.RestrictToOwner(Path.Combine(_folder, "missing.txt")));
        }

        [Test]
        public void TokenFile_ModeCannotBeSet_WarnsOnceAndStillWrites()
        {
            int warnings = 0;
            bool tokenLogged = false;
            void OnLog(string message, string stackTrace, LogType type)
            {
                if (message.Contains("Could not restrict permissions")) warnings++;
                if (message.Contains(Token)) tokenLogged = true;
            }

            LogAssert.Expect(LogType.Warning,
                "[MCP] Could not restrict permissions of Library/NexusUnityAuthToken.txt (errno 1). Other users of this machine may read the token.");
            Application.logMessageReceived += OnLog;
            try
            {
                MCPServer.WriteTokenFile(_path, Token, _ => 1);
            }
            finally
            {
                Application.logMessageReceived -= OnLog;
            }

            Assert.AreEqual(1, warnings);
            Assert.IsFalse(tokenLogged);
            Assert.AreEqual(Token, File.ReadAllText(_path));
        }

        [Test]
        public void ProjectTokenFile_IsOwnerOnly()
        {
            string path = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Library", "NexusUnityAuthToken.txt"));

            Assert.AreEqual("600", ModeOf(path));
            // Not AreEqual: its failure message would print the token.
            Assert.IsTrue(MCPServer.ReadTokenFile() == MCPServer.AuthToken, "The token file does not hold the current token.");
        }

        private static string ModeOf(string path) =>
            Application.platform == RuntimePlatform.OSXEditor
                ? RunTool("/usr/bin/stat", "-f %Lp \"" + path + "\"")
                : RunTool("stat", "-c %a \"" + path + "\"");

        private static string RunTool(string tool, string arguments)
        {
            var info = new ProcessStartInfo(tool, arguments) { UseShellExecute = false, RedirectStandardOutput = true };
            using (var process = Process.Start(info))
            {
                string output = process.StandardOutput.ReadToEnd().Trim();
                process.WaitForExit();
                return output;
            }
        }
    }
}
