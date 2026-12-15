using Cysharp.Threading.Tasks;
using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

/// <summary>
/// Dedicated Server がクエリポート上で返す軽量メタデータ JSON 構造。
/// </summary>
[Serializable]
public struct DedicatedServerMetadata
{
    public string protocol;
    public int port;
    public int tickRate;
    public string name;
    public string mode;
    public int players;
    public int maxPlayers;
    public bool inGame;
    public string version;

    public uint ResolveTickRate(uint fallback = RelayConnectionHandler.DefaultTickRate)
    {
        return tickRate >= 10 && tickRate <= 120 ? (uint)tickRate : fallback;
    }

    public bool TryGetUseWebSockets(out bool useWebSockets)
    {
        if (!string.IsNullOrWhiteSpace(protocol))
        {
            string p = protocol.Trim().ToLowerInvariant();
            if (p == "ws" || p == "wss" || p == "tcp" || p == "websocket")
            {
                useWebSockets = true;
                return true;
            }
            if (p == "udp" || p == "dtls")
            {
                useWebSockets = false;
                return true;
            }
        }

        useWebSockets = false;
        return false;
    }
}

/// <summary>
/// Dedicated Server 側で軽量 TCP メタデータ応答エンドポイントを提供するクラス。
/// ゲームポートと別ポート（既定: ゲームポート + 1）で待受し、接続元へ JSON メタデータを 1 行返して即切断する。
/// </summary>
public sealed class DedicatedServerMetadataServer : IDisposable
{
    private const int WriteTimeoutMs = 1500;

    private TcpListener _listener;
    private CancellationTokenSource _cts;
    private volatile byte[] _cachedPayloadBytes = Array.Empty<byte>();
    private ushort _boundPort;

    public bool IsRunning => _listener != null;
    public ushort BoundPort => _boundPort;

    /// <summary>
    /// ゲームポートから既定のメタデータクエリポート（port + 1）を算出する。
    /// </summary>
    public static ushort ResolveDefaultQueryPort(ushort gamePort)
    {
        return gamePort > 0 && gamePort < ushort.MaxValue
            ? (ushort)(gamePort + 1)
            : (ushort)0;
    }

    public bool Start(string bindAddress, ushort queryPort, DedicatedServerMetadata initialMetadata)
    {
        Stop();

        if (queryPort == 0)
        {
            return false;
        }

        UpdateMetadata(initialMetadata);

        try
        {
            IPAddress ip = IPAddress.Any;
            if (!string.IsNullOrWhiteSpace(bindAddress) &&
                !string.Equals(bindAddress.Trim(), "0.0.0.0", StringComparison.Ordinal))
            {
                if (!IPAddress.TryParse(bindAddress.Trim(), out ip))
                {
                    ip = IPAddress.Any;
                }
            }

            _listener = new TcpListener(ip, queryPort);
            _listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            _listener.Start(16);
            _boundPort = queryPort;
            _cts = new CancellationTokenSource();

            var token = _cts.Token;
            Task.Run(() => AcceptLoopAsync(_listener, token), token);
            return true;
        }
        catch (Exception ex)
        {
            ServerConsoleLog.Warn($"Metadata query port {queryPort} failed to bind: {ex.Message}");
            Stop();
            return false;
        }
    }

    /// <summary>
    /// メインスレッドから最新サーバー状態を JSON バイト列キャッシュへ反映する（スレッドセーフ）。
    /// </summary>
    public void UpdateMetadata(DedicatedServerMetadata metadata)
    {
        string json = JsonUtility.ToJson(metadata) + "\n";
        _cachedPayloadBytes = Encoding.UTF8.GetBytes(json);
    }

    public void Stop()
    {
        if (_cts != null)
        {
            try
            {
                _cts.Cancel();
            }
            catch
            {
                // 無視
            }
            _cts.Dispose();
            _cts = null;
        }

        if (_listener != null)
        {
            try
            {
                _listener.Stop();
            }
            catch
            {
                // 無視
            }
            _listener = null;
        }

        _boundPort = 0;
    }

    public void Dispose()
    {
        Stop();
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client = null;
            try
            {
                client = await listener.AcceptTcpClientAsync();
                _ = Task.Run(() => HandleClientAsync(client), CancellationToken.None);
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException)
            {
                if (ct.IsCancellationRequested) break;
            }
            catch
            {
                client?.Dispose();
                if (ct.IsCancellationRequested) break;
            }
        }
    }

    private async Task HandleClientAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                client.NoDelay = true;
                client.SendTimeout = WriteTimeoutMs;
                byte[] payload = _cachedPayloadBytes;
                if (payload != null && payload.Length > 0)
                {
                    using var stream = client.GetStream();
                    await stream.WriteAsync(payload, 0, payload.Length);
                    await stream.FlushAsync();
                }
            }
            catch
            {
                // クライアント切断・タイムアウトは無視
            }
        }
    }
}

/// <summary>
/// クライアント側で Dedicated Server のメタデータクエリポートへ短時間問い合わせるヘルパー。
/// </summary>
public static class DedicatedServerMetadataClient
{
    public const int DefaultTimeoutMs = 900;
    private const int MaxResponseBytes = 2048;

    public static async UniTask<(bool Success, DedicatedServerMetadata Metadata)> TryQueryAsync(
        string address,
        ushort gamePort,
        int timeoutMs = DefaultTimeoutMs,
        CancellationToken cancellationToken = default)
    {
        ushort queryPort = DedicatedServerMetadataServer.ResolveDefaultQueryPort(gamePort);
        if (string.IsNullOrWhiteSpace(address) || queryPort == 0)
        {
            return (false, default);
        }

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        linkedCts.CancelAfter(Mathf.Clamp(timeoutMs, 200, 5000));

        try
        {
            var result = await Task.Run(() => QueryCoreAsync(address.Trim(), queryPort, linkedCts.Token), linkedCts.Token);
            return result;
        }
        catch
        {
            return (false, default);
        }
    }

    private static async Task<(bool Success, DedicatedServerMetadata Metadata)> QueryCoreAsync(
        string address,
        ushort queryPort,
        CancellationToken ct)
    {
        using var client = new TcpClient();
        using var cancelReg = ct.Register(() =>
        {
            try { client.Close(); } catch { }
        });

        try
        {
            await client.ConnectAsync(address, queryPort);
            if (ct.IsCancellationRequested) return (false, default);

            using var stream = client.GetStream();
            var buffer = new byte[MaxResponseBytes];
            int totalRead = 0;

            while (totalRead < buffer.Length && !ct.IsCancellationRequested)
            {
                int read = await stream.ReadAsync(buffer, totalRead, buffer.Length - totalRead, ct);
                if (read <= 0) break;
                totalRead += read;

                // 改行を受信したら完了
                if (Array.IndexOf(buffer, (byte)'\n', totalRead - read, read) >= 0)
                {
                    break;
                }
            }

            if (totalRead <= 0)
            {
                return (false, default);
            }

            string json = Encoding.UTF8.GetString(buffer, 0, totalRead).Trim();
            if (string.IsNullOrEmpty(json) || json[0] != '{')
            {
                return (false, default);
            }

            var metadata = JsonUtility.FromJson<DedicatedServerMetadata>(json);
            if (!metadata.TryGetUseWebSockets(out _))
            {
                return (false, default);
            }

            return (true, metadata);
        }
        catch
        {
            return (false, default);
        }
    }
}
