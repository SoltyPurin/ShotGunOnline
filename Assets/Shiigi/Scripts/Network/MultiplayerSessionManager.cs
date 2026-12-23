using Cysharp.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.Threading;
using Unity.Netcode;
using Unity.Services.Multiplayer;
using UnityEngine;

/// <summary>
/// マルチプレイセッション関連機能（認証・ルーム管理・ハートビート・シーン遷移・切断処理）のエントリポイント。
/// </summary>
public class MultiplayerSessionManager : MonoBehaviour, ILobbySessionService, IDirectConnectionService
{
    private const string GameSceneName = "MP_GameScene";
    private const float HeartbeatInterval = 2f;
    // WSS(TCP)等の一時的な再送詰まりで誤切断しないよう、UnityTransport.DisconnectTimeoutMS(30秒)と整合させた猶予にする
    private const float HeartbeatTimeout = 25f;

    [Header("通信エラー表示設定 (未設定時はロビーのConfirmDialogUIを自動複製)")]
    [SerializeField] private ConfirmDialogUI _errorDialogPrefab;

    public static MultiplayerSessionManager Instance { get; private set; }

    private IUnityServicesInitializer _servicesInitializer;
    private ILobbySessionService _sessionService;
    private DirectConnectionHandler _directConnectionHandler;
    private SessionHeartbeatMonitor _heartbeatMonitor;
    private NetworkSceneTransitionHandler _sceneTransitionHandler;
    private SessionDisconnectHandler _disconnectHandler;
    private bool _isDisconnecting;
    private UniTask? _disconnectTask;
    private bool _isDirectConnectionMode;
    private string _directEndpointLabel = string.Empty;

    public ISession CurrentSession => _sessionService?.CurrentSession;
    public bool IsConnecting => _sessionService != null && _sessionService.IsConnecting;
    public bool IsInitialized => _servicesInitializer != null && _servicesInitializer.IsInitialized;
    public bool IsInitialNetworkReady =>
        NetworkManager.Singleton != null &&
        IsInitialized &&
        (DedicatedServerBootstrap.IsDedicatedServerMode || RelayUdpConnectivityProbe.IsProbed);
    public bool IsDirectConnectionMode => _isDirectConnectionMode;
    public string DirectEndpointLabel => _directEndpointLabel;

    public event Action OnSessionChanged
    {
        add
        {
            EnsureSubsystemsInitialized();
            _sessionService.OnSessionChanged += value;
        }
        remove
        {
            if (_sessionService != null)
            {
                _sessionService.OnSessionChanged -= value;
            }
        }
    }

    public event Action OnGameStarting
    {
        add
        {
            EnsureSubsystemsInitialized();
            _sceneTransitionHandler.OnGameStarting += value;
        }
        remove
        {
            if (_sceneTransitionHandler != null)
            {
                _sceneTransitionHandler.OnGameStarting -= value;
            }
        }
    }

    private void Awake()
    {
        // シングルトンセットアップ
        if (Instance == null)
        {
            Instance = this;
            DontDestroyOnLoad(gameObject);
            EnsureSubsystemsInitialized();
            PlayerProfileStore.OnProfileChanged += HandleLocalProfileChanged;
            PlayerSkinSync.OnLocalPlayerSkinChanged += HandleLocalPlayerSkinChanged;
        }
        else
        {
            Destroy(gameObject);
        }
    }

    private void EnsureSubsystemsInitialized()
    {
        if (_servicesInitializer != null) return;

        _servicesInitializer = new UnityServicesInitializer();
        _directConnectionHandler = new DirectConnectionHandler();
        _sceneTransitionHandler = new NetworkSceneTransitionHandler(GameSceneName);
        _disconnectHandler = new SessionDisconnectHandler(
            transform,
            DisconnectAndCleanupAsync,
            _errorDialogPrefab);
        _sessionService = new LobbySessionService(
            _servicesInitializer,
            onSessionConnected: SubscribeNetworkEvents,
            onSessionLeaving: HandleSessionLeaving,
            onUnexpectedDisconnect: () => _disconnectHandler.NotifyUnexpectedDisconnect());
        _heartbeatMonitor = new SessionHeartbeatMonitor(
            () => _sessionService.CurrentSession,
            HeartbeatInterval,
            HeartbeatTimeout,
            onHostTimeout: () => _disconnectHandler.NotifyUnexpectedDisconnect());
    }

