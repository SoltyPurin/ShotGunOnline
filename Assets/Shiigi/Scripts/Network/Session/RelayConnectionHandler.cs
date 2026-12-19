using Cysharp.Threading.Tasks;
using System;
using System.Threading;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using Unity.Networking.Transport.Relay;
using Unity.Services.Multiplayer;
using UnityEngine;

/// <summary>
/// NetworkManager と UnityTransport (Relay) の起動・疎通検証・停止を管理する。
/// </summary>
public class RelayConnectionHandler
{
    public const uint DefaultTickRate = 30;
    public const uint DefaultWssTickRate = 20;
    private const float DefaultTimeoutSeconds = 15f;
    private const int ConnectTimeoutMs = 1000;
    private const int MaxConnectAttempts = 15;
    private const float CheckIntervalSeconds = 0.1f;
    private const float ClientListenGracePeriodSeconds = 1.0f;
    private const int UdpMaxPacketQueueSize = 1024;
    private const int WssMaxPacketQueueSize = 2048;
    // 混雑Wi-Fi等での一時的な瞬断・遅延スパイクでRelayキープアライブが誤切れしないよう猶予を確保
    private const int UdpHeartbeatTimeoutMs = 1500;
    // WSS(TCP)は再送・混雑で数秒受信が空くことがあるため、Relayキープアライブ猶予を3500msへ緩和
    private const int WssHeartbeatTimeoutMs = 3500;

    public static uint ResolveDefaultTickRate(RelayProtocol protocol)
    {
        return protocol == RelayProtocol.WSS ? DefaultWssTickRate : DefaultTickRate;
    }

    private readonly float _timeoutSeconds;

    public RelayConnectionHandler(float timeoutSeconds = DefaultTimeoutSeconds)
    {
        _timeoutSeconds = timeoutSeconds;
    }

    /// <summary>
    /// 指定された RelayProtocol と TickRate に応じて UnityTransport の WebSocket 設定および接続タイムアウトを設定する。
    /// Host/Client 間でプロトコルが混在（DTLS と WSS）しても NGO ハンドシェイクが一致するよう TickRate を同期する。
    /// </summary>
    public void ConfigureTransport(RelayProtocol protocol, uint tickRate = DefaultTickRate, int? maxConnectAttemptsOverride = null)
    {
        var networkManager = NetworkManager.Singleton;
        if (networkManager == null || networkManager.NetworkConfig == null) return;

        bool isWebSocket = protocol == RelayProtocol.WSS;
        uint safeTickRate = tickRate >= 10 && tickRate <= 120 ? tickRate : DefaultTickRate;

        if (!networkManager.IsListening)
        {
            networkManager.NetworkConfig.TickRate = safeTickRate;
            EnsureThrottledTransport(networkManager);
        }

        if (networkManager.NetworkConfig.NetworkTransport is UnityTransport transport)
        {
            transport.UseWebSockets = isWebSocket;
            transport.ConnectTimeoutMS = ConnectTimeoutMs;
            transport.MaxConnectAttempts = Mathf.Max(1, maxConnectAttemptsOverride ?? MaxConnectAttempts);
            transport.HeartbeatTimeoutMS = isWebSocket ? WssHeartbeatTimeoutMs : UdpHeartbeatTimeoutMs;
            transport.MaxPacketQueueSize = isWebSocket ? WssMaxPacketQueueSize : UdpMaxPacketQueueSize;
        }
    }

    /// <summary>
    /// 起動前の NetworkManager に付いている標準 UnityTransport を ThrottledUnityTransport へ安全に差し替える。
    /// </summary>
    private static void EnsureThrottledTransport(NetworkManager networkManager)
    {
        if (networkManager == null || networkManager.IsListening || networkManager.NetworkConfig == null) return;
        if (networkManager.NetworkConfig.NetworkTransport is ThrottledUnityTransport) return;

        if (networkManager.NetworkConfig.NetworkTransport is UnityTransport oldTransport)
        {
            var go = oldTransport.gameObject;
            var throttled = go.GetComponent<ThrottledUnityTransport>();
            if (throttled == null)
            {
                throttled = go.AddComponent<ThrottledUnityTransport>();
            }
            throttled.CopySettingsFrom(oldTransport);
            networkManager.NetworkConfig.NetworkTransport = throttled;
            UnityEngine.Object.DestroyImmediate(oldTransport);
        }
    }

