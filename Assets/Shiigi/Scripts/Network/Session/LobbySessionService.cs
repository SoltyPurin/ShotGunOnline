using Cysharp.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.Threading;
using Unity.Services.Multiplayer;
using UnityEngine;

/// <summary>
/// UGS MultiplayerService を用いたルームの作成・検索・参加・退出・属性更新を管理する。
/// </summary>
public class LobbySessionService : ILobbySessionService, IDisposable
{
    private const int MaxRoomNameLength = 32;
    private const int MinPlayers = 2;
    private const int MaxPlayers = 8;
    private const float FallbackPrimaryTimeoutSeconds = 6.0f;
    private const int FallbackPrimaryMaxConnectAttempts = 6;
    private static readonly TimeSpan LeaveTimeout = TimeSpan.FromSeconds(5);

    private readonly IUnityServicesInitializer _servicesInitializer;
    private readonly RelayConnectionHandler _relayConnectionHandler;
    private readonly Action _onSessionConnected;
    private readonly Action _onSessionLeaving;
    private readonly Action _onUnexpectedDisconnect;

    private ISession _currentSession;
    private CancellationTokenSource _connectionCts;
    private UniTask? _leaveTask;
    private bool _isSessionConnected;
    private bool _isLeavingIntentionally;
    private bool _isConnecting;
    private bool _isLeaving;

    public ISession CurrentSession => _currentSession;
    public bool IsConnecting => _isConnecting;

    public event Action OnSessionChanged;

    public LobbySessionService(
        IUnityServicesInitializer servicesInitializer,
        RelayConnectionHandler relayConnectionHandler = null,
        Action onSessionConnected = null,
        Action onSessionLeaving = null,
        Action onUnexpectedDisconnect = null)
    {
        _servicesInitializer = servicesInitializer ?? throw new ArgumentNullException(nameof(servicesInitializer));
        _relayConnectionHandler = relayConnectionHandler ?? new RelayConnectionHandler();
        _onSessionConnected = onSessionConnected;
        _onSessionLeaving = onSessionLeaving;
        _onUnexpectedDisconnect = onUnexpectedDisconnect;
    }

    public void Dispose()
    {
        CancelPendingConnectionAttempt();
        UnsubscribeSessionEvents(_currentSession);
        _currentSession = null;
        _isSessionConnected = false;
    }

    private bool CanStartConnectionAttempt(string operationName)
    {
        if (!EnsureServicesInitialized()) return false;
        if (_isConnecting || _isLeaving)
        {
            Debug.LogWarning($"[MSM]: 既に接続または退出処理が進行中のため、{operationName}をスキップしました。");
            return false;
        }
        if (_currentSession != null)
        {
            Debug.LogWarning($"[MSM]: 既にルームに参加中のため、{operationName}をスキップしました。");
            return false;
        }
        return true;
    }