    private void Start()
    {
        InitializeOnStartAsync().Forget();
    }

    private async UniTaskVoid InitializeOnStartAsync()
    {
        try
        {
            EnsureSubsystemsInitialized();
            _disconnectHandler?.TryCacheDialogFromScene();
            bool initialized = await _servicesInitializer.InitializeAsync();
            if (initialized && !DedicatedServerBootstrap.IsDedicatedServerMode)
            {
                RelayUdpConnectivityProbe.StartProbeInBackground();
            }
        }
        catch (Exception ex)
        {
            Debug.LogError($"[MSM] 起動時初期化でエラーが発生しました: {ex.Message}");
        }
    }

    /// <summary>
    /// NetworkManager の存在確認・Unity Services 初期化・Relay UDP(DTLS) 疎通チェックがすべて完了するまで待機する。
    /// オフライン環境等でハングしないよう maxWaitSeconds でタイムアウトする。
    /// </summary>
    public async UniTask WaitForInitialNetworkReadyAsync(float maxWaitSeconds = 7.0f, CancellationToken cancellationToken = default)
    {
        EnsureSubsystemsInitialized();
        float deadline = Time.unscaledTime + Mathf.Max(1.0f, maxWaitSeconds);

        // 1. NetworkManager の準備待機
        while (NetworkManager.Singleton == null && Time.unscaledTime < deadline)
        {
            if (cancellationToken.IsCancellationRequested) return;
            await UniTask.Yield(PlayerLoopTiming.Update, cancellationToken).SuppressCancellationThrow();
        }

        // 2. Unity Services 初期化＋サインイン完了待機
        float remainingForInit = deadline - Time.unscaledTime;
        if (remainingForInit > 0.1f && !_servicesInitializer.IsInitialized)
        {
            try
            {
                await _servicesInitializer.InitializeAsync()
                    .Timeout(TimeSpan.FromSeconds(remainingForInit), DelayType.Realtime)
                    .SuppressCancellationThrow();
            }
            catch
            {
                // タイムアウト・失敗時はそのまま続行
            }
        }

        if (cancellationToken.IsCancellationRequested || DedicatedServerBootstrap.IsDedicatedServerMode)
        {
            return;
        }

        // 3. Relay UDP(DTLS) 疎通チェックの開始および完了待機
        if (_servicesInitializer.IsInitialized && !RelayUdpConnectivityProbe.IsProbed)
        {
            RelayUdpConnectivityProbe.StartProbeInBackground();
            float remainingForProbe = deadline - Time.unscaledTime;
            if (remainingForProbe > 0.2f)
            {
                await RelayUdpConnectivityProbe.WaitIfRunningAsync(remainingForProbe, cancellationToken);
            }
        }

        await UniTask.SwitchToMainThread();
    }

    private void OnDestroy()
    {
        if (Instance == this)
        {
            PlayerProfileStore.OnProfileChanged -= HandleLocalProfileChanged;
            PlayerSkinSync.OnLocalPlayerSkinChanged -= HandleLocalPlayerSkinChanged;
            UnsubscribeNetworkEvents();
            (_sessionService as IDisposable)?.Dispose();
            _sceneTransitionHandler?.Dispose();
            _disconnectHandler?.Dispose();
            Instance = null;
        }
    }

    private void OnApplicationQuit()
    {
        UnsubscribeNetworkEvents();
        _disconnectHandler?.NotifyApplicationQuitting();
    }

    private void Update()
    {
        _heartbeatMonitor?.Tick(Time.unscaledTime, NetworkManager.Singleton);
    }

    /// <summary>
    /// シーン遷移時（タイトル画面など）に、残存しているセッションまたは NetworkManager を安全に切断・破棄する共通エントリポイント。
    /// TitleManager 等に NetworkManager 破棄ロジックが重複するのを防ぎます。
    /// </summary>
    public static void CleanupOrShutdownStatic()
    {
        if (Instance != null)
        {
            Instance.DisconnectAndCleanupAsync().Forget();
            return;
        }

        var netManager = NetworkManager.Singleton;
        if (netManager != null)
        {
            if (netManager.IsListening || netManager.IsServer || netManager.IsClient)
            {
                netManager.Shutdown();
            }
            EnsureTransportShutdownSafely(netManager);
            Destroy(netManager.gameObject);
        }
    }

