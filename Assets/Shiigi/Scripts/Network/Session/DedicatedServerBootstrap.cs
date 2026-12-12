using Cysharp.Threading.Tasks;
using System;
using System.Collections.Concurrent;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Headless（Dedicated Server）ビルドまたはコマンドライン引数指定時に、
/// Unity Relay を経由せず自動起動・待受・マッチ開始を行うブートストラップ。
/// 通常起動時（引数なし・非バッチモード）は一切介入しない。
///
/// 主なコマンドライン引数:
///   -dedicated / -server   : Dedicated Server (StartServer) として起動
///   -direct-host           : 直接接続ホスト (StartHost) として起動
///   -direct-client         : 直接接続クライアント (StartClient) として起動
///   -ip <address>          : 接続先または待受 IP（既定: Client=127.0.0.1, Server=0.0.0.0）
///   -port <port>           : ポート番号（既定: 7777）
///   -mode <modeId>         : ゲームモード ID（例: Survival / Standard）
///   -scene <sceneName>     : 遷移先シーン名を明示指定
///   -min-players <count>   : Dedicated Server が開始可能になる最小接続人数（既定: 1）
///   -auto-start            : 準備完了を待たず、min-players 到達で即座に開始する（既定: 全員Ready→3秒後開始）
///   -countdown <seconds>   : 全員Ready後の開始カウントダウン秒数（既定: 3.0）
///   -target-fps <fps>      : Dedicated Server のフレームレート上限（既定: 60）
///   -lobby-scene <name>    : NetworkManager が不在時に読み込む待機シーン名（既定: MultiplayerLobbyScene）
/// </summary>
public class DedicatedServerBootstrap : MonoBehaviour
{
    private enum LaunchMode
    {
        None,
        DedicatedServer,
        DirectHost,
        DirectClient
    }

    private const string DefaultLobbySceneName = "MultiplayerLobbyScene";

    private static DedicatedServerBootstrap s_instance;

    private LaunchMode _launchMode = LaunchMode.None;
    private string _address = DirectConnectionHandler.DefaultConnectAddress;
    private ushort _port = DirectConnectionHandler.DefaultPort;
    private bool _useWebSockets = false;
    private string _gameModeId = null;
    private string _targetSceneName = null;
    private string _lobbySceneName = DefaultLobbySceneName;
    private int _minPlayersToStart = 1;
    private bool _autoStartOnConnect = false;
    private float _readyCountdownSeconds = 3.0f;
    private int _targetFps = 60;
    private bool _matchStarted = false;
    private bool _isResettingToLobby = false;
    private bool _isShuttingDown = false;

    private readonly ConcurrentQueue<string> _consoleCommandQueue = new ConcurrentQueue<string>();
    private CancellationTokenSource _consoleReaderCts;
    private bool _cancelKeyHooked = false;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void AutoInitialize()
    {
        if (s_instance != null) return;

        var mode = ParseLaunchMode(Environment.GetCommandLineArgs());
        if (mode == LaunchMode.None)
        {
            return;
        }

        var go = new GameObject("[DedicatedServerBootstrap]");
        s_instance = go.AddComponent<DedicatedServerBootstrap>();
        s_instance._launchMode = mode;
        DontDestroyOnLoad(go);
    }

    private void Start()
    {
        ParseArguments(Environment.GetCommandLineArgs());
        RunBootstrapAsync().Forget();
    }

    private void OnDestroy()
    {
        StopConsoleReader();
        UnsubscribeServerEvents();
        if (s_instance == this)
        {
            s_instance = null;
        }
    }

    private void Update()
    {
        while (_consoleCommandQueue.TryDequeue(out string rawCommand))
        {
            ExecuteConsoleCommand(rawCommand);
        }
    }

