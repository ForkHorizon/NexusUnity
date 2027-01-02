// How invoke_method answers when the called method returns a task: it never waits for it.
using System;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace UnityMCP.Editor
{
    public static partial class MCPServerMethods
    {
        private const string RunningTaskHint = "The method has not finished. It continues in Unity, and its return value is not sent. Read its effect with another call.";
        private const string UnreadTaskText = "Task (not read)";
        private const int MaxNestedTasks = 10000;

        /// <summary>
        /// The task behind a returned <see cref="Task"/> or <see cref="ValueTask"/>, or null for everything else.
        /// Call it once per result: a ValueTask must not be used twice.
        /// </summary>
        private static Task AsTask(object result)
        {
            if (result is Task task) return task;
            if (result is ValueTask valueTask) return valueTask.AsTask();
            if (result == null || !IsGenericValueTask(result.GetType())) return null;
            return (Task)result.GetType().GetMethod("AsTask", Type.EmptyTypes).Invoke(result, null);
        }

        private static bool IsGenericValueTask(Type type) => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ValueTask<>);

        /// <summary>
        /// Answers with the state of the task right now. Waiting here would freeze the Editor for good, because the
        /// rest of an async method needs the main thread too. A failed task throws like a method that throws itself.
        /// </summary>
        private static JToken FormatTask(MethodInfo method, Task task)
        {
            // A loop with a limit: a task can lead back to itself, and recursion would overflow the stack and end the Editor.
            for (int i = 0; i < MaxNestedTasks; i++)
            {
                if (!task.IsCompleted) return AnswerRunning(task);
                if (task.IsFaulted) throw new CalledMethodException(task.Exception.InnerException);
                if (task.IsCanceled) throw new CalledMethodException(new TaskCanceledException(task));
                if (!TryGetValue(task, out object value)) return new JObject { ["status"] = "Success" };

                Task inner = AsTask(value);
                if (inner == null) return FormatResult(method, value);
                task = inner;
            }
            return new JObject { ["status"] = "Success", ["result"] = UnreadTaskText };
        }

        private static JToken AnswerRunning(Task task)
        {
            // .NET keeps silent about a task that fails later, so write its exception to the Console.
            task.ContinueWith(t => LogUserException(t.Exception.InnerException), CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return new JObject { ["status"] = "Success", ["task"] = "running", ["hint"] = RunningTaskHint };
        }

        /// <summary>The value of a task that has finished, or false if its kind has none.</summary>
        private static bool TryGetValue(Task finished, out object value)
        {
            value = null;
            Type type = finished.GetType();
            while (type != null && !(type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Task<>))) type = type.BaseType;
            // An async method without a value is a Task<VoidTaskResult> at run time; that type is internal to .NET.
            if (type == null || type.GetGenericArguments()[0].FullName == "System.Threading.Tasks.VoidTaskResult") return false;
            value = type.GetProperty("Result").GetValue(finished);
            return true;
        }

        /// <summary>
        /// Debug.LogException for an exception of the user's code, from any thread. Unity reads Message and StackTrace
        /// of the exception and its inner ones, and the whole Editor crashes if one of them throws. Then only text is logged.
        /// A click on the Console entry highlights <paramref name="context"/>. Never throws, also if the game's log does.
        /// </summary>
        internal static void LogUserException(Exception exception, UnityEngine.Object context = null)
        {
            var text = new StringBuilder();
            bool readable = true;
            for (Exception e = exception; e != null; e = e.InnerException)
            {
                readable &= TryRead(() => e.Message, out string message);
                readable &= TryRead(() => e.StackTrace, out string stackTrace);
                if (e != exception) text.Append("Inner exception: ");
                text.Append(e.GetType().FullName).Append(": ").AppendLine(message).AppendLine(stackTrace);
            }
            try
            {
                if (readable) Debug.LogException(exception, context);
                else Debug.LogError(text.ToString(), context);
            }
            catch (Exception)
            {
                // The game's own log handler failed. The answer of the call matters more, and another log would fail too.
            }
        }

        private static bool TryRead(Func<string> read, out string value)
        {
            try
            {
                value = read();
                return true;
            }
            catch (Exception ex)
            {
                value = $"(not readable: {ex.GetType().Name})";
                return false;
            }
        }

        /// <summary>The default serializer, except that it never reads a task inside the object.</summary>
        private static JsonSerializer CreateResultSerializer()
        {
            var serializer = JsonSerializer.CreateDefault();
            // First in the list: a game can bring converters of its own, and the first one that fits is used.
            serializer.Converters.Insert(0, new UnreadTaskConverter());
            return serializer;
        }

        /// <summary>Writes a text for a task: its property Result would wait until the task has finished.</summary>
        private sealed class UnreadTaskConverter : JsonConverter
        {
            public override bool CanRead => false;

            public override bool CanConvert(Type type)
            {
                // For a nullable struct field Newtonsoft asks with the declared type.
                type = Nullable.GetUnderlyingType(type) ?? type;
                return typeof(Task).IsAssignableFrom(type) || type == typeof(ValueTask) || IsGenericValueTask(type);
            }

            public override void WriteJson(JsonWriter writer, object value, JsonSerializer serializer) => writer.WriteValue(UnreadTaskText);

            public override object ReadJson(JsonReader reader, Type type, object existingValue, JsonSerializer serializer) => throw new NotSupportedException();
        }
    }
}