    /// <summary>
    /// ルームおよびRelay(NetworkManager)接続が存在する場合に切断し、ネットワーク関連オブジェクトをクリーンアップする。
    /// 既にクリーンアップ中の場合は、進行中の処理が完了するまで待機してから戻る。
    /// </summary>
    public UniTask DisconnectAndCleanupAsync()
    {
        // 多重呼び出し時に即座に return すると、呼び出し側がクリーンアップ完了前にシーン遷移等を行ってしまうため進行中タスクを共有する
        if (_isDisconnecting && _disconnectTask.HasValue)
        {
            return _disconnectTask.Value;
        }

        var hasActiveOrConnectingSession = CurrentSession != null || (_sessionService != null && _sessionService.IsConnecting);
        var hasNetworkManager = NetworkManager.Singleton != null;
        if (!hasActiveOrConnectingSession && !hasNetworkManager) return UniTask.CompletedTask;

        _isDisconnecting = true;
        var task = DisconnectAndCleanupCoreAsync(hasActiveOrConnectingSession).Preserve();
        _disconnectTask = task;
        return task;
    }

    private async UniTask DisconnectAndCleanupCoreAsync(bool hasActiveOrConnectingSession)
    {
        try
        {
            EnsureSubsystemsInitialized();
            UnsubscribeNetworkEvents();

            if (hasActiveOrConnectingSession || (_sessionService != null && _sessionService.IsConnecting))
            {
                Debug.Log("[MSM]: ルームセッションから退出します。");
                await _sessionService.LeaveRoomSessionAsync();
            }

            // タイトル画面等では不要になったNetworkManagerを破棄し、次回ロビー入室時に新規生成されるようにする
            if (NetworkManager.Singleton != null)
            {
                if (NetworkManager.Singleton.IsListening || NetworkManager.Singleton.IsServer || NetworkManager.Singleton.IsClient || NetworkManager.Singleton.ShutdownInProgress)
                {
                    Debug.Log("[MSM]: NetworkManager(Relay)をシャットダウンします。");
                    if (!NetworkManager.Singleton.ShutdownInProgress)
                    {
                        NetworkManager.Singleton.Shutdown();
                    }
                    // NGOの内部シャットダウン完了を待ってから破棄する
                    float deadline = Time.realtimeSinceStartup + 1.5f;
                    while (NetworkManager.Singleton != null && NetworkManager.Singleton.ShutdownInProgress && Time.realtimeSinceStartup < deadline)
                    {
                        await UniTask.Yield(PlayerLoopTiming.Update);
                    }
                    await UniTask.Yield(PlayerLoopTiming.Update);
                }

                if (NetworkManager.Singleton != null)
                {
                    // シャットダウン待機がタイムアウトした場合でも UTP の NetworkDriver (NativeCollection) を確実に解放する
                    EnsureTransportShutdownSafely(NetworkManager.Singleton);
                    Destroy(NetworkManager.Singleton.gameObject);
                }
            }

            Debug.Log("[MSM]: ルームおよびRelayの切断とクリーンアップが完了しました。");
        }
        catch (Exception ex)
        {
            Debug.LogError($"[MSM]: 切断クリーンアップ処理中にエラーが発生しました: {ex.Message}");
        }
        finally
        {
            _isDirectConnectionMode = false;
            _directEndpointLabel = string.Empty;
            _isDisconnecting = false;
            _disconnectTask = null;
        }
    }

    private void SubscribeNetworkEvents()
    {
        var networkManager = NetworkManager.Singleton;
        if (networkManager == null) return;

        _sceneTransitionHandler?.SubscribeEvents(networkManager);
        _heartbeatMonitor?.SubscribeMessaging(networkManager.CustomMessagingManager);
        _disconnectHandler?.SubscribeEvents(networkManager);
    }

    private void UnsubscribeNetworkEvents()
    {
        var networkManager = NetworkManager.Singleton;
        if (networkManager == null) return;

        _sceneTransitionHandler?.UnsubscribeEvents(networkManager);
        _heartbeatMonitor?.UnsubscribeMessaging(networkManager.CustomMessagingManager);
        _disconnectHandler?.UnsubscribeEvents(networkManager);
    }

    private void HandleSessionLeaving()
    {
        UnsubscribeNetworkEvents();
        _heartbeatMonitor?.Reset();
    }