    public async UniTask<bool> CreateRoomSessionAsync(string roomName, int maxPlayers, RelayProtocol protocol = RelayProtocol.DTLS, string gameModeId = null)
    {
        if (!CanStartConnectionAttempt("ルーム作成")) return false;

        // 入力値の検証（不正な名前・人数でのAPI呼び出しや想定外の人数でのゲーム開始を防止）
        roomName = roomName?.Trim();
        if (string.IsNullOrEmpty(roomName))
        {
            Debug.LogWarning("[MSM]: ルーム名が空のため、ルーム作成をスキップしました。");
            return false;
        }
        if (roomName.Length > MaxRoomNameLength)
        {
            roomName = roomName.Substring(0, MaxRoomNameLength);
        }
        maxPlayers = Mathf.Clamp(maxPlayers, MinPlayers, MaxPlayers);

        _isConnecting = true;

        try
        {
            var cancellationToken = CreateConnectionAttemptToken();

            // 起動時 UDP 疎通プローブが進行中なら短時間だけ待機して結果を利用する
            if (protocol != RelayProtocol.WSS && RelayUdpConnectivityProbe.IsRunning)
            {
                await RelayUdpConnectivityProbe.WaitIfRunningAsync();
                if (cancellationToken.IsCancellationRequested)
                {
                    return false;
                }
            }

            RelayProtocol initialProtocol = (protocol != RelayProtocol.WSS && RelayUdpConnectivityProbe.PreferWebSockets)
                ? RelayProtocol.WSS
                : protocol;
            uint tickRate = RelayConnectionHandler.ResolveDefaultTickRate(initialProtocol);
            bool allowWssFallback = initialProtocol != RelayProtocol.WSS;
            ConfigureConnectionAttemptTransport(
                initialProtocol,
                tickRate,
                allowWssFallback ? FallbackPrimaryMaxConnectAttempts : (int?)null);

            RelayProtocol activeProtocol = initialProtocol;
            ISession connectedSession = await TryCreateHostSessionOnceAsync(
                roomName,
                maxPlayers,
                initialProtocol,
                gameModeId,
                tickRate,
                allowWssFallback ? FallbackPrimaryTimeoutSeconds : (float?)null,
                cancellationToken);

            if (connectedSession == null && allowWssFallback && !cancellationToken.IsCancellationRequested)
            {
                Debug.LogWarning($"[MSM]: {initialProtocol} でのホスト作成に失敗したため、WSS へフォールバックします。");
                activeProtocol = RelayProtocol.WSS;
                tickRate = RelayConnectionHandler.ResolveDefaultTickRate(activeProtocol);
                _relayConnectionHandler.Shutdown();
                await WaitForNetworkShutdownAsync(cancellationToken);
                if (cancellationToken.IsCancellationRequested) return false;
                _relayConnectionHandler.ConfigureTransport(activeProtocol, tickRate);
                connectedSession = await TryCreateHostSessionOnceAsync(
                    roomName,
                    maxPlayers,
                    activeProtocol,
                    gameModeId,
                    tickRate,
                    timeoutSecondsOverride: null,
                    cancellationToken);

                if (connectedSession != null)
                {
                    RelayUdpConnectivityProbe.MarkWebSocketsRequired("ホスト作成フォールバック");
                }
            }

            if (connectedSession == null || cancellationToken.IsCancellationRequested)
            {
                if (connectedSession != null)
                {
                    await LeaveOrphanSessionAsync(connectedSession);
                }
                await LeaveRoomSessionAsync();
                return false;
            }

            _currentSession = connectedSession;
            SubscribeSessionEvents(_currentSession);

            CompleteConnectionAttempt($"ホストとして接続完了 ({activeProtocol}, {tickRate}Hz)");

            await SaveRelayConnectedPropertyAsync();

            if (cancellationToken.IsCancellationRequested || _currentSession == null)
            {
                return false;
            }

            // Relay接続が確立したのでルームを公開（ルーム一覧に表示されるようにする）
            var hostSession = _currentSession.AsHost();
            hostSession.IsPrivate = false;
            await hostSession.SavePropertiesAsync();

            Debug.Log($"[MSM]: ルーム一覧に公開しました ({activeProtocol}, {tickRate}Hz)");
            return true;
        }
        catch (Exception ex)
        {
            Debug.LogError($"[MSM]: ルーム作成失敗: {ex.Message}");
            await LeaveRoomSessionAsync();
            return false;
        }
        finally
        {
            _isConnecting = false;
        }
    }

    private async UniTask<ISession> TryCreateHostSessionOnceAsync(
        string roomName,
        int maxPlayers,
        RelayProtocol protocol,
        string gameModeId,
        uint tickRate,
        float? timeoutSecondsOverride,
        CancellationToken cancellationToken)
    {
        ISession createdSession = null;
        try
        {
            var options = new SessionOptions
            {
                Name = roomName,
                MaxPlayers = maxPlayers,
                IsPrivate = true,
                SessionProperties = SessionPlayerPropertyHelper.CreateSessionProperties(
                    protocol,
                    isInGame: false,
                    gameModeId: gameModeId,
                    tickRate: tickRate)
            }
            .WithRelayNetwork()
            .WithNetworkOptions(new NetworkOptions { RelayProtocol = protocol });

            createdSession = await MultiplayerService.Instance.CreateSessionAsync(options);

            if (cancellationToken.IsCancellationRequested)
            {
                await LeaveOrphanSessionAsync(createdSession);
                return null;
            }

            if (!await _relayConnectionHandler.StartHostAndVerifyAsync(cancellationToken, timeoutSecondsOverride))
            {
                await LeaveOrphanSessionAsync(createdSession);
                return null;
            }

            if (cancellationToken.IsCancellationRequested)
            {
                await LeaveOrphanSessionAsync(createdSession);
                return null;
            }

            return createdSession;
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[MSM]: ホスト作成試行 ({protocol}) に失敗しました: {ex.Message}");
            await LeaveOrphanSessionAsync(createdSession);
            return null;
        }
    }

