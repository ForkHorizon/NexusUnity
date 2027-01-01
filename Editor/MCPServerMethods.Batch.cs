// Raw batch_execute: runs several requests in one turn of the main thread and counts the ones that failed.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using Newtonsoft.Json.Linq;
using UnityMCP.Editor.Commands;

namespace UnityMCP.Editor
{
    public static partial class MCPServerMethods
    {
        private const int MaxBatchExecuteRequests = 50;

        /// <summary>What a batch leaves of its caller's wait, so that the caller still gets the answer. Tests change it.</summary>
        internal static int BatchReserveMs = 10000;

        /// <summary>A batch with less time than this does not start. Tests change it.</summary>
        internal static int BatchMinimumMs = 5000;

        private static int _batchExecuteDepth;

        // Whole words of our own answers, in this exact spelling.
        private static readonly HashSet<string> _failedStatusWords = new HashSet<string>(StringComparer.Ordinal)
        {
            "Failed", "Error", "Timeout", "Partial", "RolledBack", "NotEntering"
        };

        private static JToken BatchExecute(JToken p)
        {
            var clock = Stopwatch.StartNew();
            if (p == null || p["requests"] == null) throw new Exception("requests array is required");
            var requests = p["requests"] as JArray;
            if (requests == null) throw new Exception("requests must be a JSON array");
            if (requests.Count > MaxBatchExecuteRequests) throw new Exception($"batch_execute supports at most {MaxBatchExecuteRequests} requests");
            if (_batchExecuteDepth > 0) throw new Exception("Recursive batch_execute is not allowed");
            string onError = ReadOnError(p["on_error"]);

            // Without on_error there is no limit, as before. With it nothing starts after the caller was told STILL RUNNING.
            int budgetMs = (PendingCall.Current?.RemainingMs ?? MainThreadWaitMs) - BatchReserveMs;
            var report = new BatchReport(requests.Count, onError == "stop");
            if (onError != null && requests.Count > 0 && budgetMs < BatchMinimumMs) return report.TooLateToStart();

            _batchExecuteDepth++;
            try
            {
                foreach (JToken request in requests)
                {
                    if (onError == "stop" && report.HasFailure) break;
                    if (onError != null && clock.ElapsedMilliseconds >= budgetMs) return report.OutOfTime(budgetMs);
                    JToken entry = RunBatchRequest(request, out bool failed);
                    report.Add(entry, failed);
                }
            }
            finally
            {
                _batchExecuteDepth--;
            }
            return report.Finished();
        }

        /// <summary>"stop", "continue", or null when the caller did not choose.</summary>
        private static string ReadOnError(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null) return null;
            string word = token.Type == JTokenType.String ? (string)token : null;
            if (word == "stop" || word == "continue") return word;
            throw new Exception("on_error must be 'stop' or 'continue'. Nothing was changed.");
        }

        /// <summary>Runs one request of a batch and returns its entry in <c>results</c>. It never throws.</summary>
        private static JToken RunBatchRequest(JToken request, out bool failed)
        {
            failed = true;
            string method = (request as JObject)?["method"]?.ToString();
            if (string.IsNullOrEmpty(method)) return BatchEntry("Error", "A request must be an object with method and params");
            if (method == "batch_execute") return BatchEntry("Error", "Recursive batch_execute is not allowed");
            try
            {
                JToken result = ExecuteMethod(method, request["params"]);
                failed = IsFailedResult(method, result);
                return result;
            }
            catch (Exception e)
            {
                return BatchEntry("Error", e.Message);
            }
        }

        /// <summary>Whether a method that did not throw says in its answer that it failed, wholly or in part.</summary>
        internal static bool IsFailedResult(string method, JToken result)
        {
            // Their top-level keys come from the user's own code or component, so they say nothing about the call.
            if (method == "invoke_method" || method == "component_values") return false;
            if (result is JObject answer)
            {
                if (answer.TryGetValue("status", out JToken status))
                    return status.Type == JTokenType.String && _failedStatusWords.Contains((string)status);
                return answer["ok"] is JValue ok && ok.Type == JTokenType.Boolean && !(bool)ok;
            }
            return method == "update_component" && result?.Type == JTokenType.String && (string)result == "No data provided";
        }

        private static JObject BatchEntry(string status, string message) => new JObject { ["status"] = status, ["message"] = message };