    /// <summary>
    /// ホストとして NetworkManager を起動し、Relayサーバーとの双方向接続確立 (Established) を待機する。
    /// UDP等がブロックされている環境でホストが孤立しゴーストロビー化することを防ぎます。
    /// </summary>
    public async UniTask<bool> StartHostAndVerifyAsync(CancellationToken cancellationToken = default, float? timeoutSecondsOverride = null)
    {
        var networkManager = NetworkManager.Singleton;
        if (networkManager == null)
        {
            Debug.LogError("[MSM]: NetworkManager.Singleton が存在しません。");
            return false;
        }

        // MultiplayerService (WithRelayNetwork) 側で既に StartHost されている場合はそのまま接続検証へ進む
        if (!networkManager.IsListening && !networkManager.StartHost())
        {
            Debug.LogError("[MSM]: NetworkManager.StartHost() の実行に失敗しました。");
            return false;
        }

        var isConnected = await WaitForConnectionAsync(isHost: true, cancellationToken, timeoutSecondsOverride);
        if (!isConnected)
        {
            Debug.LogWarning("[MSM]: Relayホスト接続待機または疎通確認に失敗しました。");
        }

        return isConnected;
    }

    /// <summary>
    /// 専用サーバー（StartServer）として NetworkManager を起動し、Relayサーバーとの双方向接続確立 (Established) を待機する。
    /// </summary>
    public async UniTask<bool> StartServerAndVerifyAsync(CancellationToken cancellationToken = default, float? timeoutSecondsOverride = null)
    {
        var networkManager = NetworkManager.Singleton;
        if (networkManager == null)
        {
            Debug.LogError("[MSM]: NetworkManager.Singleton が存在しません。");
            return false;
        }

        // DedicatedServerRelayNetworkHandler 側で既に StartServer されている場合はそのまま接続検証へ進む
        if (!networkManager.IsListening && !networkManager.StartServer())
        {
            Debug.LogError("[MSM]: NetworkManager.StartServer() の実行に失敗しました。");
            return false;
        }

        var isConnected = await WaitForConnectionAsync(isHost: true, cancellationToken, timeoutSecondsOverride);
        if (!isConnected)
        {
            Debug.LogWarning("[MSM]: Relay専用サーバー接続待機または疎通確認に失敗しました。");
        }

        return isConnected;
    }

    /// <summary>
    /// クライアントとして NetworkManager を起動し、Relay経由でのホスト接続確立を待機する。
    /// </summary>
    public async UniTask<bool> StartClientAndVerifyAsync(CancellationToken cancellationToken = default, float? timeoutSecondsOverride = null)
    {
        var networkManager = NetworkManager.Singleton;
        if (networkManager == null)
        {
            Debug.LogError("[MSM]: NetworkManager.Singleton が存在しません。");
            return false;
        }

        // MultiplayerService (WithRelayNetwork) 側で既に StartClient されている場合はそのまま接続検証へ進む
        if (!networkManager.IsListening && !networkManager.StartClient())
        {
            Debug.LogError("[MSM]: NetworkManager.StartClient() の実行に失敗しました。");
            return false;
        }

        var isConnected = await WaitForConnectionAsync(isHost: false, cancellationToken, timeoutSecondsOverride);
        if (!isConnected)
        {
            Debug.LogWarning("[MSM]: Relayクライアント接続待機がタイムアウトまたは失敗しました。");
        }

        return isConnected;
    }