    private static LaunchMode ParseLaunchMode(string[] args)
    {
        bool hasDedicated = false;
        bool hasDirectHost = false;
        bool hasDirectClient = false;

        if (args != null)
        {
            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                if (string.Equals(arg, "-dedicated", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(arg, "-server", StringComparison.OrdinalIgnoreCase))
                {
                    hasDedicated = true;
                }
                else if (string.Equals(arg, "-direct-host", StringComparison.OrdinalIgnoreCase))
                {
                    hasDirectHost = true;
                }
                else if (string.Equals(arg, "-direct-client", StringComparison.OrdinalIgnoreCase))
                {
                    hasDirectClient = true;
                }
            }
        }

        if (hasDedicated) return LaunchMode.DedicatedServer;
        if (hasDirectHost) return LaunchMode.DirectHost;
        if (hasDirectClient) return LaunchMode.DirectClient;

        // Unity Dedicated Server (Headless) ビルド時は引数なしでも専用サーバーとして起動
#if UNITY_SERVER
        return LaunchMode.DedicatedServer;
#else
        if (Application.isBatchMode && !Application.isEditor)
        {
            return LaunchMode.DedicatedServer;
        }
        return LaunchMode.None;
#endif
    }

    private void ParseArguments(string[] args)
    {
        _address = _launchMode == LaunchMode.DirectClient
            ? DirectConnectionHandler.DefaultConnectAddress
            : DirectConnectionHandler.DefaultListenAddress;

        if (args == null) return;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (string.Equals(arg, "-ws", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(arg, "-websocket", StringComparison.OrdinalIgnoreCase))
            {
                _useWebSockets = true;
                continue;
            }
            if (string.Equals(arg, "-udp", StringComparison.OrdinalIgnoreCase))
            {
                _useWebSockets = false;
                continue;
            }
            if (string.Equals(arg, "-auto-start", StringComparison.OrdinalIgnoreCase))
            {
                _autoStartOnConnect = true;
                continue;
            }

            if (i + 1 >= args.Length) continue;
            string next = args[i + 1];

            if (string.Equals(arg, "-countdown", StringComparison.OrdinalIgnoreCase) && float.TryParse(next, out float cd))
            {
                _readyCountdownSeconds = Mathf.Clamp(cd, 0.5f, 30f);
            }
            else if (string.Equals(arg, "-proto", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(arg, "-protocol", StringComparison.OrdinalIgnoreCase))
            {
                string p = next.Trim().ToLowerInvariant();
                _useWebSockets = p == "ws" || p == "wss" || p == "tcp" || p == "websocket";
            }
            else if (string.Equals(arg, "-ip", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(arg, "-address", StringComparison.OrdinalIgnoreCase))
            {
                _address = next.Trim();
            }
            else if (string.Equals(arg, "-port", StringComparison.OrdinalIgnoreCase) && ushort.TryParse(next, out ushort p) && p > 0)
            {
                _port = p;
            }
            else if (string.Equals(arg, "-mode", StringComparison.OrdinalIgnoreCase))
            {
                _gameModeId = next.Trim();
            }
            else if (string.Equals(arg, "-scene", StringComparison.OrdinalIgnoreCase))
            {
                _targetSceneName = next.Trim();
            }
            else if (string.Equals(arg, "-min-players", StringComparison.OrdinalIgnoreCase) && int.TryParse(next, out int minP))
            {
                _minPlayersToStart = Mathf.Clamp(minP, 1, 8);
            }
            else if (string.Equals(arg, "-target-fps", StringComparison.OrdinalIgnoreCase) && int.TryParse(next, out int fps))
            {
                _targetFps = Mathf.Clamp(fps, 20, 240);
            }
            else if (string.Equals(arg, "-lobby-scene", StringComparison.OrdinalIgnoreCase))
            {
                _lobbySceneName = next.Trim();
            }
        }
    }

    private async UniTaskVoid RunBootstrapAsync()
    {
        if (_launchMode == LaunchMode.DedicatedServer)
        {
            Application.targetFrameRate = _targetFps;
            Application.runInBackground = true;
            QualitySettings.vSyncCount = 0;
        }

        // NetworkManager / MultiplayerSessionManager が現在シーンに無い場合は待機シーン（ロビー）を読み込む
        if (NetworkManager.Singleton == null && !string.IsNullOrEmpty(_lobbySceneName))
        {
            if (SceneManager.GetActiveScene().name != _lobbySceneName && Application.CanStreamedLevelBeLoaded(_lobbySceneName))
            {
                Debug.Log($"[DedicatedBootstrap] NetworkManager 準備のためシーン '{_lobbySceneName}' を読み込みます。");
                SceneManager.LoadScene(_lobbySceneName);
                await UniTask.DelayFrame(3);
            }
        }

        // MultiplayerSessionManager と NetworkManager の初期化完了を少し待つ
        float waitStart = Time.unscaledTime;
        while ((NetworkManager.Singleton == null || MultiplayerSessionManager.Instance == null) &&
               Time.unscaledTime - waitStart < 5f)
        {
            await UniTask.Yield(PlayerLoopTiming.Update);
        }

        IDirectConnectionService directService = MultiplayerSessionManager.Instance;
        if (directService == null)
        {
            Debug.LogError("[DedicatedBootstrap] MultiplayerSessionManager.Instance が見つからないため起動を中断しました。");
            return;
        }

        bool started = false;
        switch (_launchMode)
        {
            case LaunchMode.DedicatedServer:
                started = await directService.StartDedicatedServerAsync(_port, _address, _gameModeId, _useWebSockets);
                if (started)
                {
                    SubscribeServerEvents();
                    StartConsoleReader();
                    if (!_autoStartOnConnect)
                    {
                        BeginReadyWaiting();
                        Debug.Log($"[DedicatedBootstrap] 待機中: {_minPlayersToStart}人以上接続＆全員準備完了で {_readyCountdownSeconds:F0}秒後に自動開始 (Proto={(_useWebSockets ? "WS/TCP" : "UDP")}, Mode={_gameModeId ?? "Default"})");
                    }
                    else
                    {
                        Debug.Log($"[DedicatedBootstrap] 待機中(即開始モード): {_minPlayersToStart}人接続で自動開始 (Proto={(_useWebSockets ? "WS/TCP" : "UDP")}, Mode={_gameModeId ?? "Default"})");
                    }
                    Debug.Log("[DedicatedBootstrap] コンソールコマンド有効: help / status / start [Survival|Standard] / lobby / kick <id> / stop");
                }
                break;

            case LaunchMode.DirectHost:
                started = await directService.StartDirectHostAsync(_port, _address, _gameModeId, _useWebSockets);
                break;

            case LaunchMode.DirectClient:
                started = await directService.StartDirectClientAsync(_address, _port, _useWebSockets);
                break;
        }

        if (!started)
        {
            Debug.LogError($"[DedicatedBootstrap] 自動起動に失敗しました (Mode={_launchMode}, Endpoint={_address}:{_port})。");
        }
    }

    private void SubscribeServerEvents()
    {
        var nm = NetworkManager.Singleton;
        if (nm == null) return;
        nm.OnClientConnectedCallback -= HandleClientConnected;
        nm.OnClientConnectedCallback += HandleClientConnected;
        nm.OnClientDisconnectCallback -= HandleClientDisconnected;
        nm.OnClientDisconnectCallback += HandleClientDisconnected;
    }

    private void UnsubscribeServerEvents()
    {
        var nm = NetworkManager.Singleton;
        if (nm == null) return;
        nm.OnClientConnectedCallback -= HandleClientConnected;
        nm.OnClientDisconnectCallback -= HandleClientDisconnected;
    }

    private void BeginReadyWaiting()
    {
        DirectLobbyReadySync.BeginServerReadyWaiting(_minPlayersToStart, _readyCountdownSeconds, () =>
        {
            if (_matchStarted || _isShuttingDown) return;
            _matchStarted = true;
            var msm = MultiplayerSessionManager.Instance;
            if (msm != null)
            {
                msm.StartDirectGameScene(_gameModeId, _targetSceneName);
            }
        });
    }

    private void HandleClientConnected(ulong clientId)
    {
        if (_launchMode != LaunchMode.DedicatedServer || _matchStarted || _isResettingToLobby) return;

        var nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsServer) return;

        int connectedCount = nm.ConnectedClientsList.Count;
        Debug.Log($"[DedicatedBootstrap] クライアント接続 (ClientId={clientId}, 現在={connectedCount}/{_minPlayersToStart}人)");

        if (_autoStartOnConnect && connectedCount >= _minPlayersToStart)
        {
            _matchStarted = true;
            StartMatchAfterShortDelayAsync().Forget();
        }
    }

    private async UniTaskVoid StartMatchAfterShortDelayAsync()
    {
        await UniTask.Delay(TimeSpan.FromSeconds(1.0f), ignoreTimeScale: true);
        var nm = NetworkManager.Singleton;
        var msm = MultiplayerSessionManager.Instance;
        if (nm == null || !nm.IsServer || msm == null)
        {
            _matchStarted = false;
            return;
        }

        if (nm.ConnectedClientsList.Count == 0)
        {
            _matchStarted = false;
            return;
        }

        Debug.Log($"[DedicatedBootstrap] マッチを開始します (Mode={_gameModeId ?? "Default"}, Scene={_targetSceneName ?? "ModeDefault"})。");
        msm.StartDirectGameScene(_gameModeId, _targetSceneName);
    }

    private void HandleClientDisconnected(ulong clientId)
    {
        if (_launchMode != LaunchMode.DedicatedServer || !_matchStarted || _isResettingToLobby) return;

        var nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsServer) return;

        // 全クライアントが切断したら待機シーンへ戻し、サーバープロセスを再利用可能にする
        if (nm.ConnectedClientsList.Count <= 1)
        {
            CheckEmptyAndResetAsync().Forget();
        }
    }

