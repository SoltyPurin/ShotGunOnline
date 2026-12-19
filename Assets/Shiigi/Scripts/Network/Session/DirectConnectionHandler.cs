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
    public const uint DefaultTickRate = RelayConnectionHandler.DefaultTickRate;

    private const float DefaultTimeoutSeconds = 12f;
    private const float AutoFallbackUdpTimeoutSeconds = 3.0f;
    private const int AutoFallbackUdpMaxConnectAttempts = 3;
    private const float AutoFallbackTcpTimeoutSeconds = 9.0f;
    private const int AutoFallbackTcpMaxConnectAttempts = 8;
    private const float CheckIntervalSeconds = 0.05f;
    private const float ClientListenGracePeriodSeconds = 0.8f;
    private const int DirectUdpMaxPacketQueueSize = 1024;
    private const int DirectWsMaxPacketQueueSize = 2048;
    private const int DirectUdpHeartbeatTimeoutMs = 1500;
    private const int DirectWsHeartbeatTimeoutMs = 3500;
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
        return TryParseEndpoint(rawInput, out address, out port, out useWebSockets, out _);
    }

    public static bool TryParseEndpoint(string rawInput, out string address, out ushort port, out bool useWebSockets, out bool isProtocolExplicit)
    {
        address = DefaultConnectAddress;
        port = DefaultPort;
        useWebSockets = false;
        isProtocolExplicit = false;

        if (string.IsNullOrWhiteSpace(rawInput))
        {
            return false;
        }

        string trimmed = rawInput.Trim();
        if (trimmed.StartsWith("ws://", StringComparison.OrdinalIgnoreCase))
        {
            useWebSockets = true;
            isProtocolExplicit = true;
            trimmed = trimmed.Substring(5).Trim();
        }
        else if (trimmed.StartsWith("wss://", StringComparison.OrdinalIgnoreCase))
        {
            useWebSockets = true;
            isProtocolExplicit = true;
            trimmed = trimmed.Substring(6).Trim();
        }
        else if (trimmed.StartsWith("udp://", StringComparison.OrdinalIgnoreCase))
        {
            useWebSockets = false;
            isProtocolExplicit = true;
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
            ServerConsoleLog.Error($"NetworkManager.StartServer() failed (listen={safeListen}:{port}, proto={(useWebSockets ? "WS" : "UDP")}).");
            return false;
        }

        ServerConsoleLog.Info($"Dedicated Server bound on {safeListen}:{port} (proto={(useWebSockets ? "WS/TCP" : "UDP")}, {nm.NetworkConfig.TickRate}Hz)");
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
    public UniTask<bool> StartDirectClientAsync(
        string address,
        ushort port = DefaultPort,
        bool useWebSockets = false,
        CancellationToken cancellationToken = default)
    {
        return StartDirectClientInternalAsync(
            address,
            port,
            useWebSockets,
            _timeoutSeconds,
            DirectMaxConnectAttempts,
            cancellationToken);
    }

    /// <summary>
    /// プロトコルモードに応じて直接クライアント接続を行う。
    /// Auto の場合は短時間 UDP で試行し、失敗したら自動で WS/TCP へフォールバックする。
    /// </summary>
    public async UniTask<(bool Connected, bool UsedWebSockets)> StartDirectClientWithModeAsync(
        string address,
        ushort port,
        DirectConnectionProtocolMode protocolMode,
        Action<bool> onProtocolAttempt = null,
        CancellationToken cancellationToken = default)
    {
        if (protocolMode == DirectConnectionProtocolMode.Udp)
        {
            onProtocolAttempt?.Invoke(false);
            bool ok = await StartDirectClientInternalAsync(address, port, useWebSockets: false, _timeoutSeconds, DirectMaxConnectAttempts, cancellationToken);
            return (ok, false);
        }

        if (protocolMode == DirectConnectionProtocolMode.Tcp)
        {
            onProtocolAttempt?.Invoke(true);
            bool ok = await StartDirectClientInternalAsync(address, port, useWebSockets: true, _timeoutSeconds, DirectMaxConnectAttempts, cancellationToken);
            return (ok, true);
        }

        // Auto: まず軽量メタデータポートへ短時間問い合わせてプロトコルを判別
        var (metaOk, metadata) = await DedicatedServerMetadataClient.TryQueryAsync(
            address,
            port,
            DedicatedServerMetadataClient.DefaultTimeoutMs,
            cancellationToken);
        if (cancellationToken.IsCancellationRequested)
        {
            return (false, false);
        }

        if (metaOk && metadata.TryGetUseWebSockets(out bool detectedUseWs))
        {
            uint resolvedTickRate = metadata.ResolveTickRate(DefaultTickRate);
            Debug.Log($"[DirectConn] サーバーメタデータからプロトコルを判別しました: {(detectedUseWs ? "WS/TCP" : "UDP")}, TickRate={resolvedTickRate}Hz (Server='{metadata.name}', Mode={metadata.mode}, Players={metadata.players}/{metadata.maxPlayers})");
            onProtocolAttempt?.Invoke(detectedUseWs);
            bool directOk = await StartDirectClientInternalAsync(
                address,
                port,
                useWebSockets: detectedUseWs,
                _timeoutSeconds,
                DirectMaxConnectAttempts,
                cancellationToken,
                resolvedTickRate);
            return (directOk, detectedUseWs);
        }

        // メタデータが取得できなかった場合は短時間 UDP → WS/TCP へ自動フォールバック
        Debug.Log($"[DirectConn] メタデータ未取得のため UDP → WS/TCP フォールバックで接続します ({address}:{port})。");
        onProtocolAttempt?.Invoke(false);
        bool udpOk = await StartDirectClientInternalAsync(
            address,
            port,
            useWebSockets: false,
            AutoFallbackUdpTimeoutSeconds,
            AutoFallbackUdpMaxConnectAttempts,
            cancellationToken);
        if (udpOk)
        {
            return (true, false);
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return (false, false);
        }

        Debug.Log($"[DirectConn] UDP 接続に応答がないため WS/TCP へフォールバックします ({address}:{port})。");
        onProtocolAttempt?.Invoke(true);
        bool tcpOk = await StartDirectClientInternalAsync(
            address,
            port,
            useWebSockets: true,
            AutoFallbackTcpTimeoutSeconds,
            AutoFallbackTcpMaxConnectAttempts,
            cancellationToken);
        return (tcpOk, true);
    }

    private async UniTask<bool> StartDirectClientInternalAsync(
        string address,
        ushort port,
        bool useWebSockets,
        float timeoutSeconds,
        int maxConnectAttempts,
        CancellationToken cancellationToken,
        uint tickRate = DefaultTickRate)
    {
        var nm = NetworkManager.Singleton;
        if (nm == null)
        {
            Debug.LogError("[DirectConn] NetworkManager.Singleton が存在しません。");
            return false;
        }

        string safeAddress = string.IsNullOrWhiteSpace(address) ? DefaultConnectAddress : address.Trim();
        await ShutdownIfRunningAsync(nm, cancellationToken);
        ConfigureDirectTransport(nm, safeAddress, port, null, useWebSockets, maxConnectAttempts, tickRate);

        if (!nm.StartClient())
        {
            Debug.LogError($"[DirectConn] NetworkManager.StartClient() に失敗しました ({safeAddress}:{port}, proto={(useWebSockets ? "WS" : "UDP")})。");
            return false;
        }

        float effectiveTimeout = Mathf.Max(1.0f, timeoutSeconds);
        float startTime = Time.unscaledTime;
        while (Time.unscaledTime - startTime < effectiveTimeout)
        {
            if (nm == null)
            {
                return false;
            }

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
                Debug.LogWarning($"[DirectConn] 直接接続に失敗しました（接続拒否または到達不可: {safeAddress}:{port}, Proto={(useWebSockets ? "WS/TCP" : "UDP")}）。");
                nm.Shutdown();
                return false;
            }

            bool canceled = await UniTask
                .Delay(TimeSpan.FromSeconds(CheckIntervalSeconds), ignoreTimeScale: true, cancellationToken: cancellationToken)
                .SuppressCancellationThrow();
            if (canceled)
            {
                if (nm != null) nm.Shutdown();
                return false;
            }
        }

        Debug.LogWarning($"[DirectConn] 直接接続がタイムアウトしました ({safeAddress}:{port}, Proto={(useWebSockets ? "WS/TCP" : "UDP")}, {effectiveTimeout:F1}秒)。");
        if (nm != null) nm.Shutdown();
        return false;
    }

    private static async UniTask ShutdownIfRunningAsync(NetworkManager nm, CancellationToken ct)
    {
        if (nm == null) return;
        if (nm.IsListening || nm.IsServer || nm.IsClient || nm.ShutdownInProgress)
        {
            if (!nm.ShutdownInProgress)
            {
                nm.Shutdown();
            }
            float deadline = Time.realtimeSinceStartup + 1.5f;
            while (nm != null && nm.ShutdownInProgress && Time.realtimeSinceStartup < deadline)
            {
                bool canceled = await UniTask.Yield(PlayerLoopTiming.Update, ct).SuppressCancellationThrow();
                if (canceled) return;
            }
            if (!ct.IsCancellationRequested)
            {
                await UniTask.Yield(PlayerLoopTiming.Update, ct).SuppressCancellationThrow();
            }
        }
    }

    private static void ConfigureDirectTransport(
        NetworkManager nm,
        string connectAddress,
        ushort port,
        string listenAddress,
        bool useWebSockets,
        int maxConnectAttempts = DirectMaxConnectAttempts,
        uint tickRate = DefaultTickRate)
    {
        if (nm == null || nm.NetworkConfig == null) return;

        if (!nm.IsListening)
        {
            uint safeTickRate = tickRate >= 10 && tickRate <= 120 ? tickRate : DefaultTickRate;
            nm.NetworkConfig.TickRate = safeTickRate;
            EnsureThrottledTransport(nm);
        }

        if (nm.NetworkConfig.NetworkTransport is UnityTransport transport)
        {
            transport.UseWebSockets = useWebSockets;
            transport.ConnectTimeoutMS = DirectConnectTimeoutMs;
            transport.MaxConnectAttempts = Mathf.Max(1, maxConnectAttempts);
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
