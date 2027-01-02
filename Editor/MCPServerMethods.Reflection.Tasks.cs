// How invoke_method answers when the called method returns a task: it never waits for it.
using System;
using System.Reflection;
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
            if (!task.IsCompleted)
            {
                // .NET keeps silent about a task that fails later, so write its exception to the Console.
                task.ContinueWith(t => Debug.LogException(t.Exception.InnerException), CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                return new JObject { ["status"] = "Success", ["task"] = "running", ["hint"] = RunningTaskHint };
            }
            if (task.IsFaulted) throw new TargetInvocationException(task.Exception.InnerException);
            if (task.IsCanceled) throw new TargetInvocationException(new TaskCanceledException(task));

            Type type = task.GetType();
            while (type != null && !(type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Task<>))) type = type.BaseType;
            // An async method without a value is a Task<VoidTaskResult> at run time; that type is internal to .NET.
            if (type == null || type.GetGenericArguments()[0].Name == "VoidTaskResult") return new JObject { ["status"] = "Success" };
            return FormatResult(method, type.GetProperty("Result").GetValue(task));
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

            public override void WriteJson(JsonWriter writer, object value, JsonSerializer serializer) => writer.WriteValue("Task (not read)");

            public override object ReadJson(JsonReader reader, Type type, object existingValue, JsonSerializer serializer) => throw new NotSupportedException();
        }
    }
}