    private async UniTaskVoid CheckEmptyAndResetAsync()
    {
        _isResettingToLobby = true;
        await UniTask.Delay(TimeSpan.FromSeconds(2.0f), ignoreTimeScale: true);

        var nm = NetworkManager.Singleton;
        if (nm != null && nm.IsServer && nm.ConnectedClientsList.Count == 0)
        {
            _matchStarted = false;
            if (!string.IsNullOrEmpty(_lobbySceneName) &&
                SceneManager.GetActiveScene().name != _lobbySceneName &&
                nm.SceneManager != null)
            {
                Debug.Log($"[DedicatedBootstrap] 全クライアント退出のため待機シーン '{_lobbySceneName}' へ復帰します。");
                nm.SceneManager.LoadScene(_lobbySceneName, LoadSceneMode.Single);
            }
            if (!_autoStartOnConnect)
            {
                BeginReadyWaiting();
            }
        }
        _isResettingToLobby = false;
    }

    private void StartConsoleReader()
    {
        if (_consoleReaderCts != null) return;

        try
        {
            if (!_cancelKeyHooked)
            {
                Console.CancelKeyPress += HandleCancelKeyPress;
                _cancelKeyHooked = true;
            }
        }
        catch
        {
            // コンソール未接続環境では無視
        }

        _consoleReaderCts = new CancellationTokenSource();
        var token = _consoleReaderCts.Token;

        Task.Run(() =>
        {
            try
            {
                while (!token.IsCancellationRequested)
                {
                    string line = Console.ReadLine();
                    if (line == null)
                    {
                        // 標準入力が閉じられている環境ではループを抜けてCPU消費を防ぐ
                        break;
                    }
                    if (!string.IsNullOrWhiteSpace(line))
                    {
                        _consoleCommandQueue.Enqueue(line.Trim());
                    }
                }
            }
            catch
            {
                // コンソール未接続・終了時の例外は無視
            }
        }, token);
    }

