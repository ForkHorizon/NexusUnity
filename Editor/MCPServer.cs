using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.WebSockets;
using System.Net.NetworkInformation;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Newtonsoft.Json.Linq;

namespace UnityMCP.Editor
{
    /// <summary>
    /// Describes the current lifecycle state of the local Nexus Unity server.
    /// </summary>
    /// <remarks>
    /// <c>Stopped</c> means no local listener is active; <c>Starting</c> means startup work has been queued or is binding a port;
    /// <c>Running</c> means the loopback HTTP/WebSocket server is accepting requests; <c>Attached</c> means another Nexus Unity
    /// instance already owns the configured port; <c>Error</c> means startup failed and <see cref="MCPServer.LastError"/> contains details.
    /// </remarks>
    public enum ServerState { Stopped, Starting, Running, Attached, Error }

    public static partial class MCPServer
    {
        private static string _version;
        private static long _logCounter = 0;
        public static string Version => _version ?? (_version = ReadPackageVersion());

        public static string SessionId { get; private set; }
        public static int SessionGeneration { get; private set; }
        internal const string AuthTokenEnvironmentVariable = "NEXUS_UNITY_AUTH_TOKEN";
        internal const string AuthTokenHeaderName = "X-Nexus-Unity-Token";
        internal const string TimeoutHeaderName = "X-Nexus-Timeout-Ms";
        private static string _authToken;
        public static DateTime LastMainThreadTickUtc { get; private set; }
        public static bool IsCompilingCached { get; private set; }
        public static bool IsUpdatingCached { get; private set; }
        public static bool IsPlayingCached { get; private set; }
        public static bool IsPausedCached { get; private set; }
        public static bool IsPlayModeTransitionCached { get; private set; }
        public static string UnityVersionCached { get; private set; }

        private static ConcurrentQueue<Action> _mainThreadQueue;
        private static ConcurrentQueue<LogEntry> _logs;
        private static int _port;
        private static ServerState _state = ServerState.Stopped;
        public static ServerState State => _state;
        public static string LastError { get; private set; }

        private static HttpListener _listener;
        private static readonly System.Collections.Generic.HashSet<WebSocket> _activeWebSockets = new System.Collections.Generic.HashSet<WebSocket>();
        private static readonly object _webSocketLock = new object();
        private static CancellationTokenSource _cts;
        private static int? _cliPortOverride;
        private const int _MAX_LOGS = 5000;
        
        private static string GetDeterministicProjectKey()
        {
            int hash = 17;
            string path = Application.dataPath;
            foreach (char c in path) hash = hash * 31 + c;
            return $"NexusUnity_ServerRunning_{hash}";
        }
        private static string _prefsKeyCached;
        private static string StablePrefsKey => _prefsKeyCached ?? (_prefsKeyCached = GetDeterministicProjectKey());
        private static string AuthSessionStateKey => StablePrefsKey + "_AuthToken";
        
        private static int _mainThreadId = -1;
        public static int MainThreadId => _mainThreadId;

        private static readonly object _startLock = new object();

        internal static void RefreshMainThreadCachedState()
        {
            LastMainThreadTickUtc = DateTime.UtcNow;
            IsCompilingCached = EditorApplication.isCompiling;
            IsUpdatingCached = EditorApplication.isUpdating;
            IsPlayingCached = EditorApplication.isPlaying;
            IsPausedCached = EditorApplication.isPaused;
            // isPlayingOrWillChangePlaymode stays true for the whole play session,
            // so using it directly would permanently block writes. A transition
            // is active only while the two flags disagree, for both directions.
            IsPlayModeTransitionCached =
                EditorApplication.isPlayingOrWillChangePlaymode != EditorApplication.isPlaying;
            UnityVersionCached = Application.unityVersion;
            EditorReadiness.NotifyEditorTick(IsCompilingCached, IsUpdatingCached, IsPlayModeTransitionCached);
        }