    public async UniTask<bool> CreateDedicatedServerSessionAsync(string roomName, int maxPlayers, RelayProtocol protocol = RelayProtocol.DTLS, string gameModeId = null)
    {
        if (!_servicesInitializer.IsInitialized)
        {
            bool initialized = await _servicesInitializer.InitializeAsync();
            if (!initialized)
            {
                ServerConsoleLog.Error("Failed to initialize Unity Services for lobby publishing.");
                return false;
            }
        }

        if (!CanStartConnectionAttempt("専用サーバールーム作成")) return false;

        roomName = roomName?.Trim();
        if (string.IsNullOrEmpty(roomName))
        {
            roomName = "SuperShotGun Server";
        }
        if (roomName.Length > MaxRoomNameLength)
        {
            roomName = roomName.Substring(0, MaxRoomNameLength);
        }

        // UGS Lobby の MaxPlayers 上限（8）に専用サーバー自身の 1 枠が含まれるため、
        // Lobby 公開時の実参加プレイヤー上限は MaxPlayers - 1（最大 7 人）にクランプする
        int maxLobbyPlayerCapacity = Mathf.Max(1, MaxPlayers - 1);
        int playerCapacity = Mathf.Clamp(maxPlayers, 1, maxLobbyPlayerCapacity);
        if (maxPlayers > maxLobbyPlayerCapacity)
        {
            ServerConsoleLog.Warn($"Requested maxPlayers={maxPlayers} exceeds UGS Lobby limit (server slot + {maxLobbyPlayerCapacity} players = {MaxPlayers}). Clamped to {playerCapacity}.");
        }
        int sessionMaxPlayers = playerCapacity + 1;

        _isConnecting = true;
        bool allowWssFallback = protocol != RelayProtocol.WSS;
        uint tickRate = RelayConnectionHandler.ResolveDefaultTickRate(protocol);

        try
        {
            var cancellationToken = BeginConnectionAttempt(
                protocol,
                tickRate,
                allowWssFallback ? FallbackPrimaryMaxConnectAttempts : (int?)null);

            RelayProtocol activeProtocol = protocol;
            ISession connectedSession = await TryCreateDedicatedServerSessionOnceAsync(
                roomName,
                sessionMaxPlayers,
                protocol,
                gameModeId,
                tickRate,
                allowWssFallback ? FallbackPrimaryTimeoutSeconds : (float?)null,
                cancellationToken);

            if (connectedSession == null && allowWssFallback && !cancellationToken.IsCancellationRequested)
            {
                ServerConsoleLog.Warn($"Relay publish via {protocol} failed. Falling back to WSS...");
                activeProtocol = RelayProtocol.WSS;
                tickRate = RelayConnectionHandler.ResolveDefaultTickRate(activeProtocol);
                _relayConnectionHandler.Shutdown();
                await WaitForNetworkShutdownAsync(cancellationToken);
                if (cancellationToken.IsCancellationRequested) return false;
                _relayConnectionHandler.ConfigureTransport(activeProtocol, tickRate);
                connectedSession = await TryCreateDedicatedServerSessionOnceAsync(
                    roomName,
                    sessionMaxPlayers,
                    activeProtocol,
                    gameModeId,
                    tickRate,
                    timeoutSecondsOverride: null,
                    cancellationToken);
            }

            if (connectedSession == null || cancellationToken.IsCancellationRequested)
            {
                if (connectedSession != null)
                {
                    await LeaveOrphanSessionAsync(connectedSession);
                }
                await LeaveRoomSessionAsync();
                return false;
            }

            _currentSession = connectedSession;
            SubscribeSessionEvents(_currentSession);

            CompleteConnectionAttempt($"専用サーバーとして Relay 接続完了 ({activeProtocol}, {tickRate}Hz)");

            // Relay 接続が確立したのでルーム一覧に公開する
            var hostSession = _currentSession.AsHost();
            hostSession.IsPrivate = false;
            await hostSession.SavePropertiesAsync();

            ServerConsoleLog.Info($"Published Dedicated Server to Lobby '{roomName}' (Relay={activeProtocol}, TickRate={tickRate}Hz, MaxPlayers={playerCapacity})");
            return true;
        }
        catch (Exception ex)
        {
            ServerConsoleLog.Error($"Failed to publish Dedicated Server to Lobby: {ex.Message}");
            await LeaveRoomSessionAsync();
            return false;
        }
        finally
        {
            _isConnecting = false;
        }
    }

