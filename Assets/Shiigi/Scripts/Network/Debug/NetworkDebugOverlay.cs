#if DEVELOPMENT_BUILD || UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Reflection;
using Unity.Collections;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using Unity.Networking.Transport.Relay;
using UnityEngine;

/// <summary>
/// 開発ビルド (Development Build) および Unity エディタ実行時に、
/// ホストとの Ping (RTT)、パケットロス率、FPS、接続ロール等を画面に表示するデバッグオーバーレイ。
/// リリースビルド（製品版）では自動的に完全に無効化・破棄されます。
/// </summary>
[DisallowMultipleComponent]
public class NetworkDebugOverlay : MonoBehaviour
{
    public enum DisplayMode
    {
        Full,       // 詳細表示
        Mini,       // 簡易1行表示
        Hidden      // 非表示
    }

    public enum ScreenPosition
    {
        TopRight,
        TopLeft,
        BottomRight,
        BottomLeft
    }

    private const string MsgPing = "NetDebug_Ping";
    private const string MsgPong = "NetDebug_Pong";
    private const int MaxHistoryCount = 20; // パケットロスの測定対象（過去20回分 = 約10秒間）
    private const float PingInterval = 0.5f; // Ping送信間隔（秒）
    private const float PacketTimeout = 1.0f; // タイムアウト判定秒数

    private struct SentPacketInfo
    {
        public int SequenceId;
        public float SendTime;
        public float RttMs;
        public bool Received;
        public bool TimedOut;
    }

    public static NetworkDebugOverlay Instance { get; private set; }

    [Header("表示設定")]
    [Tooltip("開発ビルドまたはエディタ実行時のみ動作するか（リリースビルドではプリプロセッサにより自動除外されます）")]
#pragma warning disable CS0414
    [SerializeField] private bool _onlyInDevelopmentBuild = true;
#pragma warning restore CS0414

    [Tooltip("初期の表示モード")]
    [SerializeField] private DisplayMode _displayMode = DisplayMode.Full;

    [Tooltip("画面上の表示位置")]
    [SerializeField] private ScreenPosition _position = ScreenPosition.TopRight;

    [Tooltip("表示切り替えショートカットキー (Legacy Input使用時)")]
    [SerializeField] private KeyCode _toggleKey = KeyCode.F3;

    [Tooltip("起動時に自動で常駐オブジェクトを生成するか")]
    [SerializeField] private bool _dontDestroyOnLoad = true;

    // パケットロス & Ping 計測データ
    private int _nextSequenceId = 1;
    private float _lastPingSendTime = 0f;
    private readonly List<SentPacketInfo> _packetHistory = new(MaxHistoryCount);

    // 統計キャッシュ
    private float _appRttMs = 0f;
    private float _appRttMin = 0f;
    private float _appRttMax = 0f;
    private float _appRttAvg = 0f;
    private float _jitterMs = 0f;
    private float _packetLossPercent = 0f;
    private int _lostPacketsCount = 0;
    private int _evaluatedPacketsCount = 0;

    // FPS 計測用
    private float _fps = 0f;
    private float _fpsTimer = 0f;
    private int _fpsFrames = 0;

    // UTP 内部メトリクス取得（リフレクションキャッシュ）
    private FieldInfo _packetLossCacheField;
    private FieldInfo _packetLossValueField;
    private bool _reflectionInitialized;

    // 接続状態遷移検知＆表示値キャッシュ（OnGUI の毎イベント計算・リフレクション抑制）
    private bool _wasListening;
    private float _nextMetricsCacheTime;
    private float? _cachedUtpLossPercent;
    private const float MetricsCacheInterval = 0.25f;

    // 通信診断ログ（5秒ごとの状態スナップショット＆切断直前ダンプ）
    private const float DiagLogIntervalSeconds = 5.0f;
    private float _nextDiagLogTime = 0f;
    private float _maxFrameDeltaMsSinceLastDiag = 0f;

    // Direct / Dedicated デバッグ接続パネル状態（[F3] Full 画面内）
    private bool _showDirectPanel = false;
    private string _directIpInput = DirectConnectionHandler.DefaultConnectAddress;
    private string _directPortInput = "7777";
    private bool _directUseWebSockets = false;
    private string _directStatusText = string.Empty;
    private DirectConnectionHandler _fallbackDirectHandler;

