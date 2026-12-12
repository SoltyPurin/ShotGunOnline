using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Dedicated Server（直接接続・Unity Lobby 不在）環境で、接続中クライアントの準備完了（Ready）状態と
/// 全員 Ready 時の 3 秒カウントダウン開始を同期する軽量マネージャ。
/// </summary>
[DisallowMultipleComponent]
public class DirectLobbyReadySync : MonoBehaviour
{
    private const string MsgReadyToggleC2S = "DirectReady_Toggle_v1";
    private const string MsgReadySnapshotS2C = "DirectReady_Snap_v1";
    private const float DefaultCountdownSeconds = 3.0f;
    private const float CountdownBroadcastInterval = 0.25f;

    private static DirectLobbyReadySync s_instance;

    // サーバー側管理状態
    private readonly Dictionary<ulong, bool> _serverReadyMap = new Dictionary<ulong, bool>(8);
    private bool _serverWaitingEnabled = false;
    private int _serverMinPlayers = 1;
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
    public static float CountdownSeconds { get; private set; } = -1f;

    /// <summary>
    /// クライアント側で Ready 人数・自身の Ready 状態・カウントダウンが更新されたときに発火（UI バインド用）。
    /// </summary>
    public static event Action OnReadyStateChanged;

    private NetworkManager _registeredNm;
    private bool _handlersRegistered = false;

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
    }

    private void OnDestroy()
    {
        UnregisterHandlers();
        if (s_instance == this)
        {
            s_instance = null;
        }
    }

    /// <summary>
    /// サーバー側：全員 Ready → カウントダウン開始の待機モードを有効化する。
    /// </summary>
    public static void BeginServerReadyWaiting(int minPlayers, float countdownSeconds, Action onCountdownCompleted)
    {
        var inst = EnsureInstance();
        inst._serverWaitingEnabled = true;
        inst._serverMinPlayers = Mathf.Max(1, minPlayers);
        inst._serverCountdownDuration = Mathf.Max(0.5f, countdownSeconds);
        inst._onCountdownCompletedServer = onCountdownCompleted;
        inst._serverCountdownRemaining = -1f;
        inst._lastLoggedSecond = -1;
        inst._serverReadyMap.Clear();

        var nm = NetworkManager.Singleton;
        if (nm != null && nm.IsServer)
        {
            inst.EnsureHandlersRegistered(nm);
            foreach (ulong id in nm.ConnectedClientsIds)
            {
                if (nm.IsHost && id == nm.LocalClientId) continue;
                inst._serverReadyMap[id] = false;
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
        s_instance._serverReadyMap.Clear();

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
        int ready = 0;
        int total = s_instance._serverReadyMap.Count;
        foreach (var kv in s_instance._serverReadyMap)
        {
            if (kv.Value) ready++;
        }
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
            _serverWaitingEnabled = false;
            _serverCountdownRemaining = -1f;
            _serverReadyMap.Clear();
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
                Debug.Log($"[DirectReady] 全員準備完了！開始まで {ceilSec} 秒...");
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
                Debug.Log("[DirectReady] カウントダウン完了。ゲームを開始します！");
                _onCountdownCompletedServer?.Invoke();
            }
        }
    }

    private void HandleClientConnectedServer(ulong clientId)
    {
        var nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsServer || !_serverWaitingEnabled) return;
        if (nm.IsHost && clientId == nm.LocalClientId) return;

        _serverReadyMap[clientId] = false;
        CancelCountdownServer("新規プレイヤー接続のためカウントダウンを中断しました。");
        BroadcastSnapshotFromServer(nm);
    }

    private void HandleClientDisconnectedServer(ulong clientId)
    {
        var nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsServer || !_serverWaitingEnabled) return;

        if (_serverReadyMap.Remove(clientId))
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
        _serverReadyMap[senderClientId] = nextReady;

        GetServerReadyCounts(out int ready, out int total);
        Debug.Log($"[DirectReady] ClientId={senderClientId} Ready={nextReady} ({ready}/{total})");

        EvaluateAllReadyServer(nm);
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
            CancelCountdownServer("準備完了が解除されたためカウントダウンをキャンセルしました。");
        }
    }

    private void CancelCountdownServer(string reason)
    {
        if (_serverCountdownRemaining >= 0f)
        {
            _serverCountdownRemaining = -1f;
            _lastLoggedSecond = -1;
            Debug.Log($"[DirectReady] {reason}");
        }
    }

    private void GetServerReadyCounts(out int ready, out int total)
    {
        ready = 0;
        total = _serverReadyMap.Count;
        foreach (var kv in _serverReadyMap)
        {
            if (kv.Value) ready++;
        }
    }

    private void BroadcastSnapshotFromServer(NetworkManager nm)
    {
        if (nm == null || !nm.IsServer || nm.CustomMessagingManager == null) return;

        GetServerReadyCounts(out int ready, out int total);
        short countdownDeci = _serverCountdownRemaining >= 0f
            ? (short)Mathf.Clamp(Mathf.RoundToInt(_serverCountdownRemaining * 10f), 0, short.MaxValue)
            : (short)-1;

        var ids = nm.ConnectedClientsIds;
        bool isHost = nm.IsHost;
        for (int i = 0; i < ids.Count; i++)
        {
            ulong clientId = ids[i];
            if (isHost && clientId == nm.LocalClientId) continue;

            bool clientReady = _serverReadyMap.TryGetValue(clientId, out bool r) && r;
            using var writer = new FastBufferWriter(8, Allocator.Temp);
            writer.WriteValueSafe((byte)1); // active
            writer.WriteValueSafe((byte)Mathf.Min(ready, 255));
            writer.WriteValueSafe((byte)Mathf.Min(total, 255));
            writer.WriteValueSafe(countdownDeci);
            writer.WriteValueSafe((byte)(clientReady ? 1 : 0));

            nm.CustomMessagingManager.SendNamedMessage(
                MsgReadySnapshotS2C,
                clientId,
                writer,
                NetworkDelivery.ReliableSequenced);
        }
    }

    private void BroadcastInactiveFromServer(NetworkManager nm)
    {
        if (nm == null || !nm.IsServer || nm.CustomMessagingManager == null) return;

        var ids = nm.ConnectedClientsIds;
        bool isHost = nm.IsHost;
        using var writer = new FastBufferWriter(8, Allocator.Temp);
        writer.WriteValueSafe((byte)0); // inactive
        writer.WriteValueSafe((byte)0);
        writer.WriteValueSafe((byte)0);
        writer.WriteValueSafe((short)-1);
        writer.WriteValueSafe((byte)0);

        for (int i = 0; i < ids.Count; i++)
        {
            ulong clientId = ids[i];
            if (isHost && clientId == nm.LocalClientId) continue;

            nm.CustomMessagingManager.SendNamedMessage(
                MsgReadySnapshotS2C,
                clientId,
                writer,
                NetworkDelivery.ReliableSequenced);
        }
    }

    private void OnReceiveReadySnapshotClient(ulong senderClientId, FastBufferReader reader)
    {
        var nm = NetworkManager.Singleton;
        if (nm == null || nm.IsServer || senderClientId != NetworkManager.ServerClientId) return;
        if (!reader.TryBeginRead(6)) return;

        reader.ReadValueSafe(out byte active);
        reader.ReadValueSafe(out byte ready);
        reader.ReadValueSafe(out byte total);
        reader.ReadValueSafe(out short countdownDeci);
        reader.ReadValueSafe(out byte localReady);

        IsDirectReadyActive = active != 0;
        ReadyCount = ready;
        TotalCount = total;
        CountdownSeconds = countdownDeci >= 0 ? countdownDeci * 0.1f : -1f;
        IsLocalReady = localReady != 0;

        OnReadyStateChanged?.Invoke();
    }

    private static void ResetClientState()
    {
        IsDirectReadyActive = false;
        IsLocalReady = false;
        ReadyCount = 0;
        TotalCount = 0;
        CountdownSeconds = -1f;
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
            cmm.UnregisterNamedMessageHandler(MsgReadySnapshotS2C);
            cmm.RegisterNamedMessageHandler(MsgReadyToggleC2S, OnReceiveReadyToggleServer);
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
