using Cysharp.Threading.Tasks;
using System;
using System.Collections.Concurrent;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Unity.Netcode;
using Unity.Services.Multiplayer;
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
///   -publish-lobby         : ロビー一覧へ公開する（自動で Unity Relay を有効化し、ポート開放不要で参加可能にする）
///   -no-publish-lobby      : server.cfg の publish-to-lobby=true を上書きして非公開（Direct）にする
///   -profile <name>        : UGS 認証プロファイル名を明示指定（未指定時は専用サーバー起動ごとに固有プロファイルを自動割当）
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

    /// <summary>
    /// 現在プロセスが Dedicated Server モードで稼働中かどうか。
    /// </summary>
    public static bool IsDedicatedServerMode => s_instance != null && s_instance._launchMode == LaunchMode.DedicatedServer;

    /// <summary>
    /// 専用サーバー稼働中に回復不能なトランスポート障害やセッション喪失が発生した際の通知口。
    /// Headless サーバーでは確認ダイアログや Title シーン遷移を行わず、安全にシャットダウンする。
    /// </summary>
    public static void NotifyFatalNetworkError(string reason)
    {
        ServerConsoleLog.Error($"Fatal network error on Dedicated Server: {reason}");
        if (s_instance != null && s_instance._launchMode == LaunchMode.DedicatedServer)
        {
            s_instance.GracefulShutdownAsync().Forget();
        }
    }

    private LaunchMode _launchMode = LaunchMode.None;
    private string _serverName = "SuperShotGun Server";
    private string _configPath = null;
    private string _address = DirectConnectionHandler.DefaultConnectAddress;
    private ushort _port = DirectConnectionHandler.DefaultPort;
    private int _queryPort = -1;
    private bool _useWebSockets = false;
    private string _gameModeId = null;
    private string _targetSceneName = null;
    private string _lobbySceneName = DefaultLobbySceneName;
    private int _maxPlayers = 8;
    private int _minPlayersToStart = 1;
    private bool _autoStartOnConnect = false;
    private float _readyCountdownSeconds = 3.0f;
    private int _targetFps = 60;
    private bool _publishToLobby = false;
    private bool _matchStarted = false;
    private bool _isResettingToLobby = false;
    private bool _isShuttingDown = false;

    private readonly ConcurrentQueue<string> _consoleCommandQueue = new ConcurrentQueue<string>();
    private CancellationTokenSource _consoleReaderCts;
    private bool _cancelKeyHooked = false;
    private DedicatedServerMetadataServer _metadataServer;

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
        string[] args = Environment.GetCommandLineArgs();
        if (_launchMode == LaunchMode.DedicatedServer)
        {
            ServerConsoleLog.InitializeForDedicatedServer();
            string customConfigPath = FindArgumentValue(args, "-config");
            LoadConfigFile(customConfigPath);
        }
        ParseArguments(args);
        RunBootstrapAsync().Forget();
    }

    private static string FindArgumentValue(string[] args, string flag)
    {
        if (args == null) return null;
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }
        return null;
    }

    private void LoadConfigFile(string customPath)
    {
        var cfg = DedicatedServerConfig.LoadOrCreate(customPath, out string resolvedPath, out bool createdNew);
        _configPath = resolvedPath;
        _serverName = cfg.ServerName;
        _address = cfg.BindAddress;
        _port = cfg.Port;
        _queryPort = cfg.QueryPort;
        _useWebSockets = cfg.UseWebSockets;
        _gameModeId = cfg.GameModeId;
        _targetSceneName = string.IsNullOrWhiteSpace(cfg.TargetSceneName) ? null : cfg.TargetSceneName;
        _lobbySceneName = string.IsNullOrWhiteSpace(cfg.LobbySceneName) ? DefaultLobbySceneName : cfg.LobbySceneName;
        _maxPlayers = cfg.MaxPlayers;
        _minPlayersToStart = cfg.MinPlayersToStart;
        _readyCountdownSeconds = cfg.ReadyCountdownSeconds;
        _autoStartOnConnect = cfg.AutoStartOnConnect;
        _targetFps = cfg.TargetFps;
        _publishToLobby = cfg.PublishToLobby;

        if (createdNew)
        {
            ServerConsoleLog.Info($"Generated default config: {resolvedPath}");
        }
        else
        {
            ServerConsoleLog.Info($"Loaded config: {resolvedPath}");
        }
    }

    private void OnDestroy()
    {
        StopMetadataServer();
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
        if (_launchMode != LaunchMode.DedicatedServer)
        {
            _address = _launchMode == LaunchMode.DirectClient
                ? DirectConnectionHandler.DefaultConnectAddress
                : DirectConnectionHandler.DefaultListenAddress;
        }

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
            if (string.Equals(arg, "-publish-lobby", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(arg, "-publish-to-lobby", StringComparison.OrdinalIgnoreCase))
            {
                _publishToLobby = true;
                continue;
            }
            if (string.Equals(arg, "-no-publish-lobby", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(arg, "-no-publish-to-lobby", StringComparison.OrdinalIgnoreCase))
            {
                _publishToLobby = false;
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
            else if (string.Equals(arg, "-query-port", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(arg, "-metadata-port", StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals(next, "auto", StringComparison.OrdinalIgnoreCase))
                {
                    _queryPort = -1;
                }
                else if (int.TryParse(next, out int qp))
                {
                    _queryPort = Mathf.Clamp(qp, -1, ushort.MaxValue);
                }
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
            else if (string.Equals(arg, "-name", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(arg, "-server-name", StringComparison.OrdinalIgnoreCase))
            {
                _serverName = next.Trim();
            }
            else if (string.Equals(arg, "-max-players", StringComparison.OrdinalIgnoreCase) && int.TryParse(next, out int maxP))
            {
                _maxPlayers = Mathf.Clamp(maxP, 1, 16);
            }
        }
    }

    private async UniTaskVoid RunBootstrapAsync()
    {
        if (_launchMode == LaunchMode.DedicatedServer)
        {
            ServerConsoleLog.InitializeForDedicatedServer();
            Application.targetFrameRate = _targetFps;
            Application.runInBackground = true;
            QualitySettings.vSyncCount = 0;
            if (_publishToLobby)
            {
                RelayProtocol relayProto = _useWebSockets ? RelayProtocol.WSS : RelayProtocol.DTLS;
                ServerConsoleLog.Info($"Starting Dedicated Server with Lobby Publish (Relay={relayProto}, name='{_serverName}', mode={_gameModeId ?? "Default"}, maxPlayers={_maxPlayers}, minPlayers={_minPlayersToStart})");
            }
            else
            {
                ServerConsoleLog.Info($"Starting Dedicated Server (port={_port}, proto={(_useWebSockets ? "WS/TCP" : "UDP")}, mode={_gameModeId ?? "Default"}, minPlayers={_minPlayersToStart})");
            }
        }

        // NetworkManager / MultiplayerSessionManager が現在シーンに無い場合は待機シーン（ロビー）を読み込む
        if (NetworkManager.Singleton == null && !string.IsNullOrEmpty(_lobbySceneName))
        {
            if (SceneManager.GetActiveScene().name != _lobbySceneName && Application.CanStreamedLevelBeLoaded(_lobbySceneName))
            {
                ServerConsoleLog.Info($"Loading lobby scene '{_lobbySceneName}'...");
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
            ServerConsoleLog.Error("MultiplayerSessionManager.Instance not found. Server startup aborted.");
            return;
        }

        bool started = false;
        switch (_launchMode)
        {
            case LaunchMode.DedicatedServer:
                if (_publishToLobby)
                {
                    RelayProtocol relayProtocol = _useWebSockets ? RelayProtocol.WSS : RelayProtocol.DTLS;
                    started = await MultiplayerSessionManager.Instance.CreateDedicatedServerSessionAsync(
                        _serverName,
                        _maxPlayers,
                        relayProtocol,
                        _gameModeId);
                }
                else
                {
                    started = await directService.StartDedicatedServerAsync(_port, _address, _gameModeId, _useWebSockets);
                }

                if (started)
                {
                    SubscribeServerEvents();
                    StartConsoleReader();
                    StartMetadataServer();
                    string endpointSummary = _publishToLobby
                        ? $"Relay Lobby ({(_useWebSockets ? "WSS" : "DTLS")})"
                        : $"{_address}:{_port} ({(_useWebSockets ? "WS/TCP" : "UDP")})";
                    if (!_autoStartOnConnect)
                    {
                        BeginReadyWaiting();
                        ServerConsoleLog.Info($"Listening on {endpointSummary}. Waiting for >= {_minPlayersToStart} player(s) to Ready (countdown {_readyCountdownSeconds:F0}s).");
                    }
                    else
                    {
                        ServerConsoleLog.Info($"Listening on {endpointSummary}. Auto-start when >= {_minPlayersToStart} player(s) join.");
                    }
                    ServerConsoleLog.Info("Commands: help | status | start [Survival|Standard] | lobby | kick <id> | stop");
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
            string failDetail = _publishToLobby
                ? $"mode={_launchMode}, relayLobby=true, proto={(_useWebSockets ? "WSS" : "DTLS")}"
                : $"mode={_launchMode}, endpoint={_address}:{_port}";
            ServerConsoleLog.Error($"Failed to start ({failDetail}).");
            if (_launchMode == LaunchMode.DedicatedServer)
            {
                await UniTask.Delay(TimeSpan.FromSeconds(0.2f), ignoreTimeScale: true);
#if !UNITY_EDITOR
                Application.Quit(1);
#endif
            }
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
        DirectLobbyReadySync.BeginServerReadyWaiting(
            _minPlayersToStart,
            _readyCountdownSeconds,
            () =>
            {
                if (_matchStarted || _isShuttingDown) return;
                _matchStarted = true;
                var msm = MultiplayerSessionManager.Instance;
                if (msm != null)
                {
                    SyncLobbyGameStatus(isInGame: true);
                    RefreshMetadataServer();
                    msm.StartDirectGameScene(_gameModeId, _targetSceneName);
                }
            },
            gameModeId: _gameModeId,
            maxPlayers: _maxPlayers,
            roomName: string.IsNullOrWhiteSpace(_serverName) ? $"Dedicated Server ({_port})" : _serverName);
    }

    private void HandleClientConnected(ulong clientId)
    {
        if (_launchMode != LaunchMode.DedicatedServer || _matchStarted || _isResettingToLobby) return;

        var nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsServer) return;

        int connectedCount = nm.ConnectedClientsList.Count;
        ServerConsoleLog.Info($"Player joined: ClientId={clientId} ({connectedCount} online)");
        RefreshMetadataServer();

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

        ServerConsoleLog.Info($"Starting match (mode={_gameModeId ?? "Default"}, scene={_targetSceneName ?? "ModeDefault"})");
        SyncLobbyGameStatus(isInGame: true);
        RefreshMetadataServer();
        msm.StartDirectGameScene(_gameModeId, _targetSceneName);
    }

    private void HandleClientDisconnected(ulong clientId)
    {
        if (_launchMode != LaunchMode.DedicatedServer) return;

        var nm = NetworkManager.Singleton;
        int remaining = nm != null ? Mathf.Max(0, nm.ConnectedClientsList.Count - 1) : 0;
        ServerConsoleLog.Info($"Player left: ClientId={clientId} ({remaining} online)");
        RefreshMetadataServer(overridePlayerCount: remaining);

        if (!_matchStarted || _isResettingToLobby) return;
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
        try
        {
            await UniTask.Delay(TimeSpan.FromSeconds(2.0f), ignoreTimeScale: true);

            var nm = NetworkManager.Singleton;
            if (nm != null && nm.IsServer && nm.ConnectedClientsList.Count == 0)
            {
                await ReturnToLobbyCleanlyAsync("All players disconnected.");
            }
        }
        catch (Exception ex)
        {
            ServerConsoleLog.Error($"CheckEmptyAndResetAsync failed: {ex}");
        }
        finally
        {
            _isResettingToLobby = false;
        }
    }

    /// <summary>
    /// 専用サーバーを安全にロビーシーンへ戻す。
    /// サバイバルモードのスポナーや動的 NetworkObject、軽量敵が DontDestroyOnLoad 等へ持ち越されて
    /// ロビーで敵が湧き続ける／メモリリークするのを完全に防止する。
    /// </summary>
    private async UniTask ReturnToLobbyCleanlyAsync(string reason)
    {
        var nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsServer) return;

        _matchStarted = false;
        MultiplayerSessionManager.Instance?.ResetSceneTransitionState();

        // 1. 全ウェーブ・サバイバルスポナーを即時停止
        ZombiModeSummonEnemy.StopAllActiveSpawners();

        // 2. 軽量同期敵の破棄と全バッファリセット
        EnemySyncManager.ResetForSceneTransition();

        // 3. 動的スポーン済みの NetworkObject（Wave / ギミック / 敵 / 弾 / 本編プレイヤー等）を確実に Despawn
        if (nm.SpawnManager != null)
        {
            var toDespawn = new System.Collections.Generic.List<NetworkObject>(nm.SpawnManager.SpawnedObjectsList);
            for (int i = 0; i < toDespawn.Count; i++)
            {
                var netObj = toDespawn[i];
                if (netObj == null || !netObj.IsSpawned) continue;
                if (netObj.IsSceneObject == true) continue;

                // ロビー常駐の管理オブジェクト以外（DontDestroyOnLoad に退避された Wave / 敵も含む）を確実に破棄
                if (netObj.gameObject.scene.name == "DontDestroyOnLoad")
                {
                    bool isGameplayLeak =
                        netObj.GetComponent<Wave>() != null ||
                        netObj.GetComponent<ZombiModeSummonEnemy>() != null ||
                        netObj.GetComponent<EnemyMove>() != null ||
                        netObj.GetComponent<EnemyTakeDamage>() != null;
                    if (!isGameplayLeak) continue;
                }

                try
                {
                    netObj.Despawn(true);
                }
                catch (Exception ex)
                {
                    ServerConsoleLog.Warn($"Failed to despawn '{netObj.name}' during lobby reset: {ex.Message}");
                }
            }
        }

        // Despawn キューがフラッシュされてからシーンを切り替え
        await UniTask.DelayFrame(2);

        if (nm != null && nm.IsServer && nm.SceneManager != null && !string.IsNullOrEmpty(_lobbySceneName))
        {
            if (SceneManager.GetActiveScene().name != _lobbySceneName)
            {
                ServerConsoleLog.Info($"{reason} Returning to lobby '{_lobbySceneName}'.");
                nm.SceneManager.LoadScene(_lobbySceneName, LoadSceneMode.Single);
            }
        }

        if (!_autoStartOnConnect)
        {
            BeginReadyWaiting();
        }
        SyncLobbyGameStatus(isInGame: false);
        RefreshMetadataServer();
    }

    private void SyncLobbyGameStatus(bool isInGame)
    {
        if (!_publishToLobby) return;
        var msm = MultiplayerSessionManager.Instance;
        if (msm != null && msm.CurrentSession != null)
        {
            msm.UpdateSessionGameStatusAsync(isInGame).Forget();
        }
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
                ServerConsoleLog.Info("Commands:");
                ServerConsoleLog.Info("  status                    - Show port, scene, players, ready count, LwEnemy");
                ServerConsoleLog.Info("  reload                    - Reload server.cfg (mode/countdown/name/min-players)");
                ServerConsoleLog.Info("  start [Survival|Standard] - Start match immediately");
                ServerConsoleLog.Info("  lobby                     - Return all players to lobby scene");
                ServerConsoleLog.Info("  kick <clientId>           - Disconnect a player");
                ServerConsoleLog.Info("  stop / quit / exit        - Gracefully shut down server");
                break;

            case "status":
                PrintServerStatus();
                break;

            case "reload":
            {
                ushort prevPort = _port;
                bool prevWs = _useWebSockets;
                bool prevPublish = _publishToLobby;
                string prevAddress = _address;
                int prevQueryPort = _queryPort;
                string prevMode = _gameModeId;
                LoadConfigFile(_configPath);
                Application.targetFrameRate = _targetFps;
                if (_port != prevPort || _useWebSockets != prevWs || _publishToLobby != prevPublish ||
                    !string.Equals(_address, prevAddress, StringComparison.Ordinal) || _queryPort != prevQueryPort)
                {
                    ServerConsoleLog.Warn("Note: server-port, bind-address, query-port, protocol, and publish-to-lobby changes require a server restart.");
                    // 実行中リスナー／セッションと不整合にならないよう、再起動必須項目は現在の稼働値へ戻す
                    _port = prevPort;
                    _useWebSockets = prevWs;
                    _publishToLobby = prevPublish;
                    _address = prevAddress;
                    _queryPort = prevQueryPort;
                }
                if (_publishToLobby && !string.Equals(prevMode, _gameModeId, StringComparison.OrdinalIgnoreCase))
                {
                    var msm = MultiplayerSessionManager.Instance;
                    if (msm != null && msm.CurrentSession != null)
                    {
                        msm.UpdateSessionGameModeAsync(_gameModeId).Forget();
                    }
                }
                if (!_matchStarted && !_autoStartOnConnect)
                {
                    BeginReadyWaiting();
                }
                RefreshMetadataServer();
                break;
            }

            case "start":
            {
                if (_matchStarted || _isResettingToLobby || _isShuttingDown)
                {
                    ServerConsoleLog.Warn("Cannot start match right now (already started, resetting, or shutting down).");
                    return;
                }
                string mode = parts.Length >= 2 ? parts[1] : _gameModeId;
                var msm = MultiplayerSessionManager.Instance;
                if (msm == null)
                {
                    ServerConsoleLog.Warn("MultiplayerSessionManager not found.");
                    return;
                }
                _matchStarted = true;
                DirectLobbyReadySync.StopServerReadyWaiting();
                ServerConsoleLog.Info($"Starting match manually (mode={mode ?? "Default"})");
                SyncLobbyGameStatus(isInGame: true);
                RefreshMetadataServer();
                msm.StartDirectGameScene(mode, _targetSceneName);
                break;
            }

            case "lobby":
            {
                if (!_isResettingToLobby)
                {
                    ReturnToLobbyCommandAsync().Forget();
                }
                break;
            }

            case "kick":
            {
                if (parts.Length < 2 || !ulong.TryParse(parts[1], out ulong targetId))
                {
                    ServerConsoleLog.Warn("Usage: kick <clientId>");
                    return;
                }
                var nm = NetworkManager.Singleton;
                if (nm == null || !nm.IsServer)
                {
                    ServerConsoleLog.Warn("Server is not running.");
                    return;
                }
                if (nm.ConnectedClients.ContainsKey(targetId))
                {
                    nm.DisconnectClient(targetId, "Kicked by server admin.");
                    ServerConsoleLog.Info($"Kicked ClientId={targetId}");
                }
                else
                {
                    ServerConsoleLog.Warn($"ClientId={targetId} is not connected.");
                }
                break;
            }

            case "stop":
            case "quit":
            case "exit":
                GracefulShutdownAsync().Forget();
                break;

            default:
                ServerConsoleLog.Warn($"Unknown command: '{rawCommand}' (type 'help')");
                break;
        }
    }

    private void PrintServerStatus()
    {
        var nm = NetworkManager.Singleton;
        string sceneName = SceneManager.GetActiveScene().name;
        if (nm == null || !nm.IsListening)
        {
            ServerConsoleLog.Info($"Status: NotListening | Scene={sceneName}");
            return;
        }

        var sb = new StringBuilder();
        var clients = nm.ConnectedClientsList;
        string modeLabel = _publishToLobby
            ? $"RelayLobby {(_useWebSockets ? "WSS" : "DTLS")}"
            : $":{_port} {(_useWebSockets ? "WS" : "UDP")}";
        sb.Append($"Status: Listening ({modeLabel}) | Scene={sceneName} | Clients={clients.Count} | Ready={DirectLobbyReadySync.GetServerReadySummary()} | LwEnemy={EnemySyncManager.ActiveLightweightEnemyCount}");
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
        ServerConsoleLog.Info(sb.ToString());
    }

    private async UniTaskVoid GracefulShutdownAsync()
    {
        if (_isShuttingDown) return;
        _isShuttingDown = true;

        ServerConsoleLog.Info("Stopping server...");
        StopMetadataServer();
        StopConsoleReader();
        UnsubscribeServerEvents();

        try
        {
            var msm = MultiplayerSessionManager.Instance;
            if (msm != null && msm.CurrentSession != null)
            {
                await msm.LeaveRoomSessionAsync();
            }

            var nm = NetworkManager.Singleton;
            if (nm != null && nm.IsListening)
            {
                nm.Shutdown();
                await UniTask.Delay(TimeSpan.FromSeconds(0.25f), ignoreTimeScale: true);
            }
        }
        catch (Exception ex)
        {
            ServerConsoleLog.Warn($"Shutdown warning: {ex.Message}");
        }

        ServerConsoleLog.Info("Server stopped.");
#if UNITY_EDITOR
        UnityEditor.EditorApplication.isPlaying = false;
#else
        Application.Quit(0);
#endif
    }

    private async UniTaskVoid ReturnToLobbyCommandAsync()
    {
        if (_isResettingToLobby) return;
        _isResettingToLobby = true;
        try
        {
            await ReturnToLobbyCleanlyAsync("Admin command 'lobby'.");
        }
        finally
        {
            _isResettingToLobby = false;
        }
    }

    private void StartMetadataServer()
    {
        StopMetadataServer();

        ushort resolvedQueryPort = _queryPort < 0
            ? DedicatedServerMetadataServer.ResolveDefaultQueryPort(_port)
            : (ushort)Mathf.Clamp(_queryPort, 0, ushort.MaxValue);
        if (resolvedQueryPort == 0)
        {
            return;
        }

        _metadataServer = new DedicatedServerMetadataServer();
        if (_metadataServer.Start(_address, resolvedQueryPort, BuildCurrentMetadata()))
        {
            ServerConsoleLog.Info($"Metadata query listening on {_address}:{resolvedQueryPort} (TCP)");
        }
        else
        {
            _metadataServer.Dispose();
            _metadataServer = null;
        }
    }

    private void StopMetadataServer()
    {
        if (_metadataServer != null)
        {
            _metadataServer.Dispose();
            _metadataServer = null;
        }
    }

    private void RefreshMetadataServer(int? overridePlayerCount = null)
    {
        if (_metadataServer == null || !_metadataServer.IsRunning) return;
        _metadataServer.UpdateMetadata(BuildCurrentMetadata(overridePlayerCount));
    }

    private DedicatedServerMetadata BuildCurrentMetadata(int? overridePlayerCount = null)
    {
        var nm = NetworkManager.Singleton;
        int playerCount = overridePlayerCount ?? (nm != null && nm.IsListening ? nm.ConnectedClientsList.Count : 0);
        uint activeTickRate = nm != null && nm.NetworkConfig != null && nm.NetworkConfig.TickRate >= 10
            ? nm.NetworkConfig.TickRate
            : RelayConnectionHandler.DefaultTickRate;
        bool activeUseWs = _useWebSockets;
        if (nm != null && nm.NetworkConfig?.NetworkTransport is Unity.Netcode.Transports.UTP.UnityTransport utp)
        {
            activeUseWs = utp.UseWebSockets;
        }
        return new DedicatedServerMetadata
        {
            protocol = activeUseWs ? "ws" : (_publishToLobby ? "dtls" : "udp"),
            port = _port,
            tickRate = (int)activeTickRate,
            name = string.IsNullOrWhiteSpace(_serverName) ? "SuperShotGun Server" : _serverName,
            mode = string.IsNullOrWhiteSpace(_gameModeId) ? GameModeCatalogSO.DefaultWaveModeId : _gameModeId,
            players = Mathf.Max(0, playerCount),
            maxPlayers = Mathf.Max(1, _maxPlayers),
            inGame = _matchStarted,
            version = SessionPlayerPropertyHelper.GetCurrentAppVersion()
        };
    }
}