    private async UniTask<ISession> TryCreateDedicatedServerSessionOnceAsync(
        string roomName,
        int sessionMaxPlayers,
        RelayProtocol protocol,
        string gameModeId,
        uint tickRate,
        float? timeoutSecondsOverride,
        CancellationToken cancellationToken)
    {
        ISession createdSession = null;
        try
        {
            var options = new SessionOptions
            {
                Name = roomName,
                MaxPlayers = sessionMaxPlayers,
                IsPrivate = true,
                SessionProperties = SessionPlayerPropertyHelper.CreateSessionProperties(
                    protocol,
                    isInGame: false,
                    gameModeId: gameModeId,
                    isDedicatedServer: true,
                    tickRate: tickRate)
            }
            .WithRelayNetwork()
            .WithNetworkOptions(new NetworkOptions { RelayProtocol = protocol })
            .WithNetworkHandler(new DedicatedServerRelayNetworkHandler());

            createdSession = await MultiplayerService.Instance.CreateSessionAsync(options);

            if (cancellationToken.IsCancellationRequested)
            {
                await LeaveOrphanSessionAsync(createdSession);
                return null;
            }

            if (!await _relayConnectionHandler.StartServerAndVerifyAsync(cancellationToken, timeoutSecondsOverride))
            {
                await LeaveOrphanSessionAsync(createdSession);
                return null;
            }

            if (cancellationToken.IsCancellationRequested)
            {
                await LeaveOrphanSessionAsync(createdSession);
                return null;
            }

            return createdSession;
        }
        catch (Exception ex)
        {
            ServerConsoleLog.Warn($"Relay dedicated server attempt ({protocol}) failed: {ex.Message}");
            await LeaveOrphanSessionAsync(createdSession);
            return null;
        }
    }

    public async UniTask<List<ISessionInfo>> SearchRoomSessionsAsync()
    {
        if (!EnsureServicesInitialized())
        {
            return new List<ISessionInfo>();
        }

        try
        {
            string currentVersion = SessionPlayerPropertyHelper.GetCurrentAppVersion();
            var queryOptions = new QuerySessionsOptions
            {
                FilterOptions = new List<FilterOption>
                {
                    new FilterOption(
                        SessionPlayerPropertyHelper.AppVersionFilterField,
                        currentVersion,
                        FilterOperation.Equal)
                }
            };
            QuerySessionsResults queryResponse = await MultiplayerService.Instance.QuerySessionsAsync(queryOptions);

            var compatibleSessions = new List<ISessionInfo>();
            if (queryResponse?.Sessions != null)
            {
                for (int i = 0; i < queryResponse.Sessions.Count; i++)
                {
                    var session = queryResponse.Sessions[i];
                    if (SessionPlayerPropertyHelper.IsSessionVersionCompatible(session, currentVersion))
                    {
                        compatibleSessions.Add(session);
                    }
                }
            }
            return compatibleSessions;
        }
        catch (Exception ex)
        {
            Debug.LogError($"[MSM]: ルーム検索失敗: {ex.Message}");
            return new List<ISessionInfo>();
        }
    }

