using System;
using System.Globalization;
using System.IO;
using System.Threading;
using UnityEditor;
using UnityEngine;
using Newtonsoft.Json.Linq;

namespace UnityMCP.Editor
{
    // Package version resolution and auth-token lifecycle. Split out of
    // MCPServer.cs to keep each file under the readability line budget; this is
    // the same partial MCPServer class.
    public static partial class MCPServer
    {
        private static string ReadPackageVersion()
        {
            try
            {
                var pkgInfo = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(MCPServer).Assembly);
                if (pkgInfo != null && !string.IsNullOrEmpty(pkgInfo.version))
                {
                    return pkgInfo.version;
                }
            }
            catch { }

            try
            {
                string packageJsonPath = Path.GetFullPath(Path.Combine(UnityEngine.Application.dataPath, "NexusUnity", "package.json"));
                if (!File.Exists(packageJsonPath))
                {
                    packageJsonPath = Path.GetFullPath(Path.Combine(UnityEngine.Application.dataPath, "..", "package.json"));
                }
                if (File.Exists(packageJsonPath))
                {
                    var json = JObject.Parse(File.ReadAllText(packageJsonPath));
                    string ver = json["version"]?.ToString();
                    if (!string.IsNullOrEmpty(ver)) return ver;
                }
            }
            catch { }

            return "1.6.2";
        }

        internal static string AuthToken => EnsureAuthToken();

        private static readonly object AuthTokenLock = new object();

        private static string EnsureAuthToken()
        {
            if (!string.IsNullOrEmpty(_authToken)) return _authToken;

            lock (AuthTokenLock)
            {
                if (!string.IsNullOrEmpty(_authToken)) return _authToken;

                bool isMainThread = _mainThreadId != -1 && Thread.CurrentThread.ManagedThreadId == _mainThreadId;

                if (isMainThread)
                {
                    try
                    {
                        _authToken = SessionState.GetString(AuthSessionStateKey, string.Empty);
                    }
                    catch { }
                }

                if (string.IsNullOrEmpty(_authToken))
                {
                    _authToken = ReadTokenFile();
                }

                if (string.IsNullOrEmpty(_authToken))
                {
                    _authToken = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
                }

                if (isMainThread)
                {
                    try
                    {
                        SessionState.SetString(AuthSessionStateKey, _authToken);
                    }
                    catch { }
                }

                WriteTokenFile(_authToken);
                return _authToken;
            }
        }

        internal static string RotateAuthToken()
        {
            lock (AuthTokenLock)
            {
                _authToken = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
                bool isMainThread = _mainThreadId != -1 && Thread.CurrentThread.ManagedThreadId == _mainThreadId;
                if (isMainThread)
                {
                    try
                    {
                        SessionState.SetString(AuthSessionStateKey, _authToken);
                    }
                    catch { }
                }
                WriteTokenFile(_authToken);
                return _authToken;
            }
        }

        private static void WriteTokenFile(string token)
        {
            try
            {
                string projectRoot = Path.GetFullPath(Path.Combine(UnityEngine.Application.dataPath, ".."));
                string libraryDir = Path.Combine(projectRoot, "Library");
                if (!Directory.Exists(libraryDir))
                {
                    Directory.CreateDirectory(libraryDir);
                }
                WriteTokenFile(Path.Combine(libraryDir, "NexusUnityAuthToken.txt"), token, MCPServerMethods.RestrictToOwner);
            }
            catch { }
        }

        internal static void WriteTokenFile(string tokenPath, string token, Func<string, int> restrictToOwner)
        {
            // The mode is set while the file does not hold the new token yet.
            if (!File.Exists(tokenPath)) File.Create(tokenPath).Dispose();
            int errno = restrictToOwner(tokenPath);
            if (errno != 0)
            {
                NexusEditorLog.Warning(NexusLogCategory.Server,
                    $"[MCP] Could not restrict permissions of Library/NexusUnityAuthToken.txt (errno {errno.ToString(CultureInfo.InvariantCulture)}). Other users of this machine may read the token.");
            }
            File.WriteAllText(tokenPath, token);
        }

        internal static string ReadTokenFile()
        {
            try
            {
                string projectRoot = Path.GetFullPath(Path.Combine(UnityEngine.Application.dataPath, ".."));
                string tokenPath = Path.Combine(projectRoot, "Library", "NexusUnityAuthToken.txt");
                if (File.Exists(tokenPath))
                {
                    return File.ReadAllText(tokenPath).Trim();
                }
            }
            catch { }
            return null;
        }
    }
}
