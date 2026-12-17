using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Dedicated Server（直接接続・Unity Lobby 不在）環境で、接続中クライアントの参加者一覧・
/// 準備完了（Ready）状態・ゲームモード・全員 Ready 時のカウントダウン開始を同期する軽量マネージャ。
/// </summary>
[DisallowMultipleComponent]
public class DirectLobbyReadySync : MonoBehaviour
{
    public struct DirectLobbyMember
    {
        public ulong ClientId;
        public string PlayerName;
        public int SkinId;
        public bool IsReady;
    }

    private sealed class ServerMemberState
    {
        public string PlayerName;
        public int SkinId;
        public bool IsReady;
    }

    private const string MsgReadyToggleC2S = "DirectReady_Toggle_v1";
    private const string MsgProfileUpdateC2S = "DirectReady_Profile_v1";
    private const string MsgReadySnapshotS2C = "DirectReady_Snap_v2";
    private const float DefaultCountdownSeconds = 3.0f;
    private const float CountdownBroadcastInterval = 0.25f;
    private const int DefaultMaxPlayers = 8;

    private static DirectLobbyReadySync s_instance;
    private static readonly List<DirectLobbyMember> s_clientMembers = new List<DirectLobbyMember>(8);

    // サーバー側管理状態
    private readonly Dictionary<ulong, ServerMemberState> _serverMembers = new Dictionary<ulong, ServerMemberState>(8);
    private readonly List<ulong> _serverMemberIdSortBuffer = new List<ulong>(8);
    private readonly List<ulong> _nonHostClientIdsScratch = new List<ulong>(8);
    private bool _serverWaitingEnabled = false;
    private int _serverMinPlayers = 1;
    private int _serverMaxPlayers = DefaultMaxPlayers;
    private string _serverGameModeId = GameModeCatalogSO.DefaultWaveModeId;
    private string _serverRoomName = "Dedicated Server";
    private float _serverCountdownDuration = DefaultCountdownSeconds;
    private float _serverCountdownRemaining = -1f;
    private float _nextCountdownBroadcastTime = 0f;
    private int _lastLoggedSecond = -1;
    private Action _onCountdownCompletedServer;

    // クライアント側受信キャッシュ
    public static bool IsDirectReadyActive { get; private set; }
    public static bool IsLocalReady { get; private set; }
    public static int ReadyCount { get; private set; }
    public static int TotalCount { get; private set; }
    public static int MaxPlayers { get; private set; } = DefaultMaxPlayers;
    public static string GameModeId { get; private set; } = GameModeCatalogSO.DefaultWaveModeId;
    public static string RoomName { get; private set; } = "Dedicated Server";
    public static float CountdownSeconds { get; private set; } = -1f;
    public static float CountdownDurationSeconds { get; private set; } = DefaultCountdownSeconds;
    public static IReadOnlyList<DirectLobbyMember> Members => s_clientMembers;

    /// <summary>
    /// クライアント側で参加者一覧・Ready 状態・カウントダウンが更新されたときに発火（UI バインド用）。
    /// </summary>
    public static event Action OnReadyStateChanged;