        static MCPServer()
        {
            _mainThreadQueue = new ConcurrentQueue<Action>();
            _logs = new ConcurrentQueue<LogEntry>();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void RuntimeInit() => Init();

        [InitializeOnLoadMethod]
        internal static void Init()
        {
            // An import worker loads the package too, but it must never take the Editor's port or touch its token.
            if (AssetDatabase.IsAssetImportWorkerProcess()) return;

            if (_mainThreadId == -1) _mainThreadId = Thread.CurrentThread.ManagedThreadId;
            _mainThreadQueue = _mainThreadQueue ?? new ConcurrentQueue<Action>();
            _logs = _logs ?? new ConcurrentQueue<LogEntry>();

            // First, so the readiness latches are settled before the static constructor of
            // MCPServerMethods reads them; EnsureAuthToken already runs that constructor.
            RefreshMainThreadCachedState();

            if (Thread.CurrentThread.ManagedThreadId == _mainThreadId)
            {
                SessionId = SessionState.GetString("MCP_SessionId", Guid.NewGuid().ToString("N"));
                SessionState.SetString("MCP_SessionId", SessionId);
                SessionGeneration = SessionState.GetInt("MCP_SessionGen", 0) + 1;
                SessionState.SetInt("MCP_SessionGen", SessionGeneration);
                EnsureAuthToken();
            }

            SyncRunInBackgroundAfterLoad();
            #if UNITY_EDITOR_OSX
            AppNapBypass.Enable();
            #endif
            MCPServerMethods.Init();
            Runtime.NexusRuntimeHost.OnEditorInit();
            InitTimeline();

            SubscribeEditorEvents();

            ParseCommandLineArgs();
            _port = _cliPortOverride ?? MCPSettings.Port;

            if (AutoStartWanted) ScheduleAutoStart();

            #if UNITY_EDITOR_OSX
            _postCompileFramesToWait = 15;
            EditorApplication.update -= HandlePostCompileFocusReturn;
            EditorApplication.update += HandlePostCompileFocusReturn;
            #endif
        }

        // Idempotent (unsubscribe-then-subscribe) so it is safe to call on every
        // domain reload without stacking duplicate handlers.
        private static void SubscribeEditorEvents()
        {
            EditorApplication.update -= HandleMainThreadQueue;
            EditorApplication.update += HandleMainThreadQueue;
            // This event gets the messages of all threads. Adding logMessageReceived would store main-thread messages twice.
            Application.logMessageReceivedThreaded -= OnLogMessageReceived;
            Application.logMessageReceivedThreaded += OnLogMessageReceived;

            AssemblyReloadEvents.beforeAssemblyReload -= Cleanup;
            AssemblyReloadEvents.beforeAssemblyReload += Cleanup;

            EditorApplication.playModeStateChanged -= HandleRunInBackgroundPlayModeChange;
            EditorApplication.playModeStateChanged += HandleRunInBackgroundPlayModeChange;
        }

        /// <summary>The editor tick after a script load on which the server starts.</summary>
        internal const int AutoStartTick = 1;
        private static int _autoStartTicksLeft;

        /// <summary>The saved wish to run: set by <see cref="Start"/>, cleared by <see cref="Stop"/>.</summary>
        internal static bool AutoStartWanted
        {
            get => EditorPrefs.GetBool(StablePrefsKey, false);
            set => EditorPrefs.SetBool(StablePrefsKey, value);
        }

        // Not inside Init: other packages and the asset database are not ready while scripts load.
        internal static void ScheduleAutoStart()
        {
            _autoStartTicksLeft = AutoStartTick;
            EditorApplication.update -= HandleAutoStartTick;
            EditorApplication.update += HandleAutoStartTick;
        }

        // Asks for the wish now, not when it was scheduled: Stop may have been called in between.
        internal static void HandleAutoStartTick()
        {
            if (--_autoStartTicksLeft > 0) return;
            EditorApplication.update -= HandleAutoStartTick;
            if (ShouldAutoStart(AssetDatabase.IsAssetImportWorkerProcess(), AutoStartWanted, _state)) Start();
        }

        internal static bool ShouldAutoStart(bool isImportWorker, bool startWanted, ServerState state) =>
            !isImportWorker && startWanted && state != ServerState.Running && state != ServerState.Starting;

        /// <summary>Decides whether the remembered app gets the focus back after a script load.</summary>
        // Never around a Play start: the game would lose focus in its first frames, and games
        // that pause on focus loss would pause themselves.
        internal static bool ShouldReturnFocus(bool playIsStartingOrRunning, string storedApp) =>
            !playIsStartingOrRunning && !string.IsNullOrEmpty(storedApp);

        #if UNITY_EDITOR_OSX
        private static int _postCompileFramesToWait = 15;
        private static void HandlePostCompileFocusReturn()
        {
            if (EditorApplication.isCompiling || EditorApplication.isUpdating) return;
            _postCompileFramesToWait--;
            if (_postCompileFramesToWait <= 0)
            {
                EditorApplication.update -= HandlePostCompileFocusReturn;
                // isPlaying can still be false while Play is starting.
                if (ShouldReturnFocus(EditorApplication.isPlayingOrWillChangePlaymode, AppNapBypass.PreviousApp))
                    AppNapBypass.ReturnToPreviousApp();
                else
                    AppNapBypass.ForgetPreviousApp();
            }
        }
        #endif

        /// <summary>
        /// Gets the port the server binds or attached to. Tests set it to a free loopback port before <see cref="Start"/>
        /// so they never contend for the default port with another Editor.
        /// </summary>
        public static int Port { get => _port; internal set => _port = value; }
        public static bool IsRunning => _state == ServerState.Running;
    }
}
