using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Linq;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json;

namespace UnityMCP.Editor
{
    /// <summary>
    /// Owns Nexus Unity JSON-RPC method registration and dispatch for Unity editor automation.
    /// </summary>
    /// <remarks>
    /// Initialization must occur on the Unity Editor main thread before registering scene, asset, component, UI, input,
    /// logging, and diagnostic methods. Dispatched requests can read or mutate editor state, access validated project files,
    /// run editor APIs, and return JSON-RPC error responses when a method fails.
    /// </remarks>
    public static partial class MCPServerMethods
    {
        private static int _mainThreadId = -1;

        /// <summary>How long a caller waits for the main thread, counted from the moment its call is queued.</summary>
        internal static int MainThreadWaitMs = 40000;

        private static bool _isMainThread => Thread.CurrentThread.ManagedThreadId == _mainThreadId;

        private static Dictionary<string, Func<JToken, JToken>> _methods = new Dictionary<string, Func<JToken, JToken>>();
        private static Dictionary<string, Func<JToken, System.Threading.Tasks.Task<JToken>>> _asyncMethods = new Dictionary<string, Func<JToken, System.Threading.Tasks.Task<JToken>>>();

        // Requests read this pair on their own threads. Init fills new tables and publishes them with one write.
        private sealed class MethodTables
        {
            internal readonly Dictionary<string, Func<JToken, JToken>> Sync;
            internal readonly Dictionary<string, Func<JToken, System.Threading.Tasks.Task<JToken>>> Async;

            internal MethodTables(
                Dictionary<string, Func<JToken, JToken>> sync,
                Dictionary<string, Func<JToken, System.Threading.Tasks.Task<JToken>>> async)
            {
                Sync = sync;
                Async = async;
            }
        }

        // Must stay below _methods and _asyncMethods: static initialisers run in the order of the text.
        private static volatile MethodTables _published = new MethodTables(_methods, _asyncMethods);

        internal static void Init()
        {
            if (_mainThreadId == -1) 
            {
                _mainThreadId = Thread.CurrentThread.ManagedThreadId;
                NexusEditorLog.Log(NexusLogCategory.Api, $"[MCP] Main Thread ID captured: {_mainThreadId}");
            }
            
            if (!_isMainThread)
            {
                NexusEditorLog.Warning(NexusLogCategory.Api, "[MCP] MCPServerMethods.Init called from non-main thread. Registration skipped to avoid state corruption.");
                return;
            }

            MCPServer.RefreshMainThreadCachedState();
            CacheEnvironmentPaths();
            NexusEditorLog.Log(NexusLogCategory.Api, "[MCP] MCPServerMethods.Init starting...");
            _methods = new Dictionary<string, Func<JToken, JToken>>();
            _asyncMethods = new Dictionary<string, Func<JToken, System.Threading.Tasks.Task<JToken>>>();
            ClearCache();
            RegisterCoreMethods();
            RegisterSceneMethods();
            RegisterDiscoveryMethods();
            RegisterEditorMethods();
            RegisterAssetMethods();
            RegisterHierarchyMethods();
            RegisterComponentMethods();
            RegisterSerializationMethods();
            RegisterUIMethods();
            RegisterHighValueMethods();
            RegisterPlayerPrefsMethods();
            RegisterScriptableObjectMethods();
            RegisterReflectionMethods();
            RegisterSyncMethods();
            RegisterInputMethods();
            RegisterSnapshotMethods();
            RegisterTimelineMethods();
            RegisterContextMethods();
            RegisterDeltaMethods();
            Commands.NexusLegacyCommandProjection.Register(_methods, _asyncMethods);
            _published = new MethodTables(_methods, _asyncMethods);
            NexusEditorLog.Log(NexusLogCategory.Api, $"[MCP] MCPServerMethods.Init completed. Registered {_methods.Count} sync and {_asyncMethods.Count} async methods.");        }

        /// <summary>
        /// Parses and processes a JSON-RPC request string for the local Nexus Unity server.
        /// </summary>
        /// <remarks>
        /// Request execution may call editor automation methods with side effects such as scene changes, asset I/O,
        /// selection updates, UI manipulation, or server control. Invalid JSON is caught and converted into a JSON-RPC parse error.
        /// </remarks>
        public static string ProcessJsonRpc(string json)
        {
            try
            {
                JObject request = NexusJson.Parse(json);
                return ProcessJsonRequest(request, MainThreadWaitMs);
            }
            catch (Exception e)
            {
                return CreateErrorResponse(null, -32700, $"Parse error: {e.Message}");
            }
        }