    private void StopConsoleReader()
    {
        if (_cancelKeyHooked)
        {
            try
            {
                Console.CancelKeyPress -= HandleCancelKeyPress;
            }
            catch
            {
                // 無視
            }
            _cancelKeyHooked = false;
        }

        if (_consoleReaderCts != null)
        {
            _consoleReaderCts.Cancel();
            _consoleReaderCts.Dispose();
            _consoleReaderCts = null;
        }
    }

    private void HandleCancelKeyPress(object sender, ConsoleCancelEventArgs e)
    {
        // Ctrl+C 押下時は即時強制終了せず、メインスレッドで NetworkManager.Shutdown() を完了してから終了する
        e.Cancel = true;
        _consoleCommandQueue.Enqueue("stop");
    }

    private void ExecuteConsoleCommand(string rawCommand)
    {
        if (string.IsNullOrWhiteSpace(rawCommand)) return;

        string[] parts = rawCommand.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return;

        string cmd = parts[0].ToLowerInvariant();
        switch (cmd)
        {
            case "help":
            case "?":
                Debug.Log(
                    "[ServerCmd] 使用可能なコマンド:\n" +
                    "  status                  : 接続人数・クライアント一覧・シーン・軽量敵数を表示\n" +
                    "  start [Survival|Standard] : 指定モードで即座にマッチ開始\n" +
                    "  lobby                   : 待機シーンへ復帰\n" +
                    "  kick <clientId>         : 指定クライアントを切断\n" +
                    "  stop / quit / exit      : 全クライアントへ切断通知して安全終了");
                break;

            case "status":
                PrintServerStatus();
                break;

            case "start":
            {
                string mode = parts.Length >= 2 ? parts[1] : _gameModeId;
                var msm = MultiplayerSessionManager.Instance;
                if (msm == null)
                {
                    Debug.LogWarning("[ServerCmd] MultiplayerSessionManager が見つかりません。");
                    return;
                }
                _matchStarted = true;
                DirectLobbyReadySync.StopServerReadyWaiting();
                Debug.Log($"[ServerCmd] マッチを手動開始します (Mode={mode ?? "Default"})。");
                msm.StartDirectGameScene(mode, _targetSceneName);
                break;
            }

            case "lobby":
            {
                var nm = NetworkManager.Singleton;
                if (nm != null && nm.IsServer && nm.SceneManager != null && !string.IsNullOrEmpty(_lobbySceneName))
                {
                    _matchStarted = false;
                    Debug.Log($"[ServerCmd] 待機シーン '{_lobbySceneName}' へ遷移します。");
                    nm.SceneManager.LoadScene(_lobbySceneName, LoadSceneMode.Single);
                    if (!_autoStartOnConnect)
                    {
                        BeginReadyWaiting();
                    }
                }
                break;
            }

            case "kick":
            {
                if (parts.Length < 2 || !ulong.TryParse(parts[1], out ulong targetId))
                {
                    Debug.LogWarning("[ServerCmd] 使い方: kick <clientId>");
                    return;
                }
                var nm = NetworkManager.Singleton;
                if (nm == null || !nm.IsServer)
                {
                    Debug.LogWarning("[ServerCmd] サーバーが稼働していません。");
                    return;
                }
                if (nm.ConnectedClients.ContainsKey(targetId))
                {
                    nm.DisconnectClient(targetId, "Kicked by server admin.");
                    Debug.Log($"[ServerCmd] ClientId={targetId} を切断しました。");
                }
                else
                {
                    Debug.LogWarning($"[ServerCmd] ClientId={targetId} は接続されていません。");
                }
                break;
            }

            case "stop":
            case "quit":
            case "exit":
                GracefulShutdownAsync().Forget();
                break;

            default:
                Debug.LogWarning($"[ServerCmd] 不明なコマンド: '{rawCommand}' ('help' で一覧表示)");
                break;
        }
    }