        /// <summary>Collects the entries of one batch and writes its answer: counts, positions, and what to do next.</summary>
        private sealed class BatchReport
        {
            private readonly int _total;
            private readonly bool _stops;
            private readonly JArray _results = new JArray();
            private readonly List<int> _failed = new List<int>();
            private readonly List<string> _madeByFailed = new List<string>();

            internal BatchReport(int total, bool stops)
            {
                _total = total;
                _stops = stops;
            }

            internal bool HasFailure => _failed.Count > 0;

            private int Skipped => _total - _results.Count;

            private string FailedList => string.Join(", ", _failed);

            internal void Add(JToken entry, bool failed)
            {
                if (failed)
                {
                    // create_hierarchy keeps its object when a value could not be written, and says its id.
                    JToken id = ((entry as JObject)?["data"] as JObject)?["instance_id"];
                    if (id != null) _madeByFailed.Add($"operation {_results.Count} (instance_id {id})");
                    _failed.Add(_results.Count);
                }
                _results.Add(entry);
            }

            internal JObject Finished()
            {
                if (!HasFailure) return Answer("Success", null);
                return Answer("Partial", Outcome(NexusCommandCodes.Partial, "partial", false, (_stops ? StoppedText() : FailuresText()) + ExistingObjectsText()));
            }

            internal JObject OutOfTime(int budgetMs)
            {
                int seconds = Math.Max(1, (int)Math.Round(budgetMs / 1000.0, MidpointRounding.AwayFromZero));
                string failures = HasFailure ? $" Failed: {FailedList}, see results." : "";
                return Answer("Partial", Outcome(NexusCommandCodes.Timeout, "partial", false,
                    $"The time for one batch ({seconds} s) was used up. Not run: {Range(_results.Count, _total - 1)}. "
                    + $"The operations before them were run and are kept.{failures} Send the operations that were not run as a new batch."
                    + ExistingObjectsText()));
            }

            internal JObject TooLateToStart() =>
                Answer("Failed", Outcome(NexusCommandCodes.Busy, NexusCommandCodes.NotAppliedOutcome, true,
                    "Unity was busy, and too little time was left for a batch. The batch was NOT applied. Send it again."));

            private string StoppedText()
            {
                int last = _total - 1, failed = _failed[0];
                string kept = failed > 0 ? $" Applied and kept: {Range(0, failed - 1)}." : "";
                string left = failed < last ? $" Not run: {Range(failed + 1, last)}." : "";
                return $"Operation {failed} failed, see its entry in results; it may have been applied in part.{kept}{left} "
                    + $"Correct operation {failed}, then send only {Range(failed, last)} again.";
            }

            private string FailuresText()
            {
                string others = _results.Count > _failed.Count ? " The others were applied and kept." : "";
                return $"{_failed.Count} of {_total} operations failed: {FailedList}, see results; a failed one may have been applied in part."
                    + $"{others} Correct the failed ones and send only them again.";
            }

            /// <summary>Without it the caller would send a create again that already made its object, and get a second one.</summary>
            private string ExistingObjectsText()
            {
                if (_madeByFailed.Count == 0) return "";
                string next = _stops && Skipped > 0 ? $", then send only {Range(_results.Count, _total - 1)}" : "";
                return $" But these objects already exist: {string.Join(", ", _madeByFailed)}. "
                    + $"Do not create them again; repair each by its instance_id{next}.";
            }

            private static string Range(int first, int last) => first == last ? $"operation {first}" : $"operations {first}-{last}";

            private static JObject Outcome(string code, string outcome, bool retryable, string message) =>
                new JObject { ["code"] = code, ["outcome"] = outcome, ["retryable"] = retryable, ["message"] = message };

            private JObject Answer(string status, JObject outcome)
            {
                var answer = new JObject
                {
                    ["status"] = status,
                    ["applied"] = _results.Count - _failed.Count,
                    ["failed"] = _failed.Count,
                    ["skipped"] = Skipped,
                    ["failed_indexes"] = new JArray(_failed)
                };
                if (outcome != null) answer.Merge(outcome);
                while (Skipped > 0) _results.Add(BatchEntry("Skipped", "Not run."));
                answer["results"] = _results;
                return answer;
            }
        }
    }
}
