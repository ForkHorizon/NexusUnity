using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Newtonsoft.Json.Linq;

namespace UnityMCP.Editor
{
    /// <summary>
    /// Runs Unity Project Auditor through reflection and adds Nexus Unity scene/style diagnostics for local editor health checks.
    /// </summary>
    /// <remarks>
    /// Audit execution dynamically locates ProjectAuditor assemblies, filters issues for the package or user project,
    /// scans active scene objects for missing scripts/materials, writes Nexus audit logs, and returns a JSON report.
    /// </remarks>
    public static partial class ProjectAuditorWrapper
    {
        private const string ProjectAuditorRulesPackageName = "com.unity.project-auditor-rules";

        private sealed class AuditorScope
        {
            internal bool IsSandbox;
            internal string TargetPath;
            internal string[] IgnorePatterns;
        }

        /// <summary>
        /// Runs the full audit from a Unity menu context and writes the JSON report to the Nexus audit log channel.
        /// </summary>
        public static void RunAuditMenu()
        {
            NexusEditorLog.Log(NexusLogCategory.Audit, "[Nexus] Starting Full Project Audit...", true);
            string report = RunAudit(false);
            NexusEditorLog.Log(NexusLogCategory.Audit, report);
        }

        /// <summary>
        /// Builds a JSON audit report from reflected Unity Project Auditor data, Nexus style checks, and active-scene health checks.
        /// </summary>
        /// <remarks>
        /// The method may load auditor types via reflection, inspect filesystem paths to decide package/user-project scope,
        /// read C# files for style limits, log audit progress, and catch auditor exceptions into the returned JSON payload.
        /// </remarks>
        public static string RunAudit(bool silent)
        {
            var result = new JObject();
            
            try
            {
                RunUnityProjectAuditor(result, silent);
                RunNexusStyleAudit(result);
            }
            catch (Exception e)
            {
                result["code_audit_error"] = e.Message;
            }

            var sceneIssues = new JArray();
            ScanSceneHealth(sceneIssues);
            result["scene_issues"] = sceneIssues;
            result["status"] = "Success";

            return result.ToString();
        }

        private static void RunUnityProjectAuditor(JObject result, bool silent)
        {
            var assembly = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name.Contains("ProjectAuditor"));
            if (assembly == null || !ShouldRunUnityProjectAuditor(silent))
            {
                return;
            }

            var auditorType = assembly.GetType("Unity.ProjectAuditor.Editor.ProjectAuditor");
            var paramsType = assembly.GetType("Unity.ProjectAuditor.Editor.AnalysisParams");
            if (auditorType == null || paramsType == null)
            {
                return;
            }

            var auditMethod = auditorType.GetMethods().FirstOrDefault(m => m.Name == "Audit" && m.GetParameters().Length == 2);
            if (auditMethod == null)
            {
                return;
            }

            var auditor = Activator.CreateInstance(auditorType);
            var analysisParams = Activator.CreateInstance(paramsType, new object[] { true });
            var report = auditMethod.Invoke(auditor, new object[] { analysisParams, null });
            if (report == null)
            {
                return;
            }

            ResolveAuditTarget(out bool isSandbox, out string targetPath, out _);
            NexusEditorLog.Log(NexusLogCategory.Audit, $"[Nexus Audit] START - isSandbox: {isSandbox}, targetPath: {targetPath}");

            var getAllIssuesMethod = report.GetType().GetMethod("GetAllIssues");
            var allIssues = (System.Collections.IEnumerable)getAllIssuesMethod.Invoke(report, null);
            var codeIssues = CollectProjectAuditorIssues(allIssues, isSandbox, targetPath);
            result["code_issues"] = codeIssues;
            result["num_total_issues"] = codeIssues.Count;
            NexusEditorLog.Log(NexusLogCategory.Audit, $"[Nexus Audit] END - Total Filtered: {codeIssues.Count}", true);
        }

        private static bool ShouldRunUnityProjectAuditor(bool silent)
        {
            bool hasRulesPackage = IsPackageResolved(ProjectAuditorRulesPackageName);
            if (!hasRulesPackage && !silent)
            {
                NexusEditorLog.Log(NexusLogCategory.Audit, "[Nexus Audit] Skipping Unity Project Auditor because no Project Auditor rules package is resolved.");
            }

            return hasRulesPackage;
        }

        private static bool IsPackageResolved(string packageName)
        {
            try
            {
                return UnityEditor.PackageManager.PackageInfo.FindForPackageName(packageName) != null;
            }
            catch
            {
                return false;
            }
        }