    public async UniTask<bool> JoinRoomSessionAsync(ISessionInfo targetRoom)
    {
        if (targetRoom == null || string.IsNullOrEmpty(targetRoom.Id))
        {
            Debug.LogWarning("[MSM]: 参加対象のルーム情報が不正なため、ルーム参加をスキップしました。");
            return false;
        }
        if (!CanStartConnectionAttempt("ルーム参加")) return false;

        if (!SessionPlayerPropertyHelper.IsSessionVersionCompatible(targetRoom))
        {
            string localVersion = SessionPlayerPropertyHelper.GetCurrentAppVersion();
            string roomVersion = SessionPlayerPropertyHelper.GetSessionAppVersion(targetRoom) ?? "不明";
            Debug.LogWarning($"[MSM]: ビルドバージョンが異なるルームのため、参加をスキップしました (Local={localVersion}, Room={roomVersion})");
            return false;
        }

        // 試合中・ロック中・満員のルームへ途中参加すると、プレイヤーが生成されない／開始同期が崩れるため参加させない
        if (!SessionPlayerPropertyHelper.CanJoinSession(targetRoom))
        {
            Debug.LogWarning("[MSM]: 参加不可状態（試合中・満員・ロック中）のルームのため、参加をスキップしました。");
            return false;
        }

        _isConnecting = true;
        // Relay ではホストとクライアントで異なるプロトコル（DTLS / WSS）を混在可能。
        // TickRate はホスト側のセッションプロパティに同期しつつ、起動時プローブ結果に応じて
        // UDP 不可環境では最初から WSS、可能環境では DTLS 優先 → 失敗時 WSS へ自動フォールバックする。
        uint targetTickRate = SessionPlayerPropertyHelper.GetSessionTickRate(targetRoom);

        try
        {
            var cancellationToken = CreateConnectionAttemptToken();

            if (RelayUdpConnectivityProbe.IsRunning)
            {
                await RelayUdpConnectivityProbe.WaitIfRunningAsync();
                if (cancellationToken.IsCancellationRequested)
                {
                    return false;
                }
            }

            RelayProtocol initialProtocol = RelayUdpConnectivityProbe.PreferWebSockets
                ? RelayProtocol.WSS
                : RelayProtocol.DTLS;
            bool allowWssFallback = initialProtocol != RelayProtocol.WSS;
            ConfigureConnectionAttemptTransport(
                initialProtocol,
                targetTickRate,
                allowWssFallback ? FallbackPrimaryMaxConnectAttempts : (int?)null);

            RelayProtocol activeProtocol = initialProtocol;
            ISession connectedSession = await TryJoinSessionOnceAsync(
                targetRoom.Id,
                activeProtocol,
                allowWssFallback ? FallbackPrimaryTimeoutSeconds : (float?)null,
                cancellationToken);

            if (connectedSession == null && allowWssFallback && !cancellationToken.IsCancellationRequested)
            {
                Debug.LogWarning("[MSM]: DTLS でのルーム参加に失敗したため、WSS へフォールバックして再接続します。");
                activeProtocol = RelayProtocol.WSS;
                _relayConnectionHandler.Shutdown();
                await WaitForNetworkShutdownAsync(cancellationToken);
                if (cancellationToken.IsCancellationRequested) return false;
                _relayConnectionHandler.ConfigureTransport(activeProtocol, targetTickRate);
                connectedSession = await TryJoinSessionOnceAsync(
                    targetRoom.Id,
                    activeProtocol,
                    timeoutSecondsOverride: null,
                    cancellationToken);

                if (connectedSession != null)
                {
                    RelayUdpConnectivityProbe.MarkWebSocketsRequired("クライアント参加フォールバック");
                }
            }

            if (connectedSession == null || cancellationToken.IsCancellationRequested)
            {
                if (connectedSession != null)
                {
                    await LeaveOrphanSessionAsync(connectedSession);
                }
                await LeaveRoomSessionAsync();
                return false;
            }

            _currentSession = connectedSession;
            SubscribeSessionEvents(_currentSession);

            // 接続直後からネットワークイベントを購読し、UGSプロパティ保存中のゲーム開始・切断を取りこぼさないようにする
            CompleteConnectionAttempt($"クライアントとして接続完了 ({activeProtocol}, {targetTickRate}Hz)");

            await SaveRelayConnectedPropertyAsync();

            return _currentSession != null;
        }
        catch (Exception ex)
        {
            Debug.LogError($"[MSM]: ルーム参加失敗: {ex.Message}");
            await LeaveRoomSessionAsync();
            return false;
        }
        finally
        {
            _isConnecting = false;
        }
    }