    // GUI スタイルキャッシュ（動的生成テクスチャはOnDestroyで破棄）
    private GUIStyle _boxStyle;
    private GUIStyle _labelStyle;
    private GUIStyle _buttonStyle;
    private GUIStyle _titleStyle;
    private Texture2D _bgTex;
    private bool _stylesInitialized;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void AutoInitialize()
    {
        // 開発ビルドまたはエディタでなければ自動生成しない
        if (!Debug.isDebugBuild && !Application.isEditor)
        {
            return;
        }

        if (Instance == null && FindAnyObjectByType<NetworkDebugOverlay>() == null)
        {
            var go = new GameObject("[NetworkDebugOverlay]");
            var overlay = go.AddComponent<NetworkDebugOverlay>();
            if (overlay._dontDestroyOnLoad)
            {
                DontDestroyOnLoad(go);
            }
        }
    }

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }

        Instance = this;

        if (_dontDestroyOnLoad && transform.parent == null)
        {
            DontDestroyOnLoad(gameObject);
        }

        InitUtpReflection();
    }

    private void OnEnable()
    {
        RegisterMessageHandlers();
    }

    private void OnDisable()
    {
        UnregisterMessageHandlers();
    }

    private void OnDestroy()
    {
        if (_bgTex != null)
        {
            Destroy(_bgTex);
            _bgTex = null;
        }
        if (Instance == this)
        {
            Instance = null;
        }
    }

    private void Update()
    {
        UpdateFps();
        HandleInput();

        var netManager = NetworkManager.Singleton;
        bool isListening = netManager != null && netManager.IsListening;
        if (!isListening)
        {
            if (_wasListening)
            {
                _wasListening = false;
                ResetPingStats();
            }
            return;
        }

        _wasListening = true;

        // メッセージハンドラが未登録なら登録を試みる（NetworkManager起動遅延対応）
        EnsureHandlersRegistered();

        // クライアント側からホストへのPing送信 & パケットロス監視
        if (netManager.IsClient && !netManager.IsHost)
        {
            UpdatePingAndPacketLoss();
        }

        // UTP メトリクスのキャッシュ更新（OnGUI 毎イベントでのリフレクション回避）
        if (Time.realtimeSinceStartup >= _nextMetricsCacheTime)
        {
            _nextMetricsCacheTime = Time.realtimeSinceStartup + MetricsCacheInterval;
            _cachedUtpLossPercent = GetUtpPacketLossPercent();
        }

        // 診断用：最大フレーム時間計測＆5秒ごとのネットワーク状態ログ
        float frameMs = Time.unscaledDeltaTime * 1000f;
        if (frameMs > _maxFrameDeltaMsSinceLastDiag)
        {
            _maxFrameDeltaMsSinceLastDiag = frameMs;
        }
        if (Time.realtimeSinceStartup >= _nextDiagLogTime)
        {
            _nextDiagLogTime = Time.realtimeSinceStartup + DiagLogIntervalSeconds;
            LogNetworkDiagnosticSnapshot("Periodic", netManager);
            _maxFrameDeltaMsSinceLastDiag = 0f;
        }
    }

    private void ResetPingStats()
    {
        _packetHistory.Clear();
        _nextSequenceId = 1;
        _lastPingSendTime = 0f;
        _appRttMs = 0f;
        _appRttMin = 0f;
        _appRttMax = 0f;
        _appRttAvg = 0f;
        _jitterMs = 0f;
        _packetLossPercent = 0f;
        _lostPacketsCount = 0;
        _evaluatedPacketsCount = 0;
        _cachedUtpLossPercent = null;
    }

    private void HandleInput()
    {
        bool keyPressed = false;

#if ENABLE_INPUT_SYSTEM
        try
        {
            var keyboard = UnityEngine.InputSystem.Keyboard.current;
            if (keyboard != null && TryMapKeyCodeToInputSystemKey(_toggleKey, out var mappedKey))
            {
                var keyControl = keyboard[mappedKey];
                if (keyControl != null && keyControl.wasPressedThisFrame)
                {
                    keyPressed = true;
                }
            }
        }
        catch
        {
            // Input System 未初期化時の安全策
        }
#endif

#if ENABLE_LEGACY_INPUT_MANAGER
        if (!keyPressed && Input.GetKeyDown(_toggleKey))
        {
            keyPressed = true;
        }
#endif

        if (keyPressed)
        {
            CycleDisplayMode();
        }
    }

#if ENABLE_INPUT_SYSTEM
    private static bool TryMapKeyCodeToInputSystemKey(KeyCode keyCode, out UnityEngine.InputSystem.Key key)
    {
        if (Enum.TryParse(keyCode.ToString(), ignoreCase: true, out key) && key != UnityEngine.InputSystem.Key.None)
        {
            return true;
        }

        key = UnityEngine.InputSystem.Key.F3;
        return true;
    }