        /// <summary>
        /// Processes a JSON-RPC request from a <see cref="TextReader"/> without taking ownership of the reader.
        /// </summary>
        /// <remarks>
        /// The underlying <see cref="JsonTextReader"/> uses <c>CloseInput = false</c>, so callers remain responsible for
        /// stream lifetime. Parse and execution exceptions are returned as JSON-RPC error response strings.
        /// </remarks>
        public static string ProcessJsonRpc(TextReader reader)
        {
            try
            {
                using (var jsonReader = new JsonTextReader(reader))
                {
                    jsonReader.CloseInput = false;
                    jsonReader.DateParseHandling = DateParseHandling.None;
                    JObject request = JObject.Load(jsonReader);
                    return ProcessJsonRequest(request, MainThreadWaitMs);
                }
            }
            catch (Exception e) { return CreateErrorResponse(null, -32700, $"Parse error (Reader): {e.Message}"); }
        }

        /// <summary>
        /// Asynchronously processes a JSON-RPC request string for the local Nexus Unity server.
        /// </summary>
        /// <remarks>
        /// When the requested method is registered in the asynchronous methods table, execution awaits the task
        /// asynchronously without blocking the calling worker thread. Synchronous methods fall back to
        /// the standard synchronous request processor.
        /// </remarks>
        public static System.Threading.Tasks.Task<string> ProcessJsonRpcAsync(string json) =>
            ProcessJsonRpcAsync(json, MainThreadWaitMs);

        /// <summary>The same, for a caller that waits <paramref name="waitMs"/> milliseconds for the main thread.</summary>
        internal static async System.Threading.Tasks.Task<string> ProcessJsonRpcAsync(string json, int waitMs)
        {
            try
            {
                JObject request = NexusJson.Parse(json);
                JToken id = request["id"];
                string method = request["method"]?.ToString();
                if (method == null) return CreateErrorResponse(id, -32600, "Method missing");

                if (_published.Async.TryGetValue(method, out var asyncFunc))
                {
                    try
                    {
                        JToken result = await asyncFunc(request["params"]).ConfigureAwait(false);
                        return CreateJsonResponse(id, result);
                    }
                    catch (Exception e)
                    {
                        return CreateExceptionResponse(id, e);
                    }
                }

                return ProcessJsonRequest(request, waitMs);
            }
            catch (Exception e)
            {
                return CreateErrorResponse(null, -32700, $"Parse error: {e.Message}");
            }
        }

        private static string ProcessJsonRequest(JObject request, int waitMs)
        {
            JToken id = request["id"];
            string method = request["method"]?.ToString();
            if (method == null) return CreateErrorResponse(id, -32600, "Method missing");

            if (_published.Async.TryGetValue(method, out var asyncFunc))
            {
                if (_isMainThread)
                {
                    return CreateErrorResponse(id, -32000,
                        "Asynchronous capture methods cannot complete synchronously on the Unity main thread. Use ProcessJsonRpcAsync.");
                }

                try
                {
                    JToken syncResult = asyncFunc(request["params"]).GetAwaiter().GetResult();
                    return CreateJsonResponse(id, syncResult);
                }
                catch (Exception e)
                {
                    return CreateExceptionResponse(id, e);
                }
            }
            
            // Fast-path health checks run on the listener/current thread.
            // Handlers here must only read cached or thread-safe process state.
            if (method == "get_server_status" || method == "attach_existing_session" || method == "wait_for_asset_import_idle" || method == "wait_for_editor_idle") {
                try {
                    JToken result = ExecuteMethod(method, request["params"], false);
                    return CreateJsonResponse(id, result);
                } catch(Exception e) { return CreateExceptionResponse(id, e); }
            }

            return ExecuteOnMainThread(method, request["params"], id, waitMs);
        }

        private static string ExecuteOnMainThread(string method, JToken requestParams, JToken id, int waitMs)
        {
            int currentThreadId = Thread.CurrentThread.ManagedThreadId;
            // Deadlock prevention: If we're already on the main thread, execute immediately.
            // This happens when calling ProcessJsonRpc from an Editor window or menu item.
            if (currentThreadId == _mainThreadId)
            {
                try
                {
                    JToken syncResult = ExecuteMethod(method, requestParams);
                    return CreateJsonResponse(id, syncResult);
                }
                catch (ArgumentException e)
                {
                    return CreateErrorResponse(id, -32602, e.Message);
                }
                catch (Exception e)
                {
                    return CreateExceptionResponse(id, e);
                }
            }

            var call = new PendingCall(() => ExecuteMethod(method, requestParams), waitMs);
            MCPServer.Enqueue(call.Run);
            if (!call.Wait()) return CreateTimeoutResponse(id, method, call);
            if (call.Failure != null) return CreateExceptionResponse(id, call.Failure);
            return CreateJsonResponse(id, call.Result);
        }