    /// <summary>
    /// ホストとして新しいルームを作成する
    /// </summary>
    public UniTask<bool> CreateRoomSessionAsync(string roomName, int maxPlayers, RelayProtocol protocol = RelayProtocol.DTLS, string gameModeId = null)
    {
        EnsureSubsystemsInitialized();
        return _sessionService.CreateRoomSessionAsync(roomName, maxPlayers, protocol, gameModeId);
    }

    /// <summary>
    /// 専用サーバー（StartServer）として Relay 経由の公開ルームセッションを作成する
    /// </summary>
    public async UniTask<bool> CreateDedicatedServerSessionAsync(string roomName, int maxPlayers, RelayProtocol protocol = RelayProtocol.DTLS, string gameModeId = null)
    {
        EnsureSubsystemsInitialized();
        if (!string.IsNullOrWhiteSpace(gameModeId))
        {
            GameModeRuntimeContext.SetActiveMode(gameModeId);
        }

        bool ok = await _sessionService.CreateDedicatedServerSessionAsync(roomName, maxPlayers, protocol, gameModeId);
        if (ok)
        {
            _isDirectConnectionMode = false;
            _directEndpointLabel = string.Empty;
        }
        return ok;
    }

    /// <summary>
    /// 公開されているルームを検索
    /// </summary>
    public UniTask<List<ISessionInfo>> SearchRoomSessionsAsync()
    {
        EnsureSubsystemsInitialized();
        return _sessionService.SearchRoomSessionsAsync();
    }

    /// <summary>
    /// 指定したセッションに参加する
    /// </summary>
    public UniTask<bool> JoinRoomSessionAsync(ISessionInfo targetRoom)
    {
        EnsureSubsystemsInitialized();
        return _sessionService.JoinRoomSessionAsync(targetRoom);
    }

    /// <summary>
    /// 現在参加しているルームから退出する
    /// </summary>
    public UniTask LeaveRoomSessionAsync()
    {
        EnsureSubsystemsInitialized();
        return _sessionService.LeaveRoomSessionAsync();
    }

    /// <summary>
    /// 準備完了ステータスを更新する
    /// </summary>
    public UniTask SetReadyStatusAsync(bool isReady)
    {
        EnsureSubsystemsInitialized();
        return _sessionService.SetReadyStatusAsync(isReady);
    }

    /// <summary>
    /// 現在のセッションにローカルプレイヤー名を反映する
    /// </summary>
    public UniTask UpdatePlayerNameAsync(string playerName)
    {
        EnsureSubsystemsInitialized();
        return _sessionService.UpdatePlayerNameAsync(playerName);
    }

    /// <summary>
    /// 現在のセッションにローカルプレイヤーのスキンIDを反映する
    /// </summary>
    public UniTask UpdatePlayerSkinIdAsync(int skinId)
    {
        EnsureSubsystemsInitialized();
        return _sessionService.UpdatePlayerSkinIdAsync(skinId);
    }

    private void HandleLocalProfileChanged(PlayerProfile profile)
    {
        if (profile == null || CurrentSession == null) return;
        UpdatePlayerNameAsync(profile.PlayerName).Forget();
    }

    private void HandleLocalPlayerSkinChanged(int skinId)
    {
        if (CurrentSession == null) return;
        UpdatePlayerSkinIdAsync(skinId).Forget();
    }

    /// <summary>
    /// セッションのゲーム状態（待機中 / 試合中）を更新する
    /// </summary>
    public UniTask UpdateSessionGameStatusAsync(bool isInGame)
    {
        EnsureSubsystemsInitialized();
        return _sessionService.UpdateSessionGameStatusAsync(isInGame);
    }

    /// <summary>
    /// セッションのゲームモードを更新する（ホスト専用）
    /// </summary>
    public UniTask UpdateSessionGameModeAsync(string gameModeId)
    {
        EnsureSubsystemsInitialized();
        return _sessionService.UpdateSessionGameModeAsync(gameModeId);
    }

    /// <summary>
    /// セッションのフレンドリーファイア有効/無効を更新する（ホスト専用）
    /// </summary>
    public UniTask UpdateSessionFriendlyFireAsync(bool enabled)
    {
        EnsureSubsystemsInitialized();
        return _sessionService.UpdateSessionFriendlyFireAsync(enabled);
    }