#endif

    public void CycleDisplayMode()
    {
        _displayMode = _displayMode switch
        {
            DisplayMode.Full => DisplayMode.Mini,
            DisplayMode.Mini => DisplayMode.Hidden,
            _ => DisplayMode.Full
        };
    }

    public void SetDisplayMode(DisplayMode mode)
    {
        _displayMode = mode;
    }

    private void UpdateFps()
    {
        _fpsFrames++;
        _fpsTimer += Time.unscaledDeltaTime;
        if (_fpsTimer >= 0.5f)
        {
            _fps = _fpsFrames / _fpsTimer;
            _fpsFrames = 0;
            _fpsTimer = 0f;
        }
    }

    #region Ping & パケットロス計測ロジック

    private bool _handlersRegistered = false;
    private NetworkManager _registeredNetworkManager;

    private void EnsureHandlersRegistered()
    {
        var netManager = NetworkManager.Singleton;
        if (netManager == null || netManager.CustomMessagingManager == null) return;

        if (_registeredNetworkManager != netManager)
        {
            _handlersRegistered = false;
        }

        if (!_handlersRegistered)
        {
            RegisterMessageHandlers();
        }
    }

    private void RegisterMessageHandlers()
    {
        var netManager = NetworkManager.Singleton;
        if (netManager == null || netManager.CustomMessagingManager == null) return;
        if (_handlersRegistered && _registeredNetworkManager == netManager) return;

        try
        {
            netManager.CustomMessagingManager.UnregisterNamedMessageHandler(MsgPing);
            netManager.CustomMessagingManager.UnregisterNamedMessageHandler(MsgPong);
            netManager.CustomMessagingManager.RegisterNamedMessageHandler(MsgPing, OnReceivePingOnServer);
            netManager.CustomMessagingManager.RegisterNamedMessageHandler(MsgPong, OnReceivePongOnClient);
            netManager.OnTransportFailure -= OnDiagTransportFailure;
            netManager.OnTransportFailure += OnDiagTransportFailure;
            netManager.OnClientDisconnectCallback -= OnDiagClientDisconnected;
            netManager.OnClientDisconnectCallback += OnDiagClientDisconnected;
            _registeredNetworkManager = netManager;
            _handlersRegistered = true;
            _nextDiagLogTime = Time.realtimeSinceStartup + DiagLogIntervalSeconds;
            _maxFrameDeltaMsSinceLastDiag = 0f;
            LogNetworkDiagnosticSnapshot("Connected", netManager);
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[NetworkDebugOverlay] メッセージハンドラ登録待機中: {ex.Message}");
        }
    }

    private void UnregisterMessageHandlers()
    {
        var netManager = _registeredNetworkManager != null ? _registeredNetworkManager : NetworkManager.Singleton;
        if (netManager == null || netManager.CustomMessagingManager == null || !_handlersRegistered)
        {
            _handlersRegistered = false;
            _registeredNetworkManager = null;
            return;
        }

        try
        {
            netManager.CustomMessagingManager.UnregisterNamedMessageHandler(MsgPing);
            netManager.CustomMessagingManager.UnregisterNamedMessageHandler(MsgPong);
            netManager.OnTransportFailure -= OnDiagTransportFailure;
            netManager.OnClientDisconnectCallback -= OnDiagClientDisconnected;
        }
        catch
        {
            // 終了時などの例外は無視
        }
        finally
        {
            _handlersRegistered = false;
            _registeredNetworkManager = null;
        }
    }

    private void OnDiagTransportFailure()
    {
        LogNetworkDiagnosticSnapshot("OnTransportFailure", _registeredNetworkManager != null ? _registeredNetworkManager : NetworkManager.Singleton);
    }

    private void OnDiagClientDisconnected(ulong clientId)
    {
        var nm = _registeredNetworkManager != null ? _registeredNetworkManager : NetworkManager.Singleton;
        LogNetworkDiagnosticSnapshot($"OnClientDisconnect(id={clientId})", nm);
    }

    private void LogNetworkDiagnosticSnapshot(string trigger, NetworkManager nm)
    {
        if (nm == null) return;

        string role = nm.IsHost ? "Host" : (nm.IsServer ? "Server" : "Client");
        uint tickRate = nm.NetworkConfig != null ? nm.NetworkConfig.TickRate : 0;
        int spawnedCount = nm.SpawnManager != null && nm.SpawnManager.SpawnedObjectsList != null
            ? nm.SpawnManager.SpawnedObjectsList.Count
            : -1;

        var utp = nm.NetworkConfig?.NetworkTransport as UnityTransport;
        string proto = utp != null ? (utp.UseWebSockets ? "WSS" : "UDP") : "N/A";
        int hbMs = utp != null ? utp.HeartbeatTimeoutMS : -1;
        int pktQ = utp != null ? utp.MaxPacketQueueSize : -1;
        ulong utpRtt = utp != null && nm.IsListening ? utp.GetCurrentRtt(NetworkManager.ServerClientId) : 0;
        string relayStatus = "N/A";
        if (utp != null)
        {
            try
            {
                var driver = utp.GetNetworkDriver();
                if (driver.IsCreated)
                {
                    relayStatus = driver.GetRelayConnectionStatus().ToString();
                }
            }
            catch
            {
                relayStatus = "Err";
            }
        }

        string txSummary = "";
        if (utp is ThrottledUnityTransport throttled)
        {
            float txKb = throttled.LastSecondTxBytes / 1024f;
            float relKb = throttled.LastSecondReliableBytes / 1024f;
            float unrelKb = throttled.LastSecondUnreliableBytes / 1024f;
            txSummary = $" Tx={txKb:F1}KB/s({throttled.LastSecondTxMessages}m,R={relKb:F1}K,U={unrelKb:F1}K,Drop={throttled.LastSecondDroppedUnreliable},MaxPkt={throttled.LastSecondMaxPayloadBytes}B,RelQ={throttled.PendingReliableQueueCount})";
        }

        string topObjects = BuildTopSpawnedObjectsSummary(nm);
        int lwEnemyCount = EnemySyncManager.ActiveLightweightEnemyCount;
        string msg =
            $"[NetDiag:{trigger}] Role={role} Proto={proto} Tick={tickRate}Hz HB={hbMs}ms PktQ={pktQ} " +
            $"Relay={relayStatus} SpawnedObj={spawnedCount}({topObjects}) LwEnemy={lwEnemyCount} AppRTT={_appRttMs:F0}ms UtpRTT={utpRtt}ms " +
            $"Loss={_packetLossPercent:F1}% FPS={_fps:F1} MaxFrame={_maxFrameDeltaMsSinceLastDiag:F0}ms{txSummary} " +
            $"Focused={Application.isFocused} RunInBg={Application.runInBackground}";

        if (trigger.StartsWith("On"))
        {
            Debug.LogWarning(msg);
        }
        else
        {
            Debug.Log(msg);
        }
    }

    private readonly Dictionary<string, int> _diagObjCounts = new Dictionary<string, int>(16);

    private string BuildTopSpawnedObjectsSummary(NetworkManager nm)
    {
        if (nm == null || nm.SpawnManager == null || nm.SpawnManager.SpawnedObjectsList == null) return "-";
        var list = nm.SpawnManager.SpawnedObjectsList;
        if (list.Count == 0) return "none";

        _diagObjCounts.Clear();
        foreach (var obj in list)
        {
            if (obj == null) continue;
            string name = obj.gameObject.name.Replace("(Clone)", "");
            _diagObjCounts.TryGetValue(name, out int c);
            _diagObjCounts[name] = c + 1;
        }

        string n1 = null, n2 = null, n3 = null;
        int c1 = 0, c2 = 0, c3 = 0;
        foreach (var kv in _diagObjCounts)
        {
            if (kv.Value > c1) { n3 = n2; c3 = c2; n2 = n1; c2 = c1; n1 = kv.Key; c1 = kv.Value; }
            else if (kv.Value > c2) { n3 = n2; c3 = c2; n2 = kv.Key; c2 = kv.Value; }
            else if (kv.Value > c3) { n3 = kv.Key; c3 = kv.Value; }
        }

        if (n1 == null) return "none";
        if (n2 == null) return $"{n1}:{c1}";
        if (n3 == null) return $"{n1}:{c1},{n2}:{c2}";
        return $"{n1}:{c1},{n2}:{c2},{n3}:{c3}";
    }

    /// <summary>
    /// ホスト側: クライアントからのPingを受信し、即座にPongを返信
    /// </summary>
    private void OnReceivePingOnServer(ulong senderClientId, FastBufferReader reader)
    {
        var netManager = NetworkManager.Singleton;
        if (netManager == null || !netManager.IsServer || netManager.CustomMessagingManager == null || senderClientId == NetworkManager.ServerClientId)
        {
            return;
        }

        if (!reader.TryBeginRead(sizeof(int) + sizeof(float))) return;

        reader.ReadValueSafe(out int sequenceId);
        reader.ReadValueSafe(out float clientSendTime);

        // 送信元クライアントへオウム返し (Unreliableで軽量送信)
        using var writer = new FastBufferWriter(sizeof(int) + sizeof(float), Allocator.Temp);
        writer.WriteValueSafe(sequenceId);
        writer.WriteValueSafe(clientSendTime);

        netManager.CustomMessagingManager.SendNamedMessage(
            MsgPong,
            senderClientId,
            writer,
            NetworkDelivery.Unreliable
        );
    }

    /// <summary>
    /// クライアント側: ホストからのPongを受信し、往復時間を記録
    /// </summary>
    private void OnReceivePongOnClient(ulong senderClientId, FastBufferReader reader)
    {
        if (senderClientId != NetworkManager.ServerClientId) return;
        if (!reader.TryBeginRead(sizeof(int) + sizeof(float))) return;

        reader.ReadValueSafe(out int sequenceId);
        reader.ReadValueSafe(out float clientSendTime);

        float now = Time.realtimeSinceStartup;
        float rtt = Mathf.Max(0f, (now - clientSendTime) * 1000f); // ms

        for (int i = 0; i < _packetHistory.Count; i++)
        {
            var p = _packetHistory[i];
            if (p.SequenceId == sequenceId && !p.Received)
            {
                p.Received = true;
                p.RttMs = rtt;
                _packetHistory[i] = p;
                break;
            }
        }

        RecalculateStats();
    }

    private void UpdatePingAndPacketLoss()
    {
        float now = Time.realtimeSinceStartup;

        // 定期的なPing送信
        if (now - _lastPingSendTime >= PingInterval)
        {
            _lastPingSendTime = now;
            SendPingToHost(now);
        }

        // タイムアウトチェック
        bool statsDirty = false;
        for (int i = 0; i < _packetHistory.Count; i++)
        {
            var p = _packetHistory[i];
            if (!p.Received && !p.TimedOut && (now - p.SendTime) > PacketTimeout)
            {
                p.TimedOut = true;
                _packetHistory[i] = p;
                statsDirty = true;
            }
        }

        if (statsDirty)
        {
            RecalculateStats();
        }
    }

    private void SendPingToHost(float sendTime)
    {
        var netManager = NetworkManager.Singleton;
        if (netManager == null || !netManager.IsConnectedClient || netManager.CustomMessagingManager == null) return;

        int seq = _nextSequenceId++;

        // 履歴追加 (最大件数を超えたら古いものを削除)
        if (_packetHistory.Count >= MaxHistoryCount)
        {
            _packetHistory.RemoveAt(0);
        }

        _packetHistory.Add(new SentPacketInfo
        {
            SequenceId = seq,
            SendTime = sendTime,
            RttMs = 0f,
            Received = false,
            TimedOut = false
        });

        using var writer = new FastBufferWriter(sizeof(int) + sizeof(float), Allocator.Temp);
        writer.WriteValueSafe(seq);
        writer.WriteValueSafe(sendTime);

        netManager.CustomMessagingManager.SendNamedMessage(
            MsgPing,
            NetworkManager.ServerClientId,
            writer,
            NetworkDelivery.Unreliable
        );
    }

    private void RecalculateStats()
    {
        if (_packetHistory.Count == 0) return;

        int totalEvaluated = 0;
        int lost = 0;
        float rttSum = 0f;
        int receivedCount = 0;
        float minRtt = float.MaxValue;
        float maxRtt = float.MinValue;
        float lastRtt = _appRttMs;

        for (int i = 0; i < _packetHistory.Count; i++)
        {
            var p = _packetHistory[i];
            if (p.Received)
            {
                totalEvaluated++;
                receivedCount++;
                rttSum += p.RttMs;
                if (p.RttMs < minRtt) minRtt = p.RttMs;
                if (p.RttMs > maxRtt) maxRtt = p.RttMs;
                lastRtt = p.RttMs;
            }
            else if (p.TimedOut)
            {
                totalEvaluated++;
                lost++;
            }
        }

        _evaluatedPacketsCount = totalEvaluated;
        _lostPacketsCount = lost;
        _packetLossPercent = totalEvaluated > 0 ? ((float)lost / totalEvaluated) * 100f : 0f;

        if (receivedCount > 0)
        {
            float avg = rttSum / receivedCount;
            _appRttMs = lastRtt;
            _appRttAvg = avg;
            _appRttMin = minRtt;
            _appRttMax = maxRtt;
            _jitterMs = Mathf.Abs(lastRtt - avg);
        }
    }

    #endregion

    #region UTP リフレクション (内部パケットロス値取得)

    private void InitUtpReflection()
    {
        try
        {
            var transportType = typeof(UnityTransport);
            _packetLossCacheField = transportType.GetField("m_PacketLossCache", BindingFlags.Instance | BindingFlags.NonPublic);
            if (_packetLossCacheField != null)
            {
                var cacheType = _packetLossCacheField.FieldType;
                _packetLossValueField = cacheType.GetField("PacketLoss", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            }
            _reflectionInitialized = true;
        }
        catch
        {
            _reflectionInitialized = false;
        }
    }

    private float? GetUtpPacketLossPercent()
    {
        if (!_reflectionInitialized || _packetLossCacheField == null || _packetLossValueField == null) return null;

        var netManager = NetworkManager.Singleton;
        if (netManager == null) return null;

        var utp = netManager.NetworkConfig?.NetworkTransport as UnityTransport;
        if (utp == null) return null;

        try
        {
            var cache = _packetLossCacheField.GetValue(utp);
            if (cache != null)
            {
                var val = _packetLossValueField.GetValue(cache);
                if (val is float f)
                {
                    return f * 100f; // 0.05 -> 5.0%
                }
            }
        }
        catch
        {
            // 例外発生時は無視
        }

        return null;
    }

    #endregion

    #region OnGUI 描画

    private void InitStyles()
    {
        if (_stylesInitialized) return;

        // 背景ボックススタイル (半透明の黒)
        _boxStyle = new GUIStyle(GUI.skin.box);
        _bgTex = new Texture2D(1, 1) { hideFlags = HideFlags.HideAndDontSave };
        _bgTex.SetPixel(0, 0, new Color(0.08f, 0.08f, 0.1f, 0.88f));
        _bgTex.Apply();
        _boxStyle.normal.background = _bgTex;
        _boxStyle.padding = new RectOffset(10, 10, 8, 8);

        // ラベルスタイル
        _labelStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 12,
            richText = true,
            alignment = TextAnchor.MiddleLeft
        };
        _labelStyle.normal.textColor = Color.white;

        // タイトルスタイル
        _titleStyle = new GUIStyle(_labelStyle)
        {
            fontSize = 13,
            fontStyle = FontStyle.Bold
        };

        // ボタンスタイル
        _buttonStyle = new GUIStyle(GUI.skin.button)
        {
            fontSize = 11,
            alignment = TextAnchor.MiddleCenter
        };

        _stylesInitialized = true;
    }

    private void OnGUI()
    {
        if (_displayMode == DisplayMode.Hidden) return;

        InitStyles();

        // 画面スケーリング（高DPIや4Kでも見やすく）
        float scale = Mathf.Max(1.0f, Screen.dpi / 160f);
        if (Screen.dpi <= 0) scale = Mathf.Clamp(Screen.height / 1080f, 1.0f, 2.0f);

        var netManager = NetworkManager.Singleton;
        bool isListening = netManager != null && netManager.IsListening;
        bool isHost = netManager != null && netManager.IsHost;
        bool isServer = netManager != null && netManager.IsServer && !isHost;
        bool isClient = netManager != null && netManager.IsClient && !isHost;

        // トランスポート層 RTT (NGO標準API)
        ulong transportRtt = 0;
        if (isListening && netManager.NetworkConfig?.NetworkTransport != null)
        {
            transportRtt = netManager.NetworkConfig.NetworkTransport.GetCurrentRtt(NetworkManager.ServerClientId);
        }

        float displayRtt = isClient ? (_appRttMs > 0 ? _appRttMs : transportRtt) : 0;
        float? utpLossNullable = _cachedUtpLossPercent;
        float utpLoss = utpLossNullable ?? 0f;
        float displayLoss = isClient ? Mathf.Max(_packetLossPercent, utpLoss) : 0f;

        if (_displayMode == DisplayMode.Mini)
        {
            DrawMiniOverlay(isListening, isHost, isServer, isClient, displayRtt, displayLoss, scale);
        }
        else if (_displayMode == DisplayMode.Full)
        {
            DrawFullOverlay(netManager, isListening, isHost, isServer, isClient, transportRtt, displayRtt, displayLoss, utpLossNullable, scale);
        }
    }

    private void DrawMiniOverlay(bool isListening, bool isHost, bool isServer, bool isClient, float rtt, float loss, float scale)
    {
        float width = 340f * scale;
        float height = 30f * scale;
        var rect = CalculateRect(width, height);

        GUILayout.BeginArea(rect, _boxStyle);
        GUILayout.BeginHorizontal();

        string statusText = !isListening ? "<color=#888888>Offline</color>" :
                            isHost ? "<color=#4CAF50>Host</color>" :
                            isServer ? "<color=#2196F3>Server</color>" : "<color=#00E5FF>Client</color>";

        string pingColor = GetPingColorTag(rtt);
        string lossColor = GetLossColorTag(loss);

        string text = isHost ? $"{statusText} | <color=#AAAAAA>0ms</color> | <b>{_fps:F0}</b> FPS" :
                      isClient ? $"{statusText} | Ping: <color={pingColor}><b>{rtt:F0}ms</b></color> | Loss: <color={lossColor}><b>{loss:F1}%</b></color> | <b>{_fps:F0}</b> FPS" :
                      $"{statusText} | <b>{_fps:F0}</b> FPS";

        GUILayout.Label(text, _labelStyle);

        if (GUILayout.Button("Full [F3]", _buttonStyle, GUILayout.Width(65 * scale), GUILayout.Height(18 * scale)))
        {
            CycleDisplayMode();
        }

        GUILayout.EndHorizontal();
        GUILayout.EndArea();
    }

    private void DrawFullOverlay(NetworkManager netManager, bool isListening, bool isHost, bool isServer, bool isClient, ulong transportRtt, float appRtt, float loss, float? utpLossVal, float scale)
    {
        float width = 310f * scale;
        float baseHeight = isHost || isServer ? 275f : 245f;
        float directHeight = _showDirectPanel ? 128f : 28f;
        float readyHeight = DirectLobbyReadySync.IsDirectReadyActive ? 48f : 0f;
        float height = (baseHeight + directHeight + readyHeight) * scale;
        var rect = CalculateRect(width, height);

        GUILayout.BeginArea(rect, _boxStyle);

        // ヘッダー (タイトル & 切り替えボタン)
        GUILayout.BeginHorizontal();
        GUILayout.Label("🌐 <b>Network Debug</b>", _titleStyle);
        if (GUILayout.Button("Mini [F3]", _buttonStyle, GUILayout.Width(65 * scale), GUILayout.Height(20 * scale)))
        {
            CycleDisplayMode();
        }
        GUILayout.EndHorizontal();

        GUILayout.Space(4 * scale);

        // ロール & FPS
        string roleStr = !isListening ? "<color=#888888>● Disconnected</color>" :
                         isHost ? "<color=#4CAF50>● Host (Server+Client)</color>" :
                         isServer ? "<color=#2196F3>● Dedicated Server</color>" : "<color=#00E5FF>● Client</color>";

        GUILayout.Label($"Role: {roleStr}", _labelStyle);
        GUILayout.Label($"FPS:  <b>{_fps:F1}</b> ({1000f / Mathf.Max(1f, _fps):F1} ms)", _labelStyle);

        if (!isListening)
        {
            GUILayout.Label("<color=#888888>NetworkManager is not listening.</color>", _labelStyle);
            DrawDirectConnectionSection(netManager, isListening, isHost, isServer, scale);
            GUILayout.EndArea();
            return;
        }

        GUILayout.Label($"Local Client ID: <b>{netManager.LocalClientId}</b>", _labelStyle);

        // クライアント時のホスト通信情報
        if (isClient)
        {
            GUILayout.Space(4 * scale);
            string pingColor = GetPingColorTag(appRtt);
            string lossColor = GetLossColorTag(loss);

            GUILayout.Label($"Host Ping (RTT): <color={pingColor}><b>{appRtt:F1} ms</b></color> (UTP: {transportRtt}ms)", _labelStyle);
            GUILayout.Label($"  Min: {(_appRttMin > 9999 ? 0 : _appRttMin):F0}ms / Max: {_appRttMax:F0}ms / Jitter: ±{_jitterMs:F1}ms", _labelStyle);
            GUILayout.Label($"Packet Loss: <color={lossColor}><b>{loss:F1} %</b></color> ({_lostPacketsCount}/{_evaluatedPacketsCount} lost)", _labelStyle);

            if (utpLossVal.HasValue)
            {
                GUILayout.Label($"  (UTP Transport Loss: {utpLossVal.Value:F1}%)", _labelStyle);
            }

            if (DirectLobbyReadySync.IsDirectReadyActive)
            {
                GUILayout.Space(4 * scale);
                string countdownStr = DirectLobbyReadySync.CountdownSeconds >= 0f
                    ? $" | <color=#FFEB3B><b>開始まで {DirectLobbyReadySync.CountdownSeconds:F1}s</b></color>"
                    : "";
                GUILayout.Label($"Direct Ready: <b>{DirectLobbyReadySync.ReadyCount}/{DirectLobbyReadySync.TotalCount}</b>{countdownStr}", _labelStyle);
                string readyBtnLabel = DirectLobbyReadySync.IsLocalReady ? "準備完了を解除" : "準備完了 (Ready)";
                if (GUILayout.Button(readyBtnLabel, _buttonStyle, GUILayout.Height(20 * scale)))
                {
                    DirectLobbyReadySync.ToggleLocalReadyClient();
                }
            }
        }
        // ホスト / 専用サーバー時のクライアント接続一覧
        else if (isHost || isServer)
        {
            GUILayout.Space(4 * scale);
            var clients = netManager.ConnectedClientsList;
            GUILayout.Label($"Connected Clients: <b>{clients.Count}</b>", _labelStyle);

            int displayed = 0;
            for (int i = 0; i < clients.Count; i++)
            {
                var client = clients[i];
                if (isHost && client.ClientId == netManager.LocalClientId) continue; // ホスト自身はスキップ

                ulong clientRtt = netManager.NetworkConfig?.NetworkTransport != null
                    ? netManager.NetworkConfig.NetworkTransport.GetCurrentRtt(client.ClientId)
                    : 0;

                string clientPingColor = GetPingColorTag(clientRtt);
                GUILayout.Label($"  Client [{client.ClientId}]: <color={clientPingColor}><b>{clientRtt} ms</b></color>", _labelStyle);

                displayed++;
                if (displayed >= 4)
                {
                    int remaining = clients.Count - 1 - displayed;
                    if (remaining > 0)
                    {
                        GUILayout.Label($"  ... and {remaining} more", _labelStyle);
                    }
                    break;
                }
            }

            if (displayed == 0)
            {
                GUILayout.Label("  <color=#888888>No other clients connected.</color>", _labelStyle);
            }
        }

        DrawDirectConnectionSection(netManager, isListening, isHost, isServer, scale);

        GUILayout.EndArea();
    }

    private void DrawDirectConnectionSection(NetworkManager netManager, bool isListening, bool isHost, bool isServer, float scale)
    {
        GUILayout.Space(4 * scale);
        string toggleLabel = _showDirectPanel ? "▼ Direct / Dedicated" : "▶ Direct / Dedicated";
        if (GUILayout.Button(toggleLabel, _buttonStyle, GUILayout.Height(18 * scale)))
        {
            _showDirectPanel = !_showDirectPanel;
        }

        if (!_showDirectPanel) return;

        GUILayout.BeginHorizontal();
        GUILayout.Label("IP:", _labelStyle, GUILayout.Width(20 * scale));
        _directIpInput = GUILayout.TextField(_directIpInput, GUILayout.Width(112 * scale));
        GUILayout.Label(":", _labelStyle, GUILayout.Width(8 * scale));
        _directPortInput = GUILayout.TextField(_directPortInput, GUILayout.Width(50 * scale));
        if (GUILayout.Button(_directUseWebSockets ? "WS" : "UDP", _buttonStyle, GUILayout.Width(42 * scale), GUILayout.Height(18 * scale)))
        {
            _directUseWebSockets = !_directUseWebSockets;
        }
        GUILayout.EndHorizontal();

        if (!ushort.TryParse(_directPortInput, out ushort port) || port == 0)
        {
            port = DirectConnectionHandler.DefaultPort;
        }

        if (!isListening)
        {
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Direct Host", _buttonStyle, GUILayout.Height(20 * scale)))
            {
                StartDirectFromOverlayAsync(0, _directIpInput, port);
            }
            if (GUILayout.Button("Dedicated", _buttonStyle, GUILayout.Height(20 * scale)))
            {
                StartDirectFromOverlayAsync(1, _directIpInput, port);
            }
            if (GUILayout.Button("Direct Join", _buttonStyle, GUILayout.Height(20 * scale)))
            {
                StartDirectFromOverlayAsync(2, _directIpInput, port);
            }
            GUILayout.EndHorizontal();
        }
        else if (isHost || isServer)
        {
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Start Survival", _buttonStyle, GUILayout.Height(20 * scale)))
            {
                MultiplayerSessionManager.Instance?.StartDirectGameScene("Survival");
            }
            if (GUILayout.Button("Start Wave", _buttonStyle, GUILayout.Height(20 * scale)))
            {
                MultiplayerSessionManager.Instance?.StartDirectGameScene(GameModeCatalogSO.DefaultWaveModeId);
            }
            if (GUILayout.Button("Stop", _buttonStyle, GUILayout.Width(45 * scale), GUILayout.Height(20 * scale)))
            {
                MultiplayerSessionManager.CleanupOrShutdownStatic();
                _directStatusText = "Stopped";
            }
            GUILayout.EndHorizontal();
        }

        if (!string.IsNullOrEmpty(_directStatusText))
        {
            GUILayout.Label($"<color=#AAAAAA>{_directStatusText}</color>", _labelStyle);
        }
    }

    private async void StartDirectFromOverlayAsync(int mode, string ip, ushort port)
    {
        try
        {
            IDirectConnectionService service = MultiplayerSessionManager.Instance;
            bool ok;
            string proto = _directUseWebSockets ? "WS" : "UDP";
            if (service != null)
            {
                _directStatusText = mode == 2 ? $"Joining {ip}:{port} ({proto})..." : $"Starting :{port} ({proto})...";
                ok = mode == 0
                    ? await service.StartDirectHostAsync(port, useWebSockets: _directUseWebSockets)
                    : mode == 1
                        ? await service.StartDedicatedServerAsync(port, useWebSockets: _directUseWebSockets)
                        : await service.StartDirectClientAsync(ip, port, _directUseWebSockets);
            }
            else
            {
                _fallbackDirectHandler ??= new DirectConnectionHandler();
                _directStatusText = mode == 2 ? $"Joining {ip}:{port} ({proto})..." : $"Starting :{port} ({proto})...";
                ok = mode == 0
                    ? await _fallbackDirectHandler.StartDirectHostAsync(port, useWebSockets: _directUseWebSockets)
                    : mode == 1
                        ? await _fallbackDirectHandler.StartDedicatedServerAsync(port, useWebSockets: _directUseWebSockets)
                        : await _fallbackDirectHandler.StartDirectClientAsync(ip, port, _directUseWebSockets);
            }

            _directStatusText = ok ? $"Connected ({ip}:{port} {proto})" : "Connection failed";
        }
        catch (Exception ex)
        {
            _directStatusText = $"Err: {ex.Message}";
        }
    }

    private Rect CalculateRect(float width, float height)
    {
        const float margin = 12f;
        return _position switch
        {
            ScreenPosition.TopRight => new Rect(Screen.width - width - margin, margin, width, height),
            ScreenPosition.TopLeft => new Rect(margin, margin, width, height),
            ScreenPosition.BottomRight => new Rect(Screen.width - width - margin, Screen.height - height - margin, width, height),
            ScreenPosition.BottomLeft => new Rect(margin, Screen.height - height - margin, width, height),
            _ => new Rect(Screen.width - width - margin, margin, width, height)
        };
    }

    private string GetPingColorTag(float pingMs)
    {
        if (pingMs <= 50f) return "#4CAF50"; // 緑 (良好)
        if (pingMs <= 100f) return "#FFEB3B"; // 黄 (普通)
        if (pingMs <= 180f) return "#FF9800"; // 橙 (やや重い)
        return "#F44336";                    // 赤 (警告)
    }

    private string GetLossColorTag(float lossPercent)
    {
        if (lossPercent <= 0.01f) return "#4CAF50"; // 緑 (ロスなし)
        if (lossPercent <= 2.0f) return "#FFEB3B";  // 黄 (わずかにロス)
        if (lossPercent <= 5.0f) return "#FF9800";  // 橙 (要注意)
        return "#F44336";                          // 赤 (深刻なパケットロス)
    }

    #endregion
}
#else
// リリースビルド用の空実装。
// コードサイズやパフォーマンスへの影響をなくしつつシリアライズレイアウトを一致させる
using UnityEngine;

[DisallowMultipleComponent]
public class NetworkDebugOverlay : MonoBehaviour
{
    public enum DisplayMode { Full, Mini, Hidden }
    public enum ScreenPosition { TopRight, TopLeft, BottomRight, BottomLeft }

    [SerializeField] private bool _onlyInDevelopmentBuild = true;
    [SerializeField] private DisplayMode _displayMode = DisplayMode.Full;
    [SerializeField] private ScreenPosition _position = ScreenPosition.TopRight;
    [SerializeField] private KeyCode _toggleKey = KeyCode.F3;
    [SerializeField] private bool _dontDestroyOnLoad = true;

    private void Awake()
    {
        Destroy(gameObject);
    }
}
#endif