    /// <summary>
    /// NetworkManager が稼働中の場合にシャットダウンする
    /// </summary>
    public void Shutdown()
    {
        var networkManager = NetworkManager.Singleton;
        if (networkManager != null && (networkManager.IsListening || networkManager.IsServer || networkManager.IsClient))
        {
            networkManager.Shutdown();
        }
    }

    private async UniTask<bool> WaitForConnectionAsync(bool isHost, CancellationToken cancellationToken, float? timeoutSecondsOverride = null)
    {
        var networkManager = NetworkManager.Singleton;
        if (networkManager == null) return false;

        var transport = networkManager.NetworkConfig?.NetworkTransport as UnityTransport;
        float effectiveTimeout = Mathf.Max(1.0f, timeoutSecondsOverride ?? _timeoutSeconds);
        float startTime = Time.unscaledTime;

        while (Time.unscaledTime - startTime < effectiveTimeout)
        {
            if (cancellationToken.IsCancellationRequested || networkManager == null)
            {
                return false;
            }

            float elapsedTime = Time.unscaledTime - startTime;
            var status = isHost
                ? CheckHostConnectionStatus(networkManager, transport, elapsedTime)
                : CheckClientConnectionStatus(networkManager, elapsedTime);

            if (status == ConnectionCheckResult.Connected)
            {
                return true;
            }

            if (status == ConnectionCheckResult.Failed)
            {
                return false;
            }

            var isCanceled = await UniTask
                .Delay(TimeSpan.FromSeconds(CheckIntervalSeconds), ignoreTimeScale: true, cancellationToken: cancellationToken)
                .SuppressCancellationThrow();

            if (isCanceled)
            {
                return false;
            }
        }

        Debug.LogWarning($"[MSM]: Relay接続待機がタイムアウトしました ({effectiveTimeout:F1}秒)。通信が制限されている可能性があります。");
        return false;
    }

    private static ConnectionCheckResult CheckHostConnectionStatus(NetworkManager networkManager, UnityTransport transport, float elapsedTime)
    {
        if (!networkManager.IsServer || !networkManager.IsListening)
        {
            if (elapsedTime > ClientListenGracePeriodSeconds)
            {
                Debug.LogWarning("[MSM]: ホストのリスニング開始に失敗しました。");
                return ConnectionCheckResult.Failed;
            }
            return ConnectionCheckResult.Pending;
        }

        if (transport == null)
        {
            return ConnectionCheckResult.Connected;
        }

        var driver = transport.GetNetworkDriver();
        if (!driver.IsCreated)
        {
            return ConnectionCheckResult.Pending;
        }

        var relayStatus = driver.GetRelayConnectionStatus();
        switch (relayStatus)
        {
            case RelayConnectionStatus.Established:
                Debug.Log("[MSM]: ホストとRelayサーバーの双方向接続が確立されました (Established)。");
                return ConnectionCheckResult.Connected;

            case RelayConnectionStatus.NotUsingRelay:
                return ConnectionCheckResult.Connected;

            case RelayConnectionStatus.AllocationInvalid:
                Debug.LogError("[MSM]: Relayサーバーへの接続に失敗しました (AllocationInvalid)。ロビーを破棄します。");
                return ConnectionCheckResult.Failed;

            default:
                return ConnectionCheckResult.Pending;
        }
    }

    private static ConnectionCheckResult CheckClientConnectionStatus(NetworkManager networkManager, float elapsedTime)
    {
        if (networkManager.IsConnectedClient)
        {
            return ConnectionCheckResult.Connected;
        }

        // 接続試行中にリッスンが停止した場合（接続拒否・ハンドシェイク失敗など）
        if (!networkManager.IsListening && elapsedTime > ClientListenGracePeriodSeconds)
        {
            Debug.LogWarning("[MSM]: クライアント接続処理中にリッスンが停止しました。");
            return ConnectionCheckResult.Failed;
        }

        return ConnectionCheckResult.Pending;
    }

    private enum ConnectionCheckResult
    {
        Pending,
        Connected,
        Failed
    }
}
