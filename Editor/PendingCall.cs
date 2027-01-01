// One call that waits for Unity's main thread: it runs at most once, and never after its caller has given up.
using System;
using System.Diagnostics;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace UnityMCP.Editor
{
    internal sealed class PendingCall
    {
        private const int Queued = 0;
        private const int Running = 1;
        private const int Done = 2;
        private const int Abandoned = 3;

        private readonly Func<JToken> _work;
        private readonly int _waitMs;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        // Never disposed: Run may set it after the caller has left, and it holds no system handle.
        private readonly ManualResetEventSlim _finished = new ManualResetEventSlim(false);
        private long _startedMs;
        private int _state = Queued;

        internal PendingCall(Func<JToken> work, int waitMs)
        {
            _work = work;
            _waitMs = waitMs;
        }

        /// <summary>The call that runs on the main thread right now; null when none does. Read it on the main thread.</summary>
        internal static PendingCall Current { get; private set; }

        /// <summary>What is left of the caller's wait, never below 0.</summary>
        internal int RemainingMs => (int)Math.Max(0, _waitMs - _clock.ElapsedMilliseconds);

        internal JToken Result { get; private set; }

        internal Exception Failure { get; private set; }

        /// <summary>Has a meaning only after <see cref="Wait"/> returned false.</summary>
        internal bool WasStarted => Volatile.Read(ref _state) != Abandoned;

        internal int QueuedSeconds => WholeSeconds(_clock.ElapsedMilliseconds);

        internal int RunningSeconds => WholeSeconds(_clock.ElapsedMilliseconds - _startedMs);

        /// <summary>Runs the work on the main thread, unless it already ran or its caller has given up.</summary>
        internal void Run()
        {
            // Written before the state, so a caller that sees Running also sees the start time.
            _startedMs = _clock.ElapsedMilliseconds;
            if (Interlocked.CompareExchange(ref _state, Running, Queued) != Queued) return;
            PendingCall outer = Current;
            Current = this;
            try { Result = _work(); }
            catch (Exception e) { Failure = e; }
            finally
            {
                Current = outer;
                Volatile.Write(ref _state, Done);
                _finished.Set();
            }
        }

        /// <summary>Waits on the calling thread. True: Result or Failure is there. False: the caller must give up.</summary>
        internal bool Wait()
        {
            if (_finished.Wait(RemainingMs)) return true;
            // One step decides: either the call is abandoned here, or Run has already taken it.
            return Interlocked.CompareExchange(ref _state, Abandoned, Queued) == Done;
        }

        private static int WholeSeconds(long milliseconds) =>
            Math.Max(1, (int)Math.Round(milliseconds / 1000.0, MidpointRounding.AwayFromZero));
    }
}
