// How invoke_method finds and describes an exception that the called method threw: type, file and line.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace UnityMCP.Editor
{
    public static partial class MCPServerMethods
    {
        /// <summary>Carries an exception of the called method, or of the task that it returned, to the answer.</summary>
        private sealed class CalledMethodException : Exception
        {
            public CalledMethodException(Exception error) : base(null, error) { }
        }

        /// <summary>
        /// Calls the method. What the method throws comes out in a <see cref="CalledMethodException"/>; an error of
        /// reflection itself, for example an argument of the wrong type, comes out as it is.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)] // CalledFrames looks for this method in the stack trace.
        private static object CallMethod(MethodInfo method, object target, object[] arguments)
        {
            try
            {
                return method.Invoke(target, arguments);
            }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            {
                throw new CalledMethodException(ex.InnerException);
            }
            catch (Exception ex)
            {
                // Mono does not wrap every type: an OverflowException of the method arrives here.
                if (WasMethodEntered(ex)) throw new CalledMethodException(ex);
                throw;
            }
        }

        /// <summary>
        /// Reflection refuses a call with nothing but code of the .NET core library on the stack. Any other frame,
        /// also one without a known method (code made at run time), belongs to the called method.
        /// </summary>
        private static bool WasMethodEntered(Exception error) =>
            CalledFrames(error).Any(frame => frame.GetMethod()?.DeclaringType?.Assembly != typeof(object).Assembly);

        /// <summary>The stack trace from the top down to <see cref="CallMethod"/>, without the code of this package below it.</summary>
        private static IEnumerable<StackFrame> CalledFrames(Exception error)
        {
            StackFrame[] frames = new StackTrace(error, true).GetFrames() ?? Array.Empty<StackFrame>();
            return frames.TakeWhile(frame => !IsCallMethod(frame.GetMethod()));
        }

        private static bool IsCallMethod(MethodBase method) =>
            method?.DeclaringType == typeof(MCPServerMethods) && method.Name == nameof(CallMethod);

        /// <summary>
        /// The error text for an exception of the user's code, which must be in the Console already.
        /// Its own code can throw when its message is read, so every read is guarded.
        /// </summary>
        internal static string DescribeInvokedException(Exception error, string projectRoot)
        {
            TryRead(() => error.Message, out string message);
            string place = TryRead(() => FindPlace(error, projectRoot), out string found) ? found : "";
            string trace = UnityEngine.Debug.unityLogger.logEnabled ? " The full trace is in the Console (read_logs)." : "";
            return $"Method invocation failed: {message} ({error.GetType().Name}{place}).{trace}";
        }

        /// <summary>
        /// The first frame from the top whose source file is on this computer, or "". Code of .NET has no file name,
        /// and code of Unity can have one from the computer where Unity was built.
        /// </summary>
        private static string FindPlace(Exception error, string projectRoot)
        {
            foreach (StackFrame frame in CalledFrames(error))
            {
                string file = frame.GetFileName();
                int line = frame.GetFileLineNumber();
                if (string.IsNullOrEmpty(file) || line <= 0 || !File.Exists(Path.Combine(projectRoot, file))) continue;
                return FormattableString.Invariant($" at {ShortSourcePath(file, projectRoot)}:{line}");
            }
            return "";
        }

        /// <summary>
        /// A file of the project relative to the project folder, any other file by its name only.
        /// The methods of <see cref="Path"/> do not know Windows paths on a Mac, so they are not used here.
        /// </summary>
        internal static string ShortSourcePath(string file, string projectRoot)
        {
            file = file.Replace('\\', '/');
            string root = projectRoot.Replace('\\', '/') + "/";
            if (file.StartsWith("./", StringComparison.Ordinal)) return file.Substring(2);
            if (file.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return file.Substring(root.Length);
            bool isAbsolute = file.StartsWith("/", StringComparison.Ordinal) || (file.Length > 1 && file[1] == ':');
            return isAbsolute ? file.Substring(file.LastIndexOf('/') + 1) : file;
        }
    }
}
