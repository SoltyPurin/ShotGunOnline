using Cysharp.Threading.Tasks;
using System;
using System.Threading;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using UnityEngine;

/// <summary>
/// Unity Relay を使用せず、直接 IP:Port 指定で Dedicated Server / Direct Host / Direct Client を起動・検証するハンドラ。
/// </summary>
public class DirectConnectionHandler
{
    public const ushort DefaultPort = 7777;
    public const string DefaultConnectAddress = "127.0.0.1";
    public const string DefaultListenAddress = "0.0.0.0";

    private const float DefaultTimeoutSeconds = 12f;
    private const float CheckIntervalSeconds = 0.05f;
    private const float ClientListenGracePeriodSeconds = 0.8f;
    private const uint DirectUdpTickRate = 60;
    private const uint DirectWsTickRate = 20;
    private const int DirectUdpMaxPacketQueueSize = 1024;
    private const int DirectWsMaxPacketQueueSize = 2048;
    private const int DirectUdpHeartbeatTimeoutMs = 500;
    private const int DirectWsHeartbeatTimeoutMs = 2000;
    private const int DirectConnectTimeoutMs = 1000;
    private const int DirectMaxConnectAttempts = 10;

    private readonly float _timeoutSeconds;

    public DirectConnectionHandler(float timeoutSeconds = DefaultTimeoutSeconds)
    {
        _timeoutSeconds = timeoutSeconds;
    }

    /// <summary>
    /// "127.0.0.1:7777" / "127.0.0.1" / "ws://127.0.0.1:7777" 形式の入力文字列から IP・ポート・プロトコルを解析する。
    /// </summary>
    public static bool TryParseEndpoint(string rawInput, out string address, out ushort port)
    {
        return TryParseEndpoint(rawInput, out address, out port, out _);
    }

    public static bool TryParseEndpoint(string rawInput, out string address, out ushort port, out bool useWebSockets)
    {
        address = DefaultConnectAddress;
        port = DefaultPort;
        useWebSockets = false;

        if (string.IsNullOrWhiteSpace(rawInput))
        {
            return false;
        }

        string trimmed = rawInput.Trim();
        if (trimmed.StartsWith("ws://", StringComparison.OrdinalIgnoreCase))
        {
            useWebSockets = true;
            trimmed = trimmed.Substring(5).Trim();
        }
        else if (trimmed.StartsWith("wss://", StringComparison.OrdinalIgnoreCase))
        {
            useWebSockets = true;
            trimmed = trimmed.Substring(6).Trim();
        }
        else if (trimmed.StartsWith("udp://", StringComparison.OrdinalIgnoreCase))
        {
            useWebSockets = false;
            trimmed = trimmed.Substring(6).Trim();
        }

        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return false;
        }

        int colonIndex = trimmed.LastIndexOf(':');
        if (colonIndex > 0 && colonIndex < trimmed.Length - 1)
        {
            string hostPart = trimmed.Substring(0, colonIndex).Trim();
            string portPart = trimmed.Substring(colonIndex + 1).Trim();
            if (string.IsNullOrWhiteSpace(hostPart))
            {
                return false;
            }
            if (!ushort.TryParse(portPart, out ushort parsedPort) || parsedPort == 0)
            {
                return false;
            }
            address = hostPart;
            port = parsedPort;
            return true;
        }

