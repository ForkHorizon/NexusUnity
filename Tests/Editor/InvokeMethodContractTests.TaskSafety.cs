// Contract tests of invoke_method for tasks that would take the whole Editor down: cycles, deep chains, hostile exceptions.
using System;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace UnityMCP.Editor.Tests
{
    /// <summary>A wrong implementation ends the Unity process here, so the run has no results instead of a red test.</summary>
    public partial class InvokeMethodContractTests
    {
        private const int WaitMs = 30000;
        private const int Rounds = 20;

        [TestCase(nameof(InvokeMethodFixture.TaskOfItself))]
        [TestCase(nameof(InvokeMethodFixture.TaskPair))]
        public void TaskThatLeadsBackToItself_IsNotRead(string methodName)
        {
            AssertResult("\"Task (not read)\"", InvokeSuccess(methodName));
        }

        [Test]
        public void AsyncMethodThatReturnsItsOwnTask_IsNotRead()
        {
            AssertRunning(InvokeSuccess(nameof(InvokeMethodFixture.LoadsItself)));
            _fixture.Gate.TrySetResult(1);
            Assert.IsTrue(_fixture.LoadsItself().Wait(WaitMs), "the method did not finish");
            AssertResult("\"Task (not read)\"", InvokeSuccess(nameof(InvokeMethodFixture.LoadsItself)));
        }

        [TestCase(10000, "7")]
        [TestCase(10001, "\"Task (not read)\"")]
        [TestCase(30000, "\"Task (not read)\"")]
        public void TaskChain_IsReadUpToTheLimit(int length, string expected)
        {
            AssertResult(expected, InvokeSuccess(nameof(InvokeMethodFixture.TaskChain), new JArray(length)));
        }

        [Test]
        public void ChainThatEndsInARunningTask_IsRunning()
        {
            JObject answer = InvokeWithGate(nameof(InvokeMethodFixture.FinishedTaskOfARunningTask));
            AssertRunning(answer);
            AssertNoResult(answer);
        }

        [Test]
        public void OwnTypeNamedVoidTaskResult_KeepsItsValue()
        {
            AssertNumber(42, InvokeSuccess(nameof(InvokeMethodFixture.FinishedOwnVoidTaskResult)), "data");
        }

        // Unity ends the process when it reads such an exception itself, sometimes only some calls later.
        [Test]
        public void LateFailureWithAnUnreadableException_IsLoggedAsText(
            [Values("Message", "StackTrace")] string broken, [Values] bool asInner, [Values] bool onMainThread)
        {
            for (int round = 0; round < Rounds; round++)
            {
                Exception failure = new HostileException(broken);
                if (asInner) failure = new InvalidOperationException("outer", failure);
                LogAssert.Expect(LogType.Error, new Regex((asInner ? "outer[\\s\\S]*" : "^") + "UnityMCP.Editor.Tests.HostileException: "));
                FailLate(failure, onMainThread);
            }
            AssertResult("5", InvokeSuccess(nameof(InvokeMethodFixture.ReturnsInt)));
        }

        [Test]
        public void LateFailureWhoseTextThrows_IsLoggedAsAnException([Values] bool onMainThread)
        {
            for (int round = 0; round < Rounds; round++)
            {
                LogAssert.Expect(LogType.Exception, new Regex("HostileException: readable"));
                FailLate(new HostileException("ToString"), onMainThread);
            }
            AssertResult("5", InvokeSuccess(nameof(InvokeMethodFixture.ReturnsInt)));
        }

        /// <summary>Lets a task fail after its call was answered. The log is written before this returns.</summary>
        private void FailLate(Exception failure, bool onMainThread)
        {
            AssertRunning(InvokeSuccess(nameof(InvokeMethodFixture.NewLateTask)));
            TaskCompletionSource<int> late = _fixture.Late;
            if (onMainThread)
            {
                late.SetException(failure);
                return;
            }
            var thread = new Thread(() => late.SetException(failure));
            thread.Start();
            Assert.IsTrue(thread.Join(WaitMs), "the other thread did not finish");
        }
    }

    public partial class InvokeMethodFixture
    {
        private Task<object> _self;

        public TaskCompletionSource<int> Late { get; private set; }

        public Task<int> NewLateTask()
        {
            Late = new TaskCompletionSource<int>();
            return Late.Task;
        }

        public Task<object> TaskOfItself()
        {
            var source = new TaskCompletionSource<object>();
            source.SetResult(source.Task);
            return source.Task;
        }

        public Task<object> TaskPair()
        {
            var first = new TaskCompletionSource<object>();
            first.SetResult(Task.FromResult<object>(first.Task));
            return first.Task;
        }

        public Task<object> LoadsItself() => _self ??= LoadSelf();

        private async Task<object> LoadSelf()
        {
            await Gate.Task.ConfigureAwait(false);
            return _self;
        }

        public Task<object> TaskChain(int length)
        {
            Task<object> task = Task.FromResult<object>(7);
            for (int i = 1; i < length; i++) task = Task.FromResult<object>(task);
            return task;
        }

        public Task<Task<int>> FinishedTaskOfARunningTask() => Task.FromResult(Gate.Task);

        public Task<VoidTaskResult> FinishedOwnVoidTaskResult() => Task.FromResult(new VoidTaskResult { data = 42 });
    }

    /// <summary>An exception of a game whose own code throws when one of its texts is read.</summary>
    public class HostileException : Exception
    {
        private readonly string _broken;

        public HostileException(string broken) => _broken = broken;

        public override string Message => Read("Message", "readable");
        public override string StackTrace => Read("StackTrace", base.StackTrace);
        public override string ToString() => Read("ToString", "readable text");

        private string Read(string name, string value) => name == _broken ? throw new InvalidOperationException(name) : value;
    }

    /// <summary>Has the short name of the .NET type that stands for "no value", but holds one.</summary>
    public struct VoidTaskResult
    {
        public int data;
    }
}