    private void PrintServerStatus()
    {
        var nm = NetworkManager.Singleton;
        string sceneName = SceneManager.GetActiveScene().name;
        if (nm == null || !nm.IsListening)
        {
            Debug.Log($"[ServerCmd] Status: NotListening | Scene={sceneName}");
            return;
        }

        var sb = new StringBuilder();
        var clients = nm.ConnectedClientsList;
        sb.Append($"[ServerCmd] Status: Listening (:{_port}) | Scene={sceneName} | Clients={clients.Count} | Ready={DirectLobbyReadySync.GetServerReadySummary()} | LwEnemy={EnemySyncManager.ActiveLightweightEnemyCount}");
        if (clients.Count > 0)
        {
            sb.Append(" | IDs=[");
            for (int i = 0; i < clients.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(clients[i].ClientId);
            }
            sb.Append(']');
        }
        Debug.Log(sb.ToString());
    }

    private async UniTaskVoid GracefulShutdownAsync()
    {
        if (_isShuttingDown) return;
        _isShuttingDown = true;

        Debug.Log("[ServerCmd] 専用サーバーを安全に停止しています...");
        StopConsoleReader();
        UnsubscribeServerEvents();

        try
        {
            var nm = NetworkManager.Singleton;
            if (nm != null && nm.IsListening)
            {
                nm.Shutdown();
                await UniTask.Delay(TimeSpan.FromSeconds(0.25f), ignoreTimeScale: true);
            }
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[ServerCmd] Shutdown 時の警告: {ex.Message}");
        }

        Debug.Log("[ServerCmd] 終了します。");
#if UNITY_EDITOR
        UnityEditor.EditorApplication.isPlaying = false;
#else
        Application.Quit(0);
#endif
    }
}