        private static JArray CollectProjectAuditorIssues(System.Collections.IEnumerable allIssues, bool isSandbox, string targetPath)
        {
            var codeIssues = new JArray();
            if (allIssues == null)
            {
                return codeIssues;
            }

            var scope = new AuditorScope
            {
                IsSandbox = isSandbox,
                TargetPath = targetPath,
                IgnorePatterns = new[] { "Newtonsoft.Json", "allocation", "usage", "System.Reflection", "System.Linq", "System.String.Concat", "ref type", "Closure", "UnityEngine.Object.name", "Debug.Log", "Implicit", "GetEntityId" }
            };

            foreach (var issue in allIssues)
            {
                AddProjectAuditorIssue(codeIssues, issue, scope);
            }

            return codeIssues;
        }

        private static void AddProjectAuditorIssue(JArray codeIssues, object issue, AuditorScope scope)
        {
            var t = issue.GetType();
            string category = t.GetProperty("Category")?.GetValue(issue)?.ToString() ?? "Unknown";
            string description = t.GetProperty("Description")?.GetValue(issue)?.ToString() ?? "No description";
            var location = t.GetProperty("Location")?.GetValue(issue);
            string filePath = GetAuditorIssuePath(location);

            if (ShouldSkipAuditorIssue(category, description, filePath, scope))
            {
                return;
            }

            var i = new JObject { ["category"] = category, ["description"] = description, ["file"] = filePath };
            if (location != null)
            {
                var locType = location.GetType();
                i["line"] = locType.GetProperty("Line")?.GetValue(location)?.ToString();
            }

            codeIssues.Add(i);
        }

        private static string GetAuditorIssuePath(object location)
        {
            return location?.GetType().GetProperty("Path")?.GetValue(location)?.ToString() ?? "";
        }

        private static bool ShouldSkipAuditorIssue(string category, string description, string filePath, AuditorScope scope)
        {
            if (category.Contains("Code"))
            {
                if (string.IsNullOrEmpty(filePath) || !filePath.StartsWith(scope.TargetPath))
                {
                    return true;
                }

                return scope.IsSandbox && scope.IgnorePatterns.Any(pattern => description.IndexOf(pattern, StringComparison.OrdinalIgnoreCase) >= 0);
            }

            return scope.IsSandbox && (string.IsNullOrEmpty(filePath) || (!filePath.Contains("com.forkhorizon.nexus.unity") && !filePath.Contains("Assets/NexusUnity")));
        }

        // Package development audits the package itself: embedded under Assets/NexusUnity, or a local file: package.
        // assetPath is what Unity reports in issues; diskPath is where the .cs files live.
        private static void ResolveAuditTarget(out bool isSandbox, out string assetPath, out string diskPath)
        {
            if (Directory.Exists("Assets/NexusUnity"))
            {
                isSandbox = true;
                assetPath = diskPath = "Assets/NexusUnity";
                return;
            }

            var package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(ProjectAuditorWrapper).Assembly);
            if (package != null && (package.source == UnityEditor.PackageManager.PackageSource.Local || package.source == UnityEditor.PackageManager.PackageSource.Embedded))
            {
                isSandbox = true;
                assetPath = package.assetPath;
                diskPath = package.resolvedPath;
                return;
            }

            isSandbox = false;
            assetPath = diskPath = "Assets";
        }

        private static void RunNexusStyleAudit(JObject result)
        {
            ResolveAuditTarget(out _, out string assetTargetPath, out string customTargetPath);
            var codeIssuesList = result["code_issues"] as JArray ?? new JArray();
            NexusEditorLog.Log(NexusLogCategory.Audit, $"[Nexus Style Audit] Scanning path: {customTargetPath}, current issues: {codeIssuesList.Count}");

            string[] files = Directory.GetFiles(customTargetPath, "*.cs", SearchOption.AllDirectories);
            int styleIssuesAdded = 0;
            foreach (var file in files)
            {
                string relativePath = (file.StartsWith(customTargetPath) ? assetTargetPath + file.Substring(customTargetPath.Length) : file.Replace(Directory.GetCurrentDirectory() + "/", "")).Replace("\\", "/");
                if (relativePath.Contains("Assets/")) relativePath = relativePath.Substring(relativePath.IndexOf("Assets/"));

                string[] lines = File.ReadAllLines(file);
                if (lines.Length <= 300)
                {
                    continue;
                }

                codeIssuesList.Add(new JObject { ["category"] = "Style", ["description"] = $"File exceeds 300 lines limit (Current: {lines.Length} lines).", ["file"] = relativePath, ["line"] = "1" });
                styleIssuesAdded++;
            }

            result["code_issues"] = codeIssuesList;
            result["num_total_issues"] = codeIssuesList.Count;
            NexusEditorLog.Log(NexusLogCategory.Audit, $"[Nexus Style Audit] Added {styleIssuesAdded} style issues. Total: {codeIssuesList.Count}", true);
        }

    }
}