    private NetworkManager _registeredNm;
    private bool _handlersRegistered = false;
    private bool _sentProfileForCurrentSession = false;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatic()
    {
        s_instance = null;
        ResetClientState();
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void AutoInitialize()
    {
        EnsureInstance();
    }

    public static DirectLobbyReadySync EnsureInstance()
    {
        if (s_instance != null) return s_instance;
        var existing = FindAnyObjectByType<DirectLobbyReadySync>();
        if (existing != null)
        {
            s_instance = existing;
            return s_instance;
        }

        var go = new GameObject("[DirectLobbyReadySync]");
        s_instance = go.AddComponent<DirectLobbyReadySync>();
        DontDestroyOnLoad(go);
        return s_instance;
    }

    private void Awake()
    {
        if (s_instance != null && s_instance != this)
        {
            Destroy(gameObject);
            return;
        }
        s_instance = this;
        if (transform.parent == null)
        {
            DontDestroyOnLoad(gameObject);
        }

        PlayerProfileStore.OnProfileChanged -= HandleLocalProfileChanged;
        PlayerProfileStore.OnProfileChanged += HandleLocalProfileChanged;
        PlayerSkinSync.OnLocalPlayerSkinChanged -= HandleLocalSkinChanged;
        PlayerSkinSync.OnLocalPlayerSkinChanged += HandleLocalSkinChanged;
    }

    private void OnDestroy()
    {
        PlayerProfileStore.OnProfileChanged -= HandleLocalProfileChanged;
        PlayerSkinSync.OnLocalPlayerSkinChanged -= HandleLocalSkinChanged;
        UnregisterHandlers();
        if (s_instance == this)
        {
            s_instance = null;
        }
    }

    /// <summary>
    /// サーバー側：全員 Ready → カウントダウン開始の待機モードを有効化する。
    /// </summary>
    public static void BeginServerReadyWaiting(
        int minPlayers,
        float countdownSeconds,
        Action onCountdownCompleted,
        string gameModeId = null,
        int maxPlayers = DefaultMaxPlayers,
        string roomName = null)
    {
        var inst = EnsureInstance();
        inst._serverWaitingEnabled = true;
        inst._serverMinPlayers = Mathf.Max(1, minPlayers);
        inst._serverMaxPlayers = Mathf.Clamp(maxPlayers, 1, 32);
        inst._serverGameModeId = string.IsNullOrWhiteSpace(gameModeId) ? GameModeCatalogSO.DefaultWaveModeId : gameModeId.Trim();
        inst._serverRoomName = string.IsNullOrWhiteSpace(roomName) ? "Dedicated Server" : roomName.Trim();
        inst._serverCountdownDuration = Mathf.Max(0.5f, countdownSeconds);
        inst._onCountdownCompletedServer = onCountdownCompleted;
        inst._serverCountdownRemaining = -1f;
        inst._lastLoggedSecond = -1;
        inst._serverMembers.Clear();

        var nm = NetworkManager.Singleton;
        if (nm != null && nm.IsServer)
        {
            inst.EnsureHandlersRegistered(nm);
            foreach (ulong id in nm.ConnectedClientsIds)
            {
                if (nm.IsHost && id == nm.LocalClientId) continue;
                inst._serverMembers[id] = CreateDefaultMemberState(id);
            }
            inst.BroadcastSnapshotFromServer(nm);
        }
    }

    /// <summary>
    /// サーバー側：マッチ開始時などに Ready 待機モードを終了する。
    /// </summary>
    public static void StopServerReadyWaiting()
    {
        if (s_instance == null) return;
        s_instance._serverWaitingEnabled = false;
        s_instance._serverCountdownRemaining = -1f;
        s_instance._serverMembers.Clear();

        var nm = NetworkManager.Singleton;
        if (nm != null && nm.IsServer && nm.IsListening)
        {
            s_instance.BroadcastInactiveFromServer(nm);
        }
    }

    /// <summary>
    /// サーバー側：現在の Ready 状況文字列を取得する（status コマンド用）。
    /// </summary>
    public static string GetServerReadySummary()
    {
        if (s_instance == null || !s_instance._serverWaitingEnabled) return "Inactive";
        s_instance.GetServerReadyCounts(out int ready, out int total);
        return s_instance._serverCountdownRemaining >= 0f
            ? $"{ready}/{total} (Start in {s_instance._serverCountdownRemaining:F1}s)"
            : $"{ready}/{total}";
    }

    /// <summary>
    /// クライアント側：自身の準備完了状態をトグル要求する。
    /// </summary>
    public static void ToggleLocalReadyClient()
    {
        var nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsListening || nm.IsServer || nm.CustomMessagingManager == null) return;
        if (!IsDirectReadyActive) return;

        using var writer = new FastBufferWriter(4, Allocator.Temp);
        writer.WriteValueSafe((byte)(IsLocalReady ? 0 : 1));
        nm.CustomMessagingManager.SendNamedMessage(
            MsgReadyToggleC2S,
            NetworkManager.ServerClientId,
            writer,
            NetworkDelivery.ReliableSequenced);
    }