    private async UniTask<ISession> TryJoinSessionOnceAsync(
        string sessionId,
        RelayProtocol protocol,
        float? timeoutSecondsOverride,
        CancellationToken cancellationToken)
    {
        ISession joinedSession = null;
        try
        {
            var joinOptions = new JoinSessionOptions()
                .WithNetworkOptions(new NetworkOptions { RelayProtocol = protocol });

            joinedSession = await MultiplayerService.Instance.JoinSessionByIdAsync(sessionId, joinOptions);

            if (cancellationToken.IsCancellationRequested)
            {
                await LeaveOrphanSessionAsync(joinedSession);
                return null;
            }

            if (!await _relayConnectionHandler.StartClientAndVerifyAsync(cancellationToken, timeoutSecondsOverride))
            {
                await LeaveOrphanSessionAsync(joinedSession);
                return null;
            }

            if (cancellationToken.IsCancellationRequested)
            {
                await LeaveOrphanSessionAsync(joinedSession);
                return null;
            }

            return joinedSession;
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[MSM]: ルーム参加試行 ({protocol}) に失敗しました: {ex.Message}");
            await LeaveOrphanSessionAsync(joinedSession);
            return null;
        }
    }

    public UniTask LeaveRoomSessionAsync()
    {
        if (_isLeaving && _leaveTask.HasValue)
        {
            return _leaveTask.Value;
        }

        _isLeaving = true;
        var task = LeaveRoomSessionCoreAsync().Preserve();
        _leaveTask = task;
        return task;
    }

