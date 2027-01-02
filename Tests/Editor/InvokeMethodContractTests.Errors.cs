// Contract tests of invoke_method for a method that throws: the error names the place, the Console has the exception.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace UnityMCP.Editor.Tests
{
    public partial class InvokeMethodContractTests
    {
        private const string TraceHint = " The full trace is in the Console (read_logs).";

        /// <summary>This file as an error names it: that depends on how the package is installed (git URL, file:, embedded).</summary>
        private static string ThisFile => MCPServerMethods.ShortSourcePath(CurrentFile(), Path.GetDirectoryName(Application.dataPath));

        private static string CurrentFile([CallerFilePath] string file = "") => file;

        [Test]
        public void ThrowingMethod_LogsExceptionAndNamesTheLine()
        {
            var traces = new List<string>();
            void Keep(string text, string stackTrace, LogType type)
            {
                if (type == LogType.Exception) traces.Add(stackTrace);
            }

            LogAssert.Expect(LogType.Exception, new Regex("InvalidOperationException: here"));
            Application.logMessageReceived += Keep;
            try
            {
                string message = InvokeError(nameof(InvokeMethodFixture.ThrowsHere));
                Assert.AreEqual($"Method invocation failed: here (InvalidOperationException at {ThisFile}:{_fixture.ThrowLine}).{TraceHint}", message);
            }
            finally
            {
                Application.logMessageReceived -= Keep;
            }
            Assert.AreEqual(1, traces.Count, "the exception is in the Console once");
            StringAssert.Contains(nameof(InvokeMethodFixture.ThrowsHere), traces[0]);
        }

        [Test]
        public void ExceptionInsideLibraryCode_NamesTheCallingLine()
        {
            LogAssert.Expect(LogType.Exception, new Regex("ArgumentOutOfRangeException"));
            string message = InvokeError(nameof(InvokeMethodFixture.ThrowsInsideList));
            StringAssert.Contains($"(ArgumentOutOfRangeException at {ThisFile}:{_fixture.ThrowLine})", message);
        }

        [Test]
        public void ThrowingMethodInBatch_NamesTheLine()
        {
            LogAssert.Expect(LogType.Exception, new Regex("InvalidOperationException: here"));
            JArray results = InvokeBatch(nameof(InvokeMethodFixture.ThrowsHere), nameof(InvokeMethodFixture.ReturnsInt));
            StringAssert.Contains($"{ThisFile}:{_fixture.ThrowLine}", (string)results[0]["message"]);
            Assert.AreEqual(5, (int?)results[1]["result"]);
        }

        // An exception in the log fails this test by itself.
        [Test]
        public void ErrorBeforeTheCall_IsNotLogged()
        {
            StringAssert.DoesNotContain("read_logs", InvokeError(nameof(InvokeMethodFixture.SumVector2), new JArray("x")));
            StringAssert.DoesNotContain("read_logs", InvokeError("NoSuchMethod"));
        }

        [Test]
        public void NoSourceLine_LeavesThePlaceOut()
        {
            string message = MCPServerMethods.DescribeInvokedException(new InvalidOperationException("a\nb"), "/p/x");
            Assert.AreEqual("Method invocation failed: a\nb (InvalidOperationException)." + TraceHint, message);
        }

        [Test]
        public void LogSwitchedOff_IsNotCalledLogged()
        {
            string message;
            Debug.unityLogger.logEnabled = false;
            try
            {
                message = InvokeError(nameof(InvokeMethodFixture.ThrowsHere));
            }
            finally
            {
                Debug.unityLogger.logEnabled = true;
            }
            StringAssert.Contains($"{ThisFile}:{_fixture.ThrowLine}", message);
            StringAssert.EndsWith(").", message);
            StringAssert.DoesNotContain("read_logs", message);
        }

        [TestCase("./Assets/A.cs", "/p/x", "Assets/A.cs")]
        [TestCase("/p/x/Assets/A.cs", "/p/x", "Assets/A.cs")]
        [TestCase("/p/x2/A.cs", "/p/x", "A.cs")]
        [TestCase("/other/B.cs", "/p/x", "B.cs")]
        [TestCase(@"C:\p\Assets\A.cs", @"C:\p", "Assets/A.cs")]
        [TestCase(@"D:\other\B.cs", @"C:\p", "B.cs")]
        [TestCase("Assets/A.cs", "/p/x", "Assets/A.cs")]
        public void SourcePath_IsShort(string file, string projectRoot, string expected)
        {
            Assert.AreEqual(expected, MCPServerMethods.ShortSourcePath(file, projectRoot));
        }

        [Test]
        public void FaultedTask_NamesTheLine()
        {
            LogAssert.Expect(LogType.Exception, new Regex("InvalidOperationException: boom"));
            string message = InvokeError(nameof(InvokeMethodFixture.FailedTask));
            StringAssert.Contains($"(InvalidOperationException at {ThisFile.Replace(".Errors.cs", ".Tasks.cs")}:", message);
        }

        [Test]
        public void CancelledTaskThatWasNeverThrown_HasNoPlace()
        {
            LogAssert.Expect(LogType.Exception, new Regex("TaskCanceledException"));
            StringAssert.EndsWith(" (TaskCanceledException)." + TraceHint, InvokeError(nameof(InvokeMethodFixture.CancelledTask)));
        }

        // Unity ends the process when it reads such an exception itself, sometimes only some calls later.
        [Test]
        public void UnreadableException_GivesAnAnswerAndIsLoggedAsText(
            [Values("Message", "StackTrace")] string broken, [Values] bool asInner)
        {
            string type = asInner ? nameof(InvalidOperationException) : nameof(HostileException);
            string text = asInner ? "outer" : broken == "Message" ? "(not readable: InvalidOperationException)" : "readable";
            for (int round = 0; round < Rounds; round++)
            {
                LogAssert.Expect(LogType.Error, new Regex((asInner ? "outer[\\s\\S]*" : "^") + "UnityMCP.Editor.Tests.HostileException: "));
                string message = InvokeError(nameof(InvokeMethodFixture.ThrowsUnreadable), new JArray(broken, asInner));
                Assert.AreEqual($"Method invocation failed: {text} ({type} at {ThisFile}:{_fixture.ThrowLine}).{TraceHint}", message);
            }
            AssertResult("5", InvokeSuccess(nameof(InvokeMethodFixture.ReturnsInt)));
        }

        // Mono hands on an OverflowException without the wrapper that all other exceptions of a called method get.
        [TestCase(nameof(InvokeMethodFixture.ParsesTooBigNumber))]
        [TestCase(nameof(InvokeMethodFixture.ThrowsOverflow))]
        [TestCase(nameof(InvokeMethodFixture.CalculatesTooBigNumber))]
        public void Overflow_IsLoggedOnceAndNamesTheLine(string methodName)
        {
            var log = new KeptLog();
            string message = InvokeErrorWithLog(log, methodName);
            Assert.AreEqual(1, log.Entries.Count, message);
            Assert.IsInstanceOf<OverflowException>(log.Entries[0].Error);
            Assert.AreSame(_fixture, log.Entries[0].Context);
            string text = log.Entries[0].Error.Message;
            Assert.AreEqual($"Method invocation failed: {text} (OverflowException at {ThisFile}:{_fixture.ThrowLine}).{TraceHint}", message);
        }

        // The stack trace of such an exception goes on into the package, whose files are on this computer.
        [Test]
        public void OverflowWithoutASourceFile_DoesNotNameThePackage()
        {
            LogAssert.Expect(LogType.Exception, new Regex("OverflowException: no file"));
            Assert.AreEqual("Method invocation failed: no file (OverflowException)." + TraceHint,
                InvokeError(nameof(InvokeMethodFixture.ThrowsFromUnknownFile)));
        }

        // Reflection refuses these calls itself. An exception in the log fails this test by itself.
        [TestCase(nameof(InvokeMethodFixture.OpenGeneric), null)]
        [TestCase(nameof(InvokeMethodFixture.TakesMisread), "x")]
        public void CallThatReflectionRefuses_IsNotLogged(string methodName, string argument)
        {
            string message = InvokeError(methodName, argument == null ? null : new JArray(argument));
            StringAssert.StartsWith("Method invocation failed: ", message);
            StringAssert.DoesNotContain("read_logs", message);
            StringAssert.DoesNotContain("Exception", message);
            Assert.AreEqual(0, _fixture.Calls);
        }

        // The text of a result is read after the call, so its exception is not one of the called method.
        [TestCase("unreadable", "(not readable: InvalidOperationException)")]
        [TestCase("wrapped", "inner text")]
        [TestCase("overflow", "too big")]
        public void ExceptionOfTheResult_IsNotLogged(string kind, string expected)
        {
            Assert.AreEqual("Method invocation failed: " + expected,
                InvokeError(nameof(InvokeMethodFixture.ReturnsTextThatThrows), new JArray(kind)));
        }

        // The object in the log entry is what a click in the Console highlights.
        [TestCase(nameof(InvokeMethodFixture.Throws), null)]
        [TestCase(nameof(InvokeMethodFixture.ThrowsUnreadable), "Message")]
        public void LoggedException_PointsToTheObject(string methodName, string broken)
        {
            var log = new KeptLog();
            InvokeErrorWithLog(log, methodName, broken);
            Assert.AreEqual(1, log.Entries.Count);
            Assert.AreSame(_fixture, log.Entries[0].Context);
        }

        // A game can have its own log handler, and that can be broken.
        [TestCase(nameof(InvokeMethodFixture.ThrowsHere), null)]
        [TestCase(nameof(InvokeMethodFixture.ThrowsUnreadable), "StackTrace")]
        public void LogThatThrows_DoesNotReplaceTheError(string methodName, string broken)
        {
            var log = new KeptLog { Failure = new NotSupportedException("broken log") };
            string message = InvokeErrorWithLog(log, methodName, broken);
            Assert.AreEqual(1, log.Entries.Count);
            string text = broken == null ? "here (InvalidOperationException" : "readable (HostileException";
            StringAssert.StartsWith($"Method invocation failed: {text} at {ThisFile}:{_fixture.ThrowLine}).", message);
        }

        [Test]
        public void MethodThatDestroysItsObject_StillGivesTheError()
        {
            LogAssert.Expect(LogType.Exception, new Regex("InvalidOperationException: gone"));
            StringAssert.StartsWith("Method invocation failed: gone (InvalidOperationException at ",
                InvokeError(nameof(InvokeMethodFixture.DestroysItselfAndThrows)));
        }

        private string InvokeErrorWithLog(ILogHandler log, string methodName, string broken = null)
        {
            ILogHandler before = Debug.unityLogger.logHandler;
            Debug.unityLogger.logHandler = log;
            try
            {
                return InvokeError(methodName, broken == null ? null : new JArray(broken, false));
            }
            finally
            {
                Debug.unityLogger.logHandler = before;
            }
        }

        /// <summary>Keeps errors and exceptions instead of writing them, and can fail like a broken log of a game.</summary>
        private sealed class KeptLog : ILogHandler
        {
            public List<(Exception Error, UnityEngine.Object Context)> Entries { get; } = new List<(Exception Error, UnityEngine.Object Context)>();
            public Exception Failure { get; set; }

            public void LogFormat(LogType logType, UnityEngine.Object context, string format, params object[] args)
            {
                if (logType == LogType.Error) LogException(null, context);
            }

            public void LogException(Exception exception, UnityEngine.Object context)
            {
                Entries.Add((exception, context));
                if (Failure != null) throw Failure;
            }
        }
    }

    // A throw and its CurrentLine() stand on one line, so that no line number is written by hand.
    public partial class InvokeMethodFixture
    {
        public int ThrowLine;

        private static int CurrentLine([CallerLineNumber] int line = 0) => line;

        public void ThrowsHere()
        {
            ThrowLine = CurrentLine(); throw new InvalidOperationException("here");
        }

        public int ThrowsInsideList()
        {
            ThrowLine = CurrentLine(); return new List<int>()[3];
        }

        public void ThrowsUnreadable(string broken, bool asInner)
        {
            Exception error = new HostileException(broken);
            if (asInner) error = new InvalidOperationException("outer", error);
            ThrowLine = CurrentLine(); throw error;
        }

        public int ParsesTooBigNumber()
        {
            ThrowLine = CurrentLine(); return int.Parse("99999999999");
        }

        public void ThrowsOverflow()
        {
            ThrowLine = CurrentLine(); throw new OverflowException("direct");
        }

        public int CalculatesTooBigNumber()
        {
            int big = int.MaxValue;
            ThrowLine = CurrentLine(); return checked(big * 2);
        }

#line 1 "NoSuchFolder/NoSuchFile.cs"
        public void ThrowsFromUnknownFile() => throw new OverflowException("no file");
#line default

        public void OpenGeneric<T>() => Calls++;
        public void TakesMisread(Misread value) => Calls++;

        public TextThatThrows ReturnsTextThatThrows(string kind)
        {
            switch (kind)
            {
                case "unreadable": return new TextThatThrows(new HostileException("Message"));
                case "wrapped": return new TextThatThrows(new TargetInvocationException(new InvalidOperationException("inner text")));
                default: return new TextThatThrows(new OverflowException("too big"));
            }
        }

        public void DestroysItselfAndThrows()
        {
            DestroyImmediate(gameObject);
            throw new InvalidOperationException("gone");
        }
    }

    /// <summary>A result that JSON cannot hold, because it contains itself, and whose text throws.</summary>
    public class TextThatThrows : SelfLoop
    {
        private readonly Exception _error;

        public TextThatThrows(Exception error)
        {
            _error = error;
            self = this;
        }

        public override string ToString() => throw _error;
    }

    /// <summary>An argument whose converter gives an object of another type, so the method cannot be called with it.</summary>
    [JsonConverter(typeof(WrongTypeConverter))]
    public class Misread
    {
    }

    public class WrongTypeConverter : JsonConverter
    {
        public override bool CanConvert(Type type) => type == typeof(Misread);
        public override object ReadJson(JsonReader reader, Type type, object existingValue, JsonSerializer serializer) => "a text";
        public override void WriteJson(JsonWriter writer, object value, JsonSerializer serializer) => writer.WriteNull();
    }
}