    /// <summary>
    /// クライアント側：自身のプレイヤー名とスキンIDをサーバーへ送信する。
    /// </summary>
    public static void SendLocalProfileToServer()
    {
        var nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsListening || nm.IsServer || nm.CustomMessagingManager == null) return;
        if (!IsDirectReadyActive) return;

        string playerName = PlayerProfileStore.PlayerName;
        if (string.IsNullOrWhiteSpace(playerName)) playerName = "Player";
        if (playerName.Length > 32) playerName = playerName.Substring(0, 32);
        int skinId = PlayerSkinSync.LocalPlayerSkinId;

        using var writer = new FastBufferWriter(128, Allocator.Temp, 512);
        writer.WriteValueSafe(playerName);
        writer.WriteValueSafe(skinId);
        nm.CustomMessagingManager.SendNamedMessage(
            MsgProfileUpdateC2S,
            NetworkManager.ServerClientId,
            writer,
            NetworkDelivery.ReliableSequenced);
    }

    private void HandleLocalProfileChanged(PlayerProfile _)
    {
        if (IsDirectReadyActive)
        {
            SendLocalProfileToServer();
        }
    }

    private void HandleLocalSkinChanged(int _)
    {
        if (IsDirectReadyActive)
        {
            SendLocalProfileToServer();
        }
    }

    private void Update()
    {
        var nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsListening)
        {
            if (_handlersRegistered)
            {
                UnregisterHandlers();
            }
            if (IsDirectReadyActive)
            {
                ResetClientState();
                OnReadyStateChanged?.Invoke();
            }
            _sentProfileForCurrentSession = false;
            _serverWaitingEnabled = false;
            _serverCountdownRemaining = -1f;
            _serverMembers.Clear();
            return;
        }

        EnsureHandlersRegistered(nm);

        if (!nm.IsServer || !_serverWaitingEnabled) return;

        if (_serverCountdownRemaining >= 0f)
        {
            _serverCountdownRemaining -= Time.unscaledDeltaTime;
            int ceilSec = Mathf.CeilToInt(Mathf.Max(0f, _serverCountdownRemaining));
            if (ceilSec != _lastLoggedSecond && ceilSec > 0)
            {
                _lastLoggedSecond = ceilSec;
                ServerConsoleLog.Info($"All players ready! Starting in {ceilSec}...");
            }

            if (Time.unscaledTime >= _nextCountdownBroadcastTime)
            {
                _nextCountdownBroadcastTime = Time.unscaledTime + CountdownBroadcastInterval;
                BroadcastSnapshotFromServer(nm);
            }

            if (_serverCountdownRemaining <= 0f)
            {
                _serverCountdownRemaining = -1f;
                _serverWaitingEnabled = false;
                BroadcastInactiveFromServer(nm);
                ServerConsoleLog.Info("Countdown finished. Starting match!");
                _onCountdownCompletedServer?.Invoke();
            }
        }
    }

    private static ServerMemberState CreateDefaultMemberState(ulong clientId)
    {
        ulong effectiveSlot = clientId > 0 ? clientId - 1UL : 0UL;
        return new ServerMemberState
        {
            PlayerName = $"Player #{clientId}",
            SkinId = (int)(effectiveSlot % 8UL),
            IsReady = false
        };
    }

    private void HandleClientConnectedServer(ulong clientId)
    {
        var nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsServer || !_serverWaitingEnabled) return;
        if (nm.IsHost && clientId == nm.LocalClientId) return;

        _serverMembers[clientId] = CreateDefaultMemberState(clientId);
        CancelCountdownServer("Countdown cancelled (new player joined).");
        BroadcastSnapshotFromServer(nm);
    }

    private void HandleClientDisconnectedServer(ulong clientId)
    {
        var nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsServer || !_serverWaitingEnabled) return;

        if (_serverMembers.Remove(clientId))
        {
            EvaluateAllReadyServer(nm);
            BroadcastSnapshotFromServer(nm);
        }
    }

    private void OnReceiveReadyToggleServer(ulong senderClientId, FastBufferReader reader)
    {
        var nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsServer || !_serverWaitingEnabled) return;
        if (!reader.TryBeginRead(1)) return;

        reader.ReadValueSafe(out byte wantReady);
        bool nextReady = wantReady != 0;
        if (!_serverMembers.TryGetValue(senderClientId, out var state))
        {
            state = CreateDefaultMemberState(senderClientId);
            _serverMembers[senderClientId] = state;
        }
        state.IsReady = nextReady;

        GetServerReadyCounts(out int ready, out int total);
        ServerConsoleLog.Info($"ClientId={senderClientId} Ready={nextReady} ({ready}/{total})");

        EvaluateAllReadyServer(nm);
        BroadcastSnapshotFromServer(nm);
    }

    private void OnReceiveProfileUpdateServer(ulong senderClientId, FastBufferReader reader)
    {
        var nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsServer || !_serverWaitingEnabled) return;

        string playerName;
        int skinId;
        try
        {
            reader.ReadValueSafe(out playerName);
            reader.ReadValueSafe(out skinId);
        }
        catch
        {
            return;
        }

        if (!_serverMembers.TryGetValue(senderClientId, out var state))
        {
            state = CreateDefaultMemberState(senderClientId);
            _serverMembers[senderClientId] = state;
        }

        if (!string.IsNullOrWhiteSpace(playerName))
        {
            playerName = playerName.Trim();
            if (playerName.Length > 32) playerName = playerName.Substring(0, 32);
            state.PlayerName = playerName;
        }
        state.SkinId = Mathf.Max(0, skinId);

        BroadcastSnapshotFromServer(nm);
    }

    private void EvaluateAllReadyServer(NetworkManager nm)
    {
        GetServerReadyCounts(out int ready, out int total);
        bool allReady = total >= _serverMinPlayers && ready == total;

        if (allReady)
        {
            if (_serverCountdownRemaining < 0f)
            {
                _serverCountdownRemaining = _serverCountdownDuration;
                _lastLoggedSecond = -1;
                _nextCountdownBroadcastTime = 0f;
            }
        }
        else if (_serverCountdownRemaining >= 0f)
        {
            CancelCountdownServer("Countdown cancelled (player unready).");
        }
    }

    private void CancelCountdownServer(string reason)
    {
        if (_serverCountdownRemaining >= 0f)
        {
            _serverCountdownRemaining = -1f;
            _lastLoggedSecond = -1;
            ServerConsoleLog.Info(reason);
        }
    }

    private void GetServerReadyCounts(out int ready, out int total)
    {
        ready = 0;
        total = _serverMembers.Count;
        foreach (var kv in _serverMembers)
        {
            if (kv.Value.IsReady) ready++;
        }
    }

    private void BroadcastSnapshotFromServer(NetworkManager nm)
    {
        if (nm == null || !nm.IsServer || nm.CustomMessagingManager == null) return;

        GetServerReadyCounts(out int ready, out int total);
        short countdownDeci = _serverCountdownRemaining >= 0f
            ? (short)Mathf.Clamp(Mathf.RoundToInt(_serverCountdownRemaining * 10f), 0, short.MaxValue)
            : (short)-1;
        short countdownDurationDeci = (short)Mathf.Clamp(Mathf.RoundToInt(_serverCountdownDuration * 10f), 5, short.MaxValue);

        _serverMemberIdSortBuffer.Clear();
        foreach (var key in _serverMembers.Keys)
        {
            _serverMemberIdSortBuffer.Add(key);
        }
        _serverMemberIdSortBuffer.Sort();

        var ids = nm.ConnectedClientsIds;
        bool isHost = nm.IsHost;
        ulong localId = nm.LocalClientId;
        _nonHostClientIdsScratch.Clear();
        for (int i = 0; i < ids.Count; i++)
        {
            ulong clientId = ids[i];
            if (isHost && clientId == localId) continue;
            _nonHostClientIdsScratch.Add(clientId);
        }
        if (_nonHostClientIdsScratch.Count == 0) return;

        // 全員共通のスナップショットを1回だけシリアライズして一括送信する（各クライアント側で自分の ClientId から IsLocalReady を算出）
        using var writer = new FastBufferWriter(512, Allocator.Temp, 4096);
        writer.WriteValueSafe((byte)1); // active
        writer.WriteValueSafe((byte)Mathf.Min(ready, 255));
        writer.WriteValueSafe((byte)Mathf.Min(total, 255));
        writer.WriteValueSafe((byte)Mathf.Clamp(_serverMaxPlayers, 1, 255));
        writer.WriteValueSafe(countdownDeci);
        writer.WriteValueSafe(countdownDurationDeci);
        writer.WriteValueSafe(_serverGameModeId ?? GameModeCatalogSO.DefaultWaveModeId);
        writer.WriteValueSafe(_serverRoomName ?? "Dedicated Server");

        int memberCount = Mathf.Min(_serverMemberIdSortBuffer.Count, 32);
        writer.WriteValueSafe((byte)memberCount);
        for (int m = 0; m < memberCount; m++)
        {
            ulong memberId = _serverMemberIdSortBuffer[m];
            var memberState = _serverMembers[memberId];
            writer.WriteValueSafe(memberId);
            writer.WriteValueSafe(memberState.PlayerName ?? $"Player #{memberId}");
            writer.WriteValueSafe(memberState.SkinId);
            writer.WriteValueSafe((byte)(memberState.IsReady ? 1 : 0));
        }

        nm.CustomMessagingManager.SendNamedMessage(
            MsgReadySnapshotS2C,
            _nonHostClientIdsScratch,
            writer,
            NetworkDelivery.ReliableFragmentedSequenced);
    }

    private void BroadcastInactiveFromServer(NetworkManager nm)
    {
        if (nm == null || !nm.IsServer || nm.CustomMessagingManager == null) return;

        var ids = nm.ConnectedClientsIds;
        bool isHost = nm.IsHost;
        ulong localId = nm.LocalClientId;
        _nonHostClientIdsScratch.Clear();
        for (int i = 0; i < ids.Count; i++)
        {
            ulong clientId = ids[i];
            if (isHost && clientId == localId) continue;
            _nonHostClientIdsScratch.Add(clientId);
        }
        if (_nonHostClientIdsScratch.Count == 0) return;

        using var writer = new FastBufferWriter(16, Allocator.Temp);
        writer.WriteValueSafe((byte)0); // inactive

        nm.CustomMessagingManager.SendNamedMessage(
            MsgReadySnapshotS2C,
            _nonHostClientIdsScratch,
            writer,
            NetworkDelivery.ReliableFragmentedSequenced);
    }

    private void OnReceiveReadySnapshotClient(ulong senderClientId, FastBufferReader reader)
    {
        var nm = NetworkManager.Singleton;
        if (nm == null || nm.IsServer || senderClientId != NetworkManager.ServerClientId) return;
        if (!reader.TryBeginRead(1)) return;

        reader.ReadValueSafe(out byte active);
        if (active == 0)
        {
            ResetClientState();
            _sentProfileForCurrentSession = false;
            OnReadyStateChanged?.Invoke();
            return;
        }

        try
        {
            reader.ReadValueSafe(out byte ready);
            reader.ReadValueSafe(out byte total);
            reader.ReadValueSafe(out byte maxPlayers);
            reader.ReadValueSafe(out short countdownDeci);
            reader.ReadValueSafe(out short countdownDurationDeci);
            reader.ReadValueSafe(out string gameModeId);
            reader.ReadValueSafe(out string roomName);
            reader.ReadValueSafe(out byte memberCount);

            ulong localClientId = nm.LocalClientId;
            bool localReady = false;
            s_clientMembers.Clear();
            for (int i = 0; i < memberCount; i++)
            {
                reader.ReadValueSafe(out ulong memberId);
                reader.ReadValueSafe(out string playerName);
                reader.ReadValueSafe(out int skinId);
                reader.ReadValueSafe(out byte isReadyByte);

                bool isReady = isReadyByte != 0;
                if (memberId == localClientId)
                {
                    localReady = isReady;
                }

                s_clientMembers.Add(new DirectLobbyMember
                {
                    ClientId = memberId,
                    PlayerName = playerName,
                    SkinId = skinId,
                    IsReady = isReady
                });
            }

            IsDirectReadyActive = true;
            ReadyCount = ready;
            TotalCount = total;
            MaxPlayers = Mathf.Max(1, maxPlayers);
            CountdownSeconds = countdownDeci >= 0 ? countdownDeci * 0.1f : -1f;
            CountdownDurationSeconds = Mathf.Max(0.5f, countdownDurationDeci * 0.1f);
            IsLocalReady = localReady;
            GameModeId = string.IsNullOrWhiteSpace(gameModeId) ? GameModeCatalogSO.DefaultWaveModeId : gameModeId;
            RoomName = string.IsNullOrWhiteSpace(roomName) ? "Dedicated Server" : roomName;
        }
        catch
        {
            return;
        }

        if (!_sentProfileForCurrentSession)
        {
            _sentProfileForCurrentSession = true;
            SendLocalProfileToServer();
        }

        OnReadyStateChanged?.Invoke();
    }

    private static void ResetClientState()
    {
        IsDirectReadyActive = false;
        IsLocalReady = false;
        ReadyCount = 0;
        TotalCount = 0;
        MaxPlayers = DefaultMaxPlayers;
        GameModeId = GameModeCatalogSO.DefaultWaveModeId;
        RoomName = "Dedicated Server";
        CountdownSeconds = -1f;
        CountdownDurationSeconds = DefaultCountdownSeconds;
        s_clientMembers.Clear();
    }

    private void EnsureHandlersRegistered(NetworkManager nm)
    {
        if (nm == null || nm.CustomMessagingManager == null) return;
        if (_registeredNm != nm) _handlersRegistered = false;
        if (_handlersRegistered) return;

        try
        {
            var cmm = nm.CustomMessagingManager;
            cmm.UnregisterNamedMessageHandler(MsgReadyToggleC2S);
            cmm.UnregisterNamedMessageHandler(MsgProfileUpdateC2S);
            cmm.UnregisterNamedMessageHandler(MsgReadySnapshotS2C);
            cmm.RegisterNamedMessageHandler(MsgReadyToggleC2S, OnReceiveReadyToggleServer);
            cmm.RegisterNamedMessageHandler(MsgProfileUpdateC2S, OnReceiveProfileUpdateServer);
            cmm.RegisterNamedMessageHandler(MsgReadySnapshotS2C, OnReceiveReadySnapshotClient);

            nm.OnClientConnectedCallback -= HandleClientConnectedServer;
            nm.OnClientConnectedCallback += HandleClientConnectedServer;
            nm.OnClientDisconnectCallback -= HandleClientDisconnectedServer;
            nm.OnClientDisconnectCallback += HandleClientDisconnectedServer;

            _registeredNm = nm;
            _handlersRegistered = true;
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[DirectReady] ハンドラ登録待機中: {ex.Message}");
        }
    }

    private void UnregisterHandlers()
    {
        var nm = _registeredNm != null ? _registeredNm : NetworkManager.Singleton;
        if (nm != null && _handlersRegistered)
        {
            try
            {
                if (nm.CustomMessagingManager != null)
                {
                    nm.CustomMessagingManager.UnregisterNamedMessageHandler(MsgReadyToggleC2S);
                    nm.CustomMessagingManager.UnregisterNamedMessageHandler(MsgProfileUpdateC2S);
                    nm.CustomMessagingManager.UnregisterNamedMessageHandler(MsgReadySnapshotS2C);
                }
                nm.OnClientConnectedCallback -= HandleClientConnectedServer;
                nm.OnClientDisconnectCallback -= HandleClientDisconnectedServer;
            }
            catch
            {
                // 終了時例外は無視
            }
        }
        _handlersRegistered = false;
        _registeredNm = null;
    }
}