    private async UniTask LeaveRoomSessionCoreAsync()
    {
        _isLeavingIntentionally = true;
        _isSessionConnected = false;
        CancelPendingConnectionAttempt();

        try
        {
            _onSessionLeaving?.Invoke();

            if (_currentSession != null)
            {
                UnsubscribeSessionEvents(_currentSession);
                try
                {
                    // 通信断などでAPIが応答しない場合に退出処理（およびエラーダイアログ表示）が無期限に停止しないようタイムアウトを設ける
                    await _currentSession.LeaveAsync().AsUniTask().Timeout(LeaveTimeout, DelayType.Realtime);
                }
                catch (Exception sessionEx)
                {
                    Debug.LogWarning($"[MSM]: セッション退出APIで例外が発生しました (クリーンアップを継続します): {sessionEx.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            Debug.LogError($"[MSM]: ルーム退出処理でエラーが発生しました: {ex.Message}");
        }
        finally
        {
            _currentSession = null;
            _relayConnectionHandler.Shutdown();
            GameModeRuntimeContext.ResetToDefault();
            _isLeavingIntentionally = false;
            _isLeaving = false;
            _leaveTask = null;
        }
    }

    public async UniTask SetReadyStatusAsync(bool isReady)
    {
        if (_currentSession?.CurrentPlayer == null)
        {
            Debug.LogError("[MSM]: セッションまたはプレイヤーが存在しません");
            return;
        }

        try
        {
            var properties = SessionPlayerPropertyHelper.CreateReadyProperties(isReady);
            await SaveCurrentPlayerPropertiesAsync(properties);
        }
        catch (Exception ex)
        {
            Debug.LogError($"[MSM]: 準備状態の更新に失敗しました: {ex.Message}");
        }
    }

    public async UniTask UpdatePlayerNameAsync(string playerName)
    {
        if (_currentSession?.CurrentPlayer == null) return;

        try
        {
            var properties = SessionPlayerPropertyHelper.CreatePlayerNameProperties(playerName);
            await SaveCurrentPlayerPropertiesAsync(properties);
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[MSM]: プレイヤー名のセッション反映に失敗しました: {ex.Message}");
        }
    }

    public async UniTask UpdatePlayerSkinIdAsync(int skinId)
    {
        if (_currentSession?.CurrentPlayer == null) return;

        try
        {
            var properties = SessionPlayerPropertyHelper.CreateSkinIdProperties(skinId);
            await SaveCurrentPlayerPropertiesAsync(properties);
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[MSM]: スキンIDのセッション反映に失敗しました: {ex.Message}");
        }
    }

    private bool EnsureServicesInitialized()
    {
        if (_servicesInitializer.IsInitialized) return true;
        Debug.LogError("[MSM]: Servicesが初期化されていません");
        return false;
    }

    private CancellationToken CreateConnectionAttemptToken()
    {
        CancelPendingConnectionAttempt();
        _connectionCts = new CancellationTokenSource();
        _isSessionConnected = false;
        _isLeavingIntentionally = false;
        return _connectionCts.Token;
    }

    private void ConfigureConnectionAttemptTransport(
        RelayProtocol protocol,
        uint tickRate = RelayConnectionHandler.DefaultTickRate,
        int? maxConnectAttemptsOverride = null)
    {
        _relayConnectionHandler.ConfigureTransport(protocol, tickRate, maxConnectAttemptsOverride);
    }

    private CancellationToken BeginConnectionAttempt(
        RelayProtocol protocol,
        uint tickRate = RelayConnectionHandler.DefaultTickRate,
        int? maxConnectAttemptsOverride = null)
    {
        var token = CreateConnectionAttemptToken();
        ConfigureConnectionAttemptTransport(protocol, tickRate, maxConnectAttemptsOverride);
        return token;
    }

    private static async UniTask WaitForNetworkShutdownAsync(CancellationToken cancellationToken)
    {
        float deadline = Time.realtimeSinceStartup + 1.5f;
        var nm = Unity.Netcode.NetworkManager.Singleton;
        while (nm != null && nm.ShutdownInProgress && Time.realtimeSinceStartup < deadline)
        {
            bool cancelled = await UniTask.Yield(PlayerLoopTiming.Update, cancellationToken).SuppressCancellationThrow();
            if (cancelled) return;
            nm = Unity.Netcode.NetworkManager.Singleton;
        }
        if (!cancellationToken.IsCancellationRequested)
        {
            await UniTask.Yield(PlayerLoopTiming.Update, cancellationToken).SuppressCancellationThrow();
        }
    }

    private void CompleteConnectionAttempt(string logMessage)
    {
        _isSessionConnected = true;
        GameModeRuntimeContext.SyncFromSession(_currentSession);
        _onSessionConnected?.Invoke();
        Debug.Log($"[MSM]: {logMessage}");
    }

    private void CancelPendingConnectionAttempt()
    {
        if (_connectionCts == null) return;
        _connectionCts.Cancel();
        _connectionCts.Dispose();
        _connectionCts = null;
    }

    private async UniTask SaveRelayConnectedPropertyAsync()
    {
        var initialProps = SessionPlayerPropertyHelper.CreateInitialConnectedPlayerProperties(
            PlayerProfileStore.PlayerName,
            PlayerSkinSync.LocalPlayerSkinId);
        await SaveCurrentPlayerPropertiesAsync(initialProps);
    }

    /// <summary>
    /// 接続処理がキャンセルされた後に作成・参加が完了してしまったセッションから退出し、NGOも停止する
    /// </summary>
    private async UniTask LeaveOrphanSessionAsync(ISession orphanSession)
    {
        Debug.LogWarning("[MSM]: 接続処理がキャンセルされたため、作成・参加済みのセッションから退出します。");
        try
        {
            if (orphanSession != null)
            {
                await orphanSession.LeaveAsync().AsUniTask().Timeout(LeaveTimeout, DelayType.Realtime);
            }
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[MSM]: 孤立セッションの退出に失敗しました: {ex.Message}");
        }
        finally
        {
            if (_currentSession == null)
            {
                _relayConnectionHandler.Shutdown();
            }
        }
    }

    public async UniTask UpdateSessionGameStatusAsync(bool isInGame)
    {
        if (_currentSession == null || !_currentSession.IsHost) return;

        try
        {
            var hostSession = _currentSession.AsHost();
            var value = isInGame
                ? SessionPlayerPropertyHelper.GameStatusInGameValue
                : SessionPlayerPropertyHelper.GameStatusWaitingValue;
            hostSession.SetProperty(
                SessionPlayerPropertyHelper.GameStatusPropertyKey,
                new SessionProperty(value, VisibilityPropertyOptions.Public));
            // 試合中は新規参加をロックし、途中参加によるプレイヤー未生成・開始同期崩れを防止する
            hostSession.IsLocked = isInGame;
            await hostSession.SavePropertiesAsync();
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[MSM]: ゲーム状態の更新に失敗しました: {ex.Message}");
        }
    }

    public async UniTask UpdateSessionGameModeAsync(string gameModeId)
    {
        if (_currentSession == null || !_currentSession.IsHost) return;

        try
        {
            var mode = GameModeCatalogSO.Instance.GetModeById(gameModeId);
            string resolvedId = mode != null ? mode.ModeId : GameModeCatalogSO.DefaultWaveModeId;

            GameModeRuntimeContext.SetActiveMode(resolvedId);

            var hostSession = _currentSession.AsHost();
            hostSession.SetProperty(
                SessionPlayerPropertyHelper.GameModeIdPropertyKey,
                new SessionProperty(resolvedId, VisibilityPropertyOptions.Public));
            await hostSession.SavePropertiesAsync();
            OnSessionChanged?.Invoke();
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[MSM]: ゲームモードの更新に失敗しました: {ex.Message}");
        }
    }

    public async UniTask UpdateSessionFriendlyFireAsync(bool enabled)
    {
        if (_currentSession == null || !_currentSession.IsHost) return;

        try
        {
            GameModeRuntimeContext.SetFriendlyFireEnabled(enabled);

            var hostSession = _currentSession.AsHost();
            hostSession.SetProperty(
                SessionPlayerPropertyHelper.FriendlyFirePropertyKey,
                SessionPlayerPropertyHelper.CreateFriendlyFireProperty(enabled));
            await hostSession.SavePropertiesAsync();
            OnSessionChanged?.Invoke();
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[MSM]: フレンドリーファイア設定の更新に失敗しました: {ex.Message}");
        }
    }

    private async UniTask SaveCurrentPlayerPropertiesAsync(Dictionary<string, PlayerProperty> properties)
    {
        if (_currentSession?.CurrentPlayer == null) return;
        _currentSession.CurrentPlayer.SetProperties(properties);
        await _currentSession.SaveCurrentPlayerDataAsync();
    }

    private void SubscribeSessionEvents(ISession session)
    {
        if (session == null) return;
        UnsubscribeSessionEvents(session);
        session.Changed += HandleSessionChanged;
        session.Deleted += HandleSessionDeleted;
        session.RemovedFromSession += HandleRemovedFromSession;
    }

    private void UnsubscribeSessionEvents(ISession session)
    {
        if (session == null) return;
        session.Changed -= HandleSessionChanged;
        session.Deleted -= HandleSessionDeleted;
        session.RemovedFromSession -= HandleRemovedFromSession;
    }

    private void HandleSessionChanged()
    {
        if (_currentSession != null)
        {
            GameModeRuntimeContext.SyncFromSession(_currentSession);
        }

        OnSessionChanged?.Invoke();

        // クライアント側でセッションからホストがいなくなった場合を検知
        if (_isSessionConnected && !_isLeavingIntentionally && _currentSession != null && !_currentSession.IsHost)
        {
            var hostId = _currentSession.Host;
            if (string.IsNullOrEmpty(hostId) || _currentSession.GetPlayer(hostId) == null)
            {
                Debug.LogWarning("[MSM]: セッションからホストが退出したことを検知しました。");
                NotifyUnexpectedDisconnect();
            }
        }
    }

    private void HandleSessionDeleted()
    {
        if (_isSessionConnected && !_isLeavingIntentionally)
        {
            Debug.LogWarning("[MSM]: セッションが削除されたことを検知しました。");
            NotifyUnexpectedDisconnect();
        }
    }

    private void HandleRemovedFromSession()
    {
        if (_isSessionConnected && !_isLeavingIntentionally)
        {
            Debug.LogWarning("[MSM]: セッションから切断・除外されたことを検知しました。");
            NotifyUnexpectedDisconnect();
        }
    }

    private void NotifyUnexpectedDisconnect()
    {
        if (!_isSessionConnected || _isLeavingIntentionally) return;
        _isSessionConnected = false;
        _onUnexpectedDisconnect?.Invoke();
    }
}
