// Resolves the package root on disk for tests that read package sources.
using System.IO;

namespace UnityMCP.Editor.Tests
{
    /// <summary>Disk location of the package under test, whether it is installed as a package or embedded under Assets/.</summary>
    internal static class TestPaths
    {
        internal static readonly string PackageRoot =
            UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(MCPServer).Assembly)?.resolvedPath
            ?? Path.Combine(TestPaths.PackageRoot);
    }
}
