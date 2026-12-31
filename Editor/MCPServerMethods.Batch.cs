// Raw batch_execute: runs several requests, one after the other, in one turn of the main thread.
using System;
using Newtonsoft.Json.Linq;

namespace UnityMCP.Editor
{
    public static partial class MCPServerMethods
    {
        private const int MaxBatchExecuteRequests = 50;
        private static int _batchExecuteDepth;

        private static JToken BatchExecute(JToken p)
        {
            if (p == null || p["requests"] == null) throw new Exception("requests array is required");
            var requests = p["requests"] as JArray;
            if (requests == null) throw new Exception("requests must be a JSON array");
            if (requests.Count > MaxBatchExecuteRequests) throw new Exception($"batch_execute supports at most {MaxBatchExecuteRequests} requests");
            if (_batchExecuteDepth > 0) throw new Exception("Recursive batch_execute is not allowed");

            var results = new JArray();
            _batchExecuteDepth++;
            try
            {
                foreach (var req in requests)
                {
                    string method = req["method"]?.ToString();
                    if (method == "batch_execute")
                    {
                        results.Add(new JObject { ["status"] = "Error", ["message"] = "Recursive batch_execute is not allowed" });
                        continue;
                    }

                    JToken par = req["params"];
                    try { results.Add(ExecuteMethod(method, par)); }
                    catch (Exception e) { results.Add(new JObject { ["status"] = "Error", ["message"] = e.Message }); }
                }
            }
            finally
            {
                _batchExecuteDepth--;
            }
            return new JObject { ["results"] = results };
        }
    }
}