        private static string CreateTimeoutResponse(JToken id, string method, PendingCall call)
        {
            if (call.WasStarted)
            {
                return CreateFailureResponse(id,
                    $"'{method}' has been running for {call.RunningSeconds} s and is STILL RUNNING. Do not send it again; it may still be applied. "
                    + "Call unity_editor_controller(action=\"get_server_status\") until mainThreadResponsive is true, then read the target back.",
                    Commands.NexusCommandCodes.Timeout, Commands.NexusCommandCodes.UnknownOutcome, false);
            }

            return CreateFailureResponse(id,
                $"Unity was busy for {call.QueuedSeconds} s and did not start '{method}'. It was NOT applied and will not run later. "
                + "Wait with unity_wait(condition=\"editor_idle\"), then send it again.",
                Commands.NexusCommandCodes.Timeout, Commands.NexusCommandCodes.NotAppliedOutcome, true);
        }

        /// <summary>
        /// The wait for a request that says in the header <see cref="MCPServer.TimeoutHeaderName"/> how many milliseconds
        /// its client will still wait. The answer leaves 2 seconds earlier. Anything but a positive number is no header.
        /// </summary>
        internal static int MainThreadWaitFor(string timeoutHeader)
        {
            bool valid = int.TryParse(timeoutHeader, NumberStyles.Integer, CultureInfo.InvariantCulture, out int clientMs);
            if (!valid || clientMs <= 0) return MainThreadWaitMs;
            return Math.Min(MainThreadWaitMs, Math.Max(1000, clientMs - 2000));
        }

        private static string CreateJsonResponse(JToken id, JToken result)
        {
            JObject response = new JObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };
            return response.ToString(Formatting.None);
        }

        /// <summary>
        /// Creates a compact JSON-RPC error response string for Nexus Unity server failures.
        /// </summary>
        /// <remarks>
        /// When a stack trace is provided, it is placed in the error data payload for editor/network diagnostics.
        /// The response is serialized without indentation because it is sent over the local JSON-RPC protocol.
        /// </remarks>
        public static string CreateErrorResponse(JToken id, int code, string message, string stackTrace = null)
        {
            JObject errorObj = new JObject { ["code"] = code, ["message"] = message };
            if (!string.IsNullOrEmpty(stackTrace))
            {
                errorObj["data"] = new JObject { ["stackTrace"] = stackTrace };
            }
            return new JObject { ["jsonrpc"] = "2.0", ["error"] = errorObj, ["id"] = id }.ToString(Formatting.None);
        }

        /// <summary>Creates an error that also says as fields what went wrong, what became of the call, and if it may be sent again.</summary>
        internal static string CreateFailureResponse(JToken id, string message, string code, string outcome, bool retryable)
        {
            var data = new JObject { ["code"] = code, ["outcome"] = outcome, ["retryable"] = retryable };
            var error = new JObject { ["code"] = -32000, ["message"] = message, ["data"] = data };
            return new JObject { ["jsonrpc"] = "2.0", ["error"] = error, ["id"] = id }.ToString(Formatting.None);
        }

        /// <summary>
        /// Unwraps common wrapper exceptions and creates a JSON-RPC error response with a highly readable stack trace.
        /// </summary>
        private static string CreateExceptionResponse(JToken id, Exception e)
        {
            Exception actualException = e;
            while (actualException is System.Reflection.TargetInvocationException || actualException is AggregateException)
            {
                if (actualException is System.Reflection.TargetInvocationException tie && tie.InnerException != null)
                {
                    actualException = tie.InnerException;
                }
                else if (actualException is AggregateException ae && ae.InnerExceptions.Count == 1)
                {
                    actualException = ae.InnerExceptions[0];
                }
                else
                {
                    break;
                }
            }

            string stackTrace = actualException.StackTrace;
            return CreateErrorResponse(id, -32000, actualException.Message, stackTrace);
        }

        private static JToken ExecuteMethod(string method, JToken p, bool logExecution = true)
        {
            if (logExecution) NexusEditorLog.Log(NexusLogCategory.Api, $"[MCP_EXECUTE] {method}");
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            Exception failure = null;
            try
            {
                MethodTables tables = _published;
                if (tables.Sync.TryGetValue(method, out var func))
                {
                    return func(p);
                }

                if (method != null && tables.Async.ContainsKey(method))
                    throw new Exception($"'{method}' is asynchronous and cannot run inside batch_execute or a synchronous dispatch. Call it directly.");

                throw new Exception($"Method not found: {method}");
            }
            catch (Exception e)
            {
                failure = e;
                throw;
            }
            finally
            {
                stopwatch.Stop();
                if (method != "reset_tool_usage_stats")
                    RecordToolUsage(method, stopwatch.Elapsed.TotalMilliseconds, failure);
            }
        }

    }
}