        address = trimmed;
        port = DefaultPort;
        return true;
    }

    /// <summary>
    /// 専用サーバー（StartServer）として指定ポートで待受を開始する。
    /// </summary>
    public async UniTask<bool> StartDedicatedServerAsync(
        ushort port = DefaultPort,
        string listenAddress = DefaultListenAddress,
        bool useWebSockets = false,
        CancellationToken cancellationToken = default)
    {
        var nm = NetworkManager.Singleton;
        if (nm == null)
        {
            Debug.LogError("[DirectConn] NetworkManager.Singleton が存在しません。");
            return false;
        }

        await ShutdownIfRunningAsync(nm, cancellationToken);
        string safeListen = string.IsNullOrWhiteSpace(listenAddress) ? DefaultListenAddress : listenAddress.Trim();
        ConfigureDirectTransport(nm, DefaultConnectAddress, port, safeListen, useWebSockets);

        if (!nm.StartServer())
        {
            Debug.LogError($"[DirectConn] NetworkManager.StartServer() に失敗しました (listen={safeListen}:{port}, proto={(useWebSockets ? "WS" : "UDP")})。");
            return false;
        }

        Debug.Log($"[DirectConn] Dedicated Server を起動しました ({safeListen}:{port}, Proto={(useWebSockets ? "WS/TCP" : "UDP")}, TickRate={nm.NetworkConfig.TickRate}Hz)。");
        return true;
    }

    /// <summary>
    /// 直接接続ホスト（StartHost）として指定ポートで待受を開始する。
    /// </summary>
    public async UniTask<bool> StartDirectHostAsync(
        ushort port = DefaultPort,
        string listenAddress = DefaultListenAddress,
        bool useWebSockets = false,
        CancellationToken cancellationToken = default)
    {
        var nm = NetworkManager.Singleton;
        if (nm == null)
        {
            Debug.LogError("[DirectConn] NetworkManager.Singleton が存在しません。");
            return false;
        }

        await ShutdownIfRunningAsync(nm, cancellationToken);
        string safeListen = string.IsNullOrWhiteSpace(listenAddress) ? DefaultListenAddress : listenAddress.Trim();
        ConfigureDirectTransport(nm, DefaultConnectAddress, port, safeListen, useWebSockets);

        if (!nm.StartHost())
        {
            Debug.LogError($"[DirectConn] NetworkManager.StartHost() に失敗しました (listen={safeListen}:{port}, proto={(useWebSockets ? "WS" : "UDP")})。");
            return false;
        }

        Debug.Log($"[DirectConn] Direct Host を起動しました ({safeListen}:{port}, Proto={(useWebSockets ? "WS/TCP" : "UDP")}, TickRate={nm.NetworkConfig.TickRate}Hz)。");
        return true;
    }

    /// <summary>
    /// 指定 IP:Port へ直接クライアント接続（StartClient）し、接続確立まで待機する。
    /// </summary>
    public async UniTask<bool> StartDirectClientAsync(
        string address,
        ushort port = DefaultPort,
        bool useWebSockets = false,
        CancellationToken cancellationToken = default)
    {
        var nm = NetworkManager.Singleton;
        if (nm == null)
        {
            Debug.LogError("[DirectConn] NetworkManager.Singleton が存在しません。");
            return false;
        }

        string safeAddress = string.IsNullOrWhiteSpace(address) ? DefaultConnectAddress : address.Trim();
        await ShutdownIfRunningAsync(nm, cancellationToken);
        ConfigureDirectTransport(nm, safeAddress, port, null, useWebSockets);

        if (!nm.StartClient())
        {
            Debug.LogError($"[DirectConn] NetworkManager.StartClient() に失敗しました ({safeAddress}:{port}, proto={(useWebSockets ? "WS" : "UDP")})。");
            return false;
        }

        float startTime = Time.unscaledTime;
        while (Time.unscaledTime - startTime < _timeoutSeconds)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                nm.Shutdown();
                return false;
            }

            if (nm.IsConnectedClient)
            {
                Debug.Log($"[DirectConn] 直接接続に成功しました ({safeAddress}:{port}, Proto={(useWebSockets ? "WS/TCP" : "UDP")})。");
                return true;
            }

            if (!nm.IsListening && (Time.unscaledTime - startTime) > ClientListenGracePeriodSeconds)
            {
                Debug.LogWarning($"[DirectConn] 直接接続に失敗しました（接続拒否または到達不可: {safeAddress}:{port}）。");
                return false;
            }

            bool canceled = await UniTask
                .Delay(TimeSpan.FromSeconds(CheckIntervalSeconds), ignoreTimeScale: true, cancellationToken: cancellationToken)
                .SuppressCancellationThrow();
            if (canceled)
            {
                nm.Shutdown();
                return false;
            }
        }

        Debug.LogError($"[DirectConn] 直接接続がタイムアウトしました ({safeAddress}:{port}, {_timeoutSeconds:F0}秒)。");
        nm.Shutdown();
        return false;
    }

    private static async UniTask ShutdownIfRunningAsync(NetworkManager nm, CancellationToken ct)
    {
        if (nm.IsListening || nm.IsServer || nm.IsClient)
        {
            nm.Shutdown();
            await UniTask.Yield(PlayerLoopTiming.Update, ct).SuppressCancellationThrow();
        }
    }

    private static void ConfigureDirectTransport(NetworkManager nm, string connectAddress, ushort port, string listenAddress, bool useWebSockets)
    {
        if (nm == null || nm.NetworkConfig == null) return;

        if (!nm.IsListening)
        {
            nm.NetworkConfig.TickRate = useWebSockets ? DirectWsTickRate : DirectUdpTickRate;
            EnsureThrottledTransport(nm);
        }

        if (nm.NetworkConfig.NetworkTransport is UnityTransport transport)
        {
            transport.UseWebSockets = useWebSockets;
            transport.ConnectTimeoutMS = DirectConnectTimeoutMs;
            transport.MaxConnectAttempts = DirectMaxConnectAttempts;
            transport.HeartbeatTimeoutMS = useWebSockets ? DirectWsHeartbeatTimeoutMs : DirectUdpHeartbeatTimeoutMs;
            transport.MaxPacketQueueSize = useWebSockets ? DirectWsMaxPacketQueueSize : DirectUdpMaxPacketQueueSize;

            if (string.IsNullOrEmpty(listenAddress))
            {
                transport.SetConnectionData(connectAddress, port);
            }
            else
            {
                transport.SetConnectionData(connectAddress, port, listenAddress);
            }
        }
    }

    private static void EnsureThrottledTransport(NetworkManager nm)
    {
        if (nm == null || nm.IsListening || nm.NetworkConfig == null) return;
        if (nm.NetworkConfig.NetworkTransport is ThrottledUnityTransport) return;

        if (nm.NetworkConfig.NetworkTransport is UnityTransport oldTransport)
        {
            var go = oldTransport.gameObject;
            var throttled = go.GetComponent<ThrottledUnityTransport>();
            if (throttled == null)
            {
                throttled = go.AddComponent<ThrottledUnityTransport>();
            }
            throttled.CopySettingsFrom(oldTransport);
            nm.NetworkConfig.NetworkTransport = throttled;
            UnityEngine.Object.DestroyImmediate(oldTransport);
        }
    }
}
