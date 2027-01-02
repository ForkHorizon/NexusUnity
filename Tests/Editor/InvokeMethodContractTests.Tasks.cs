// Contract tests of invoke_method for methods that return a task: the call never waits for it.
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace UnityMCP.Editor.Tests
{
    /// <summary>
    /// A wrong implementation waits for the task on the main thread. So no test can hang, every unfinished task here
    /// hangs on the gate of the fixture, and a timer on another thread opens that gate after a few seconds.
    /// </summary>
    public partial class InvokeMethodContractTests
    {
        private const int GateTimeoutMs = 5000;

        private Timer StartGateTimer()
        {
            TaskCompletionSource<int> gate = _fixture.Gate;
            return new Timer(_ => gate.TrySetResult(1), null, GateTimeoutMs, Timeout.Infinite);
        }

        private JObject InvokeWithGate(string methodName)
        {
            Timer timer = StartGateTimer();
            try
            {
                JObject answer = InvokeSuccess(methodName);
                Assert.IsFalse(_fixture.Gate.Task.IsCompleted, "the call waited for the task");
                return answer;
            }
            finally
            {
                _fixture.Gate.TrySetResult(1);
                timer.Dispose();
            }
        }

        [Test]
        public void TaskResult_DoesNotBlock()
        {
            JObject answer = InvokeWithGate(nameof(InvokeMethodFixture.RunningTask));
            AssertRunning(answer);
            Assert.IsFalse(string.IsNullOrEmpty((string)answer["hint"]), answer.ToString(Formatting.None));
            AssertNoResult(answer);
            Assert.IsFalse(answer.ContainsKey("Result"), answer.ToString(Formatting.None));
        }

        [TestCase(nameof(InvokeMethodFixture.RunningPlainTask))]
        [TestCase(nameof(InvokeMethodFixture.RunningValueTask))]
        [TestCase(nameof(InvokeMethodFixture.RunningTaskAsObject))]
        public void OtherTaskKinds_DoNotBlock(string methodName)
        {
            AssertRunning(InvokeWithGate(methodName));
        }

        [Test]
        public void TaskInsideAResult_IsNotRead()
        {
            JObject answer = InvokeWithGate(nameof(InvokeMethodFixture.ReturnsHolder));
            AssertNumber(1, answer, "number");
            foreach (string path in new[] { "job", "jobs[0]", "any", "value", "maybe" })
                Assert.AreEqual("Task (not read)", (string)answer.SelectToken(path), path);
            Assert.AreEqual(JTokenType.Null, answer["none"]?.Type, answer.ToString(Formatting.None));
        }

        [TestCase(nameof(InvokeMethodFixture.FinishedTask))]
        [TestCase(nameof(InvokeMethodFixture.FinishedValueTask))]
        [TestCase(nameof(InvokeMethodFixture.FinishedNestedTask))]
        public void FinishedTask_ReturnsItsValue(string methodName)
        {
            JObject answer = InvokeSuccess(methodName);
            AssertResult("7", answer);
            Assert.IsFalse(answer.ContainsKey("Result"), answer.ToString(Formatting.None));
            AssertNotRunning(answer);
        }

        [Test]
        public void FinishedVectorTask_ReturnsFieldsAtTopLevel()
        {
            JObject answer = InvokeSuccess(nameof(InvokeMethodFixture.FinishedVectorTask));
            AssertNumber(1, answer, "x");
            AssertNumber(2, answer, "y");
            AssertNumber(3, answer, "z");
        }

        [Test]
        public void FinishedNullTask_ReturnsNull()
        {
            AssertNullResult(InvokeSuccess(nameof(InvokeMethodFixture.FinishedNullTask)));
        }

        [TestCase(nameof(InvokeMethodFixture.FinishedPlainTask))]
        [TestCase(nameof(InvokeMethodFixture.FinishedAsyncTask))]
        [TestCase(nameof(InvokeMethodFixture.FinishedPlainValueTask))]
        public void FinishedTaskWithoutValue_ReturnsStatusOnly(string methodName)
        {
            JObject answer = InvokeSuccess(methodName);
            AssertNoResult(answer);
            Assert.IsFalse(answer.ContainsKey("IsCompleted"), answer.ToString(Formatting.None));
            AssertNotRunning(answer);
        }

        [TestCase(nameof(InvokeMethodFixture.FailedTask))]
        [TestCase(nameof(InvokeMethodFixture.FailedValueTask))]
        public void FaultedTask_ReturnsTheError(string methodName)
        {
            LogAssert.ignoreFailingMessages = true; // The exception may also be in the Console.
            StringAssert.StartsWith("Method invocation failed: boom", InvokeError(methodName));
        }

        [TestCase(nameof(InvokeMethodFixture.CancelledTask))]
        [TestCase(nameof(InvokeMethodFixture.CancelsItself))]
        public void CancelledTask_ReturnsTheError(string methodName)
        {
            LogAssert.ignoreFailingMessages = true; // The exception may also be in the Console.
            StringAssert.StartsWith("Method invocation failed: ", InvokeError(methodName));
        }

        [Test]
        public void FailedTaskGroup_ReturnsTheFirstError()
        {
            LogAssert.ignoreFailingMessages = true; // The exception may also be in the Console.
            StringAssert.StartsWith("Method invocation failed: first",
                InvokeError(nameof(InvokeMethodFixture.FailedTaskGroup)));
        }

        [Test]
        public void NullInsteadOfATask_ReturnsNull()
        {
            AssertNullResult(InvokeSuccess(nameof(InvokeMethodFixture.NoTask)));
        }

        [Test]
        public void AsyncVoid_ReturnsStatusOnly()
        {
            JObject answer = InvokeWithGate(nameof(InvokeMethodFixture.RunsAsVoid));
            AssertNoResult(answer);
            AssertNotRunning(answer);
        }

        [Test]
        public void UnreadableObject_ReturnsItsText()
        {
            JObject answer = InvokeSuccess(nameof(InvokeMethodFixture.ReturnsLoop));
            StringAssert.Contains(nameof(SelfLoop), (string)answer["result"]);
        }

        [Test]
        public void TasksInABatch_AnswerLikeSingleCalls()
        {
            LogAssert.ignoreFailingMessages = true; // The exception may also be in the Console.
            Timer timer = StartGateTimer();
            try
            {
                JArray results = InvokeBatch(nameof(InvokeMethodFixture.RunningTask),
                    nameof(InvokeMethodFixture.FailedTask), nameof(InvokeMethodFixture.FinishedTask));
                string text = results.ToString(Formatting.None);
                Assert.AreEqual("running", (string)results[0]["task"], text);
                Assert.AreEqual("Error", (string)results[1]["status"], text);
                StringAssert.StartsWith("Method invocation failed: boom", (string)results[1]["message"]);
                Assert.AreEqual(7, (int?)results[2]["result"], text);
            }
            finally
            {
                _fixture.Gate.TrySetResult(1);
                timer.Dispose();
            }
        }

        [Test]
        public void FailureAfterTheAnswer_ReachesTheConsole()
        {
            using (StartGateTimer())
            {
                AssertRunning(InvokeSuccess(nameof(InvokeMethodFixture.GateTask)));
                LogAssert.Expect(LogType.Exception, new Regex("InvalidOperationException: late"));
                Assert.IsTrue(_fixture.Gate.TrySetException(new InvalidOperationException("late")));
            }
        }

        [Test]
        public void CancelAfterTheAnswer_WritesNothing()
        {
            using (StartGateTimer())
            {
                AssertRunning(InvokeSuccess(nameof(InvokeMethodFixture.GateTask)));
                Assert.IsTrue(_fixture.Gate.TrySetCanceled());
            }
        }

        private JArray InvokeBatch(params string[] methodNames)
        {
            var requests = new JArray();
            foreach (string methodName in methodNames)
            {
                var parameters = new JObject
                {
                    ["instance_id"] = _target.GetRawId(), ["component_name"] = FixtureName, ["method_name"] = methodName
                };
                requests.Add(new JObject { ["method"] = "invoke_method", ["params"] = parameters });
            }
            var batch = new JObject
            {
                ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "batch_execute", ["params"] = new JObject { ["requests"] = requests }
            };
            JObject response = JObject.Parse(MCPServerMethods.ProcessJsonRpc(batch.ToString(Formatting.None)));
            Assert.IsNull(response["error"], response.ToString(Formatting.None));
            return (JArray)response["result"]["results"];
        }

        private static void AssertRunning(JObject answer)
        {
            Assert.AreEqual("running", (string)answer["task"], answer.ToString(Formatting.None));
        }

        private static void AssertNotRunning(JObject answer)
        {
            Assert.IsFalse(answer.ContainsKey("task"), answer.ToString(Formatting.None));
        }

        private static void AssertNullResult(JObject answer)
        {
            Assert.IsTrue(answer.ContainsKey("result"), answer.ToString(Formatting.None));
            Assert.AreEqual(JTokenType.Null, answer["result"].Type);
        }
    }

    // Every await here has ConfigureAwait(false): a method that needs the main thread to go on would freeze the test run.
    public partial class InvokeMethodFixture
    {
        public TaskCompletionSource<int> Gate { get; } = new TaskCompletionSource<int>();

        public async Task<int> RunningTask()
        {
            await Gate.Task.ConfigureAwait(false);
            return 7;
        }

        public async Task RunningPlainTask() => await Gate.Task.ConfigureAwait(false);

        public async ValueTask<int> RunningValueTask()
        {
            await Gate.Task.ConfigureAwait(false);
            return 7;
        }

        public object RunningTaskAsObject() => Gate.Task;
        public Task<int> GateTask() => Gate.Task;
        public async void RunsAsVoid() => await Gate.Task.ConfigureAwait(false);

        public Task<int> FinishedTask() => Task.FromResult(7);
        public ValueTask<int> FinishedValueTask() => new ValueTask<int>(7);
        public Task<Vector3> FinishedVectorTask() => Task.FromResult(new Vector3(1, 2, 3));
        public Task<string> FinishedNullTask() => Task.FromResult<string>(null);
        public Task<Task<int>> FinishedNestedTask() => Task.FromResult(Task.FromResult(7));

        public Task FinishedPlainTask() => Task.CompletedTask;
        public async Task FinishedAsyncTask() => await Task.CompletedTask.ConfigureAwait(false);
        public ValueTask FinishedPlainValueTask() => default;

        public async Task<int> FailedTask()
        {
            await Task.CompletedTask.ConfigureAwait(false);
            throw new InvalidOperationException("boom");
        }

        public async ValueTask<int> FailedValueTask()
        {
            await Task.CompletedTask.ConfigureAwait(false);
            throw new InvalidOperationException("boom");
        }

        public async Task<int> CancelsItself()
        {
            await Task.CompletedTask.ConfigureAwait(false);
            throw new OperationCanceledException("own text");
        }

        public Task CancelledTask() => Task.FromCanceled(new CancellationToken(true));
        public Task<int> NoTask() => null;

        public Task FailedTaskGroup() =>
            Task.WhenAll(Task.FromException(new Exception("first")), Task.FromException(new Exception("second")));

        public TaskHolder ReturnsHolder() => new TaskHolder
        {
            job = Gate.Task,
            jobs = new List<Task<int>> { Gate.Task },
            any = Gate.Task,
            value = new ValueTask<int>(Gate.Task),
            maybe = new ValueTask<int>(Gate.Task)
        };

        public SelfLoop ReturnsLoop()
        {
            var loop = new SelfLoop();
            loop.self = loop;
            return loop;
        }
    }

    public class TaskHolder
    {
        public int number = 1;
        public Task<int> job;
        public List<Task<int>> jobs;
        public object any;
        public ValueTask<int> value;
        public ValueTask<int>? maybe;
        public ValueTask<int>? none;
    }

    public class SelfLoop
    {
        public SelfLoop self;
    }
}