    /// <summary>
    /// ホストがゲームを開始する（選択中ゲームモードに対応するシーンへ遷移）
    /// </summary>
    public void StartMultiplayGame()
    {
        EnsureSubsystemsInitialized();

        var activeMode = CurrentSession != null
            ? GameModeRuntimeContext.SyncFromSession(CurrentSession)
            : GameModeRuntimeContext.CurrentMode;
        string targetSceneName = activeMode != null ? activeMode.SceneName : GameSceneName;
        string modeId = activeMode != null ? activeMode.ModeId : GameModeCatalogSO.DefaultWaveModeId;

        if (CurrentSession != null)
        {
            _sessionService.UpdateSessionGameStatusAsync(true).Forget();
        }
        _sceneTransitionHandler.StartMultiplayGame(
            NetworkManager.Singleton,
            targetSceneName,
            modeId,
            GameModeRuntimeContext.IsFriendlyFireEnabled);
    }

    /// <summary>
    /// Relay を使用せず、専用サーバー（Dedicated Server / StartServer）として指定ポートで待受を開始する。
    /// </summary>
    public async UniTask<bool> StartDedicatedServerAsync(
        ushort port = DirectConnectionHandler.DefaultPort,
        string listenAddress = DirectConnectionHandler.DefaultListenAddress,
        string gameModeId = null,
        bool useWebSockets = false,
        CancellationToken cancellationToken = default)
    {
        EnsureSubsystemsInitialized();
        if (CurrentSession != null)
        {
            await _sessionService.LeaveRoomSessionAsync();
        }

        if (!string.IsNullOrWhiteSpace(gameModeId))
        {
            GameModeRuntimeContext.SetActiveMode(gameModeId);
        }

        bool ok = await _directConnectionHandler.StartDedicatedServerAsync(port, listenAddress, useWebSockets, cancellationToken);
        if (!ok)
        {
            _isDirectConnectionMode = false;
            _directEndpointLabel = string.Empty;
            return false;
        }

        _isDirectConnectionMode = true;
        _directEndpointLabel = $"{(useWebSockets ? "ws://" : "")}{listenAddress}:{port}";
        SubscribeNetworkEvents();
        return true;
    }

    /// <summary>
    /// Relay を使用せず、直接接続ホスト（StartHost）として指定ポートで待受を開始する。
    /// </summary>
    public async UniTask<bool> StartDirectHostAsync(
        ushort port = DirectConnectionHandler.DefaultPort,
        string listenAddress = DirectConnectionHandler.DefaultListenAddress,
        string gameModeId = null,
        bool useWebSockets = false,
        CancellationToken cancellationToken = default)
    {
        EnsureSubsystemsInitialized();
        if (CurrentSession != null)
        {
            await _sessionService.LeaveRoomSessionAsync();
        }

        if (!string.IsNullOrWhiteSpace(gameModeId))
        {
            GameModeRuntimeContext.SetActiveMode(gameModeId);
        }

        bool ok = await _directConnectionHandler.StartDirectHostAsync(port, listenAddress, useWebSockets, cancellationToken);
        if (!ok)
        {
            _isDirectConnectionMode = false;
            _directEndpointLabel = string.Empty;
            return false;
        }

        _isDirectConnectionMode = true;
        _directEndpointLabel = $"{(useWebSockets ? "ws://" : "")}{listenAddress}:{port}";
        SubscribeNetworkEvents();
        return true;
    }

    /// <summary>
    /// Relay を使用せず、指定 IP:Port へ直接クライアント接続（StartClient）する。
    /// </summary>
    public async UniTask<bool> StartDirectClientAsync(
        string address,
        ushort port = DirectConnectionHandler.DefaultPort,
        bool useWebSockets = false,
        CancellationToken cancellationToken = default)
    {
        EnsureSubsystemsInitialized();
        if (CurrentSession != null)
        {
            await _sessionService.LeaveRoomSessionAsync();
        }

        bool ok = await _directConnectionHandler.StartDirectClientAsync(address, port, useWebSockets, cancellationToken);
        if (!ok)
        {
            _isDirectConnectionMode = false;
            _directEndpointLabel = string.Empty;
            return false;
        }

        _isDirectConnectionMode = true;
        _directEndpointLabel = $"{(useWebSockets ? "ws://" : "")}{address}:{port}";
        SubscribeNetworkEvents();
        return true;
    }

    /// <summary>
    /// Relay を使用せず、指定 IP:Port へ直接クライアント接続する（プロトコル指定または UDP→WS/TCP 自動フォールバック）。
    /// </summary>
    public async UniTask<bool> StartDirectClientAsync(
        string address,
        ushort port,
        DirectConnectionProtocolMode protocolMode,
        Action<bool> onProtocolAttempt = null,
        CancellationToken cancellationToken = default)
    {
        EnsureSubsystemsInitialized();
        if (CurrentSession != null)
        {
            await _sessionService.LeaveRoomSessionAsync();
        }

        var (ok, usedWebSockets) = await _directConnectionHandler.StartDirectClientWithModeAsync(
            address,
            port,
            protocolMode,
            onProtocolAttempt,
            cancellationToken);
        if (!ok)
        {
            _isDirectConnectionMode = false;
            _directEndpointLabel = string.Empty;
            return false;
        }

        _isDirectConnectionMode = true;
        _directEndpointLabel = $"{(usedWebSockets ? "ws://" : "")}{address}:{port}";
        SubscribeNetworkEvents();
        return true;
    }

    /// <summary>
    /// 直接接続／専用サーバー稼働中に、指定ゲームモードまたはシーンへ全クライアントを一斉遷移させる。
    /// </summary>
    public void StartDirectGameScene(string gameModeId = null, string targetSceneName = null)
    {
        EnsureSubsystemsInitialized();

        if (!string.IsNullOrWhiteSpace(gameModeId))
        {
            GameModeRuntimeContext.SetActiveMode(gameModeId);
        }

        var activeMode = GameModeRuntimeContext.CurrentMode;
        string resolvedScene = !string.IsNullOrWhiteSpace(targetSceneName)
            ? targetSceneName.Trim()
            : (activeMode != null ? activeMode.SceneName : GameSceneName);
        string resolvedModeId = activeMode != null ? activeMode.ModeId : GameModeCatalogSO.DefaultWaveModeId;

        _sceneTransitionHandler.StartMultiplayGame(NetworkManager.Singleton, resolvedScene, resolvedModeId);
    }

    /// <summary>
    /// 直接接続から切断する（NetworkManager 本体は破棄せず Shutdown のみ行い、ロビーでの再接続を可能にする）。
    /// </summary>
    public async UniTask LeaveDirectConnectionAsync()
    {
        EnsureSubsystemsInitialized();
        UnsubscribeNetworkEvents();
        _heartbeatMonitor?.Reset();

        try
        {
            var nm = NetworkManager.Singleton;
            if (nm != null && (nm.IsListening || nm.IsServer || nm.IsClient || nm.ShutdownInProgress))
            {
                Debug.Log("[MSM]: 直接接続をシャットダウンします。");
                if (!nm.ShutdownInProgress)
                {
                    nm.Shutdown();
                }
                float deadline = Time.realtimeSinceStartup + 1.5f;
                while (nm != null && nm.ShutdownInProgress && Time.realtimeSinceStartup < deadline)
                {
                    await UniTask.Yield(PlayerLoopTiming.Update);
                }
                await UniTask.Yield(PlayerLoopTiming.Update);
            }
        }
        catch (Exception ex)
        {
            Debug.LogError($"[MSM]: 直接接続の切断処理中にエラーが発生しました: {ex.Message}");
        }
        finally
        {
            _isDirectConnectionMode = false;
            _directEndpointLabel = string.Empty;
            GameModeRuntimeContext.ResetToDefault();
        }
    }

    private static void EnsureTransportShutdownSafely(NetworkManager netManager)
    {
        if (netManager == null) return;
        try
        {
            var transport = netManager.NetworkConfig?.NetworkTransport;
            if (transport is Unity.Netcode.Transports.UTP.UnityTransport utp && utp.GetNetworkDriver().IsCreated)
            {
                utp.Shutdown();
            }
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[MSM]: Transport の強制解放中に例外: {ex.Message}");
        }
    }

    /// <summary>
    /// シーン遷移ハンドラの進行中フラグをリセットする（専用サーバーのロビー復帰時など）。
    /// </summary>
    public void ResetSceneTransitionState()
    {
        _sceneTransitionHandler?.ResetTransitionState();
    }
}
