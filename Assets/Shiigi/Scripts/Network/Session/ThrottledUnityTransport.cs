using System;
using System.Buffers;
using System.Collections.Generic;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using UnityEngine;

/// <summary>
/// UnityTransport を拡張し、送受信トラフィックの可視化と WSS (TCP/Relay) 専用の送信レート制限（安全弁）を提供する。
/// - UDP (DTLS) 時：制限せず計測のみ行い、低遅延を維持する。
/// - WSS (TCP) 時：
///   - Unreliable（位置同期・演出等）は瞬間バースト超過分を安全にドロップして Relay 切断を防止。
///   - Reliable（Spawn/Despawn/状態等）は捨てずに順序保証キューへ積み、時間ベースで平準化送信（ペーシング）する。
/// </summary>
public class ThrottledUnityTransport : UnityTransport
{
    // WSS (TCP) 専用のクライアント別帯域・メッセージ数リミット（時間ベースで FPS 非依存）
    private const float WssReliableBytesPerSecond = 24f * 1024f;
    private const float WssReliableBurstBytes = 8f * 1024f;
    private const float WssReliableMsgsPerSecond = 160f;
    private const float WssReliableBurstMsgs = 24f;

    private const float WssUnreliableBytesPerSecond = 16f * 1024f;
    private const float WssUnreliableBurstBytes = 4f * 1024f;
    private const float WssUnreliableMsgsPerSecond = 120f;
    private const float WssUnreliableBurstMsgs = 16f;

    private const int MaxReliableQueueCountPerClient = 512;
    private const int MaxReliableQueueBytesPerClient = 256 * 1024;

    private struct QueuedReliablePacket
    {
        public byte[] Data;
        public int Length;
        public NetworkDelivery Delivery;
    }

    private sealed class ClientThrottleBucket
    {
        public readonly Queue<QueuedReliablePacket> ReliableQueue = new Queue<QueuedReliablePacket>(32);
        public int ReliableQueueBytes;
        public float RelByteTokens = WssReliableBurstBytes;
        public float RelMsgTokens = WssReliableBurstMsgs;
        public float UnrelByteTokens = WssUnreliableBurstBytes;
        public float UnrelMsgTokens = WssUnreliableBurstMsgs;
    }

    private readonly Dictionary<ulong, ClientThrottleBucket> _clientBuckets = new Dictionary<ulong, ClientThrottleBucket>(8);
    private readonly List<ulong> _clientIdScratch = new List<ulong>(8);
    private int _totalReliableQueueCount;
    private int _totalReliableQueueBytes;
    private float _lastTokenUpdateTime = 0f;
    private bool _isTransportActive;
    private NetworkManager _boundNetworkManager;

    // 1秒ごとの送信メトリクス（診断ログ用）
    private float _metricsWindowStart = 0f;
    private int _curTxBytes;
    private int _curTxMessages;
    private int _curRelBytes;
    private int _curUnrelBytes;
    private int _curDroppedUnrel;
    private int _curMaxPayloadBytes;

    public int LastSecondTxBytes { get; private set; }
    public int LastSecondTxMessages { get; private set; }
    public int LastSecondReliableBytes { get; private set; }
    public int LastSecondUnreliableBytes { get; private set; }
    public int LastSecondDroppedUnreliable { get; private set; }
    public int LastSecondMaxPayloadBytes { get; private set; }
    public int PendingReliableQueueCount => _totalReliableQueueCount;
    public int PendingReliableQueueBytes => _totalReliableQueueBytes;

    /// <summary>
    /// 既存の UnityTransport から基本設定をコピーする（実行時の安全な差し替え用）。
    /// </summary>
    public void CopySettingsFrom(UnityTransport source)
    {
        if (source == null || source == this) return;

        ConnectionData = source.ConnectionData;
        MaxPacketQueueSize = source.MaxPacketQueueSize;
        MaxPayloadSize = source.MaxPayloadSize;
        HeartbeatTimeoutMS = source.HeartbeatTimeoutMS;
        ConnectTimeoutMS = source.ConnectTimeoutMS;
        MaxConnectAttempts = source.MaxConnectAttempts;
        DisconnectTimeoutMS = source.DisconnectTimeoutMS;
        UseWebSockets = source.UseWebSockets;
    }

    public override void Initialize(NetworkManager networkManager = null)
    {
        _boundNetworkManager = networkManager;
        _isTransportActive = false;
        ResetThrottleState();
        base.Initialize(networkManager);
    }

    public override bool StartClient()
    {
        bool started = base.StartClient();
        _isTransportActive = started;
        return started;
    }

    public override bool StartServer()
    {
        bool started = base.StartServer();
        _isTransportActive = started;
        return started;
    }

    public override void DisconnectRemoteClient(ulong clientId)
    {
        ClearClientBucket(clientId);
        base.DisconnectRemoteClient(clientId);
    }

    public override void Shutdown()
    {
        _isTransportActive = false;
        ResetThrottleState();
        base.Shutdown();
    }

    private void OnDestroy()
    {
        _isTransportActive = false;
        ReturnAllQueuedBuffers();

        // NetworkManager.Shutdown() 完了前に通信エラー等で破棄された場合でも、
        // UnityTransport 内部の NetworkDriver (NativeCollection) がリークしないよう確実に解放する。
        try
        {
            if (GetNetworkDriver().IsCreated)
            {
                base.Shutdown();
            }
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[ThrottledUnityTransport]: OnDestroy 時の安全シャットダウン中に例外: {ex.Message}");
        }
    }

    private void ReturnAllQueuedBuffers()
    {
        foreach (var kvp in _clientBuckets)
        {
            var queue = kvp.Value.ReliableQueue;
            while (queue.Count > 0)
            {
                var pkt = queue.Dequeue();
                if (pkt.Data != null)
                {
                    ArrayPool<byte>.Shared.Return(pkt.Data);
                }
            }
            kvp.Value.ReliableQueueBytes = 0;
        }
        _clientBuckets.Clear();
        _totalReliableQueueCount = 0;
        _totalReliableQueueBytes = 0;
    }

    private void ClearClientBucket(ulong clientId)
    {
        if (!_clientBuckets.TryGetValue(clientId, out var bucket)) return;

        int removedCount = bucket.ReliableQueue.Count;
        int removedBytes = bucket.ReliableQueueBytes;
        while (bucket.ReliableQueue.Count > 0)
        {
            var pkt = bucket.ReliableQueue.Dequeue();
            if (pkt.Data != null)
            {
                ArrayPool<byte>.Shared.Return(pkt.Data);
            }
        }
        bucket.ReliableQueueBytes = 0;
        _totalReliableQueueCount = Mathf.Max(0, _totalReliableQueueCount - removedCount);
        _totalReliableQueueBytes = Mathf.Max(0, _totalReliableQueueBytes - removedBytes);
        _clientBuckets.Remove(clientId);
    }

    private ClientThrottleBucket GetOrCreateBucket(ulong clientId)
    {
        if (!_clientBuckets.TryGetValue(clientId, out var bucket))
        {
            bucket = new ClientThrottleBucket();
            _clientBuckets[clientId] = bucket;
        }
        return bucket;
    }

    private void ResetThrottleState()
    {
        ReturnAllQueuedBuffers();
        _lastTokenUpdateTime = Time.unscaledTime;
        _metricsWindowStart = Time.unscaledTime;
        _curTxBytes = 0;
        _curTxMessages = 0;
        _curRelBytes = 0;
        _curUnrelBytes = 0;
        _curDroppedUnrel = 0;
        _curMaxPayloadBytes = 0;
    }

    private void Update()
    {
        float now = Time.unscaledTime;
        UpdateMetricsWindow(now);

        if (!_isTransportActive || !UseWebSockets) return;

        var nm = _boundNetworkManager != null ? _boundNetworkManager : NetworkManager.Singleton;
        if (nm != null && !nm.IsListening)
        {
            _isTransportActive = false;
            ReturnAllQueuedBuffers();
            return;
        }

        RefillTokens(now);
        FlushReliableQueue(nm);
    }

    public override void Send(ulong clientId, ArraySegment<byte> payload, NetworkDelivery networkDelivery)
    {
        float now = Time.unscaledTime;
        UpdateMetricsWindow(now);

        int byteCount = payload.Count;
        bool isReliable = IsReliableDelivery(networkDelivery);

        if (!UseWebSockets)
        {
            RecordActualSend(byteCount, isReliable);
            base.Send(clientId, payload, networkDelivery);
            return;
        }

        RefillTokens(now);
        var bucket = GetOrCreateBucket(clientId);

        if (isReliable)
        {
            // 既にこのクライアント宛のキューに待機がある場合は順序逆転を防ぐため末尾へ積む
            if (bucket.ReliableQueue.Count == 0 && bucket.RelByteTokens >= byteCount && bucket.RelMsgTokens >= 1f)
            {
                bucket.RelByteTokens -= byteCount;
                bucket.RelMsgTokens -= 1f;
                RecordActualSend(byteCount, isReliable: true);
                base.Send(clientId, payload, networkDelivery);
                return;
            }

            // キュー上限を超えた場合はこれ以上のメモリ肥大化を防ぐ
            if (bucket.ReliableQueue.Count >= MaxReliableQueueCountPerClient ||
                bucket.ReliableQueueBytes + byteCount > MaxReliableQueueBytesPerClient)
            {
                Debug.LogWarning($"[ThrottledUnityTransport] WSS Reliable キュー上限超過のため送信を破棄しました (clientId={clientId}, count={bucket.ReliableQueue.Count}, bytes={bucket.ReliableQueueBytes})");
                return;
            }

            // バジェット超過分は ArrayPool から借用してコピー保持し、次フレーム以降へ平準化送信する
            byte[] copy = byteCount > 0 ? ArrayPool<byte>.Shared.Rent(byteCount) : Array.Empty<byte>();
            if (payload.Array != null && byteCount > 0)
            {
                Buffer.BlockCopy(payload.Array, payload.Offset, copy, 0, byteCount);
            }
            bucket.ReliableQueue.Enqueue(new QueuedReliablePacket
            {
                Data = copy,
                Length = byteCount,
                Delivery = networkDelivery
            });
            bucket.ReliableQueueBytes += byteCount;
            _totalReliableQueueCount++;
            _totalReliableQueueBytes += byteCount;
            return;
        }

        // Unreliable は瞬間バースト超過分を安全にドロップして WSS/Relay 切断を防ぐ
        if (bucket.UnrelByteTokens >= byteCount && bucket.UnrelMsgTokens >= 1f)
        {
            bucket.UnrelByteTokens -= byteCount;
            bucket.UnrelMsgTokens -= 1f;
            RecordActualSend(byteCount, isReliable: false);
            base.Send(clientId, payload, networkDelivery);
        }
        else
        {
            _curDroppedUnrel++;
        }
    }

    private void FlushReliableQueue(NetworkManager nm)
    {
        if (_totalReliableQueueCount <= 0 || _clientBuckets.Count == 0) return;

        bool isServer = nm != null && nm.IsServer;
        _clientIdScratch.Clear();
        foreach (ulong cid in _clientBuckets.Keys)
        {
            _clientIdScratch.Add(cid);
        }

        for (int i = 0; i < _clientIdScratch.Count; i++)
        {
            ulong clientId = _clientIdScratch[i];
            if (!_clientBuckets.TryGetValue(clientId, out var bucket)) continue;

            // サーバー側で既に切断済みのクライアント宛キューは破棄する
            if (isServer && clientId != ServerClientId && nm.ConnectedClients != null && !nm.ConnectedClients.ContainsKey(clientId))
            {
                ClearClientBucket(clientId);
                continue;
            }

            while (bucket.ReliableQueue.Count > 0)
            {
                var next = bucket.ReliableQueue.Peek();
                // 1パケットがバースト上限より大きい巨大Reliableメッセージも詰まらないよう、満タン時なら通す
                bool canSendLarge = next.Length > WssReliableBurstBytes && bucket.RelByteTokens >= WssReliableBurstBytes * 0.9f;
                if (!canSendLarge && (bucket.RelByteTokens < next.Length || bucket.RelMsgTokens < 1f))
                {
                    break;
                }

                bucket.ReliableQueue.Dequeue();
                bucket.ReliableQueueBytes = Mathf.Max(0, bucket.ReliableQueueBytes - next.Length);
                _totalReliableQueueCount = Mathf.Max(0, _totalReliableQueueCount - 1);
                _totalReliableQueueBytes = Mathf.Max(0, _totalReliableQueueBytes - next.Length);
                bucket.RelByteTokens = Mathf.Max(0f, bucket.RelByteTokens - next.Length);
                bucket.RelMsgTokens = Mathf.Max(0f, bucket.RelMsgTokens - 1f);

                RecordActualSend(next.Length, isReliable: true);
                try
                {
                    base.Send(clientId, new ArraySegment<byte>(next.Data, 0, next.Length), next.Delivery);
                }
                finally
                {
                    if (next.Data != null && next.Data.Length > 0)
                    {
                        ArrayPool<byte>.Shared.Return(next.Data);
                    }
                }
            }
        }
    }

    private void RefillTokens(float now)
    {
        float dt = Mathf.Clamp(now - _lastTokenUpdateTime, 0f, 0.25f);
        _lastTokenUpdateTime = now;
        if (dt <= 0f) return;

        foreach (var kvp in _clientBuckets)
        {
            var bucket = kvp.Value;
            bucket.RelByteTokens = Mathf.Min(WssReliableBurstBytes, bucket.RelByteTokens + WssReliableBytesPerSecond * dt);
            bucket.RelMsgTokens = Mathf.Min(WssReliableBurstMsgs, bucket.RelMsgTokens + WssReliableMsgsPerSecond * dt);
            bucket.UnrelByteTokens = Mathf.Min(WssUnreliableBurstBytes, bucket.UnrelByteTokens + WssUnreliableBytesPerSecond * dt);
            bucket.UnrelMsgTokens = Mathf.Min(WssUnreliableBurstMsgs, bucket.UnrelMsgTokens + WssUnreliableMsgsPerSecond * dt);
        }
    }

    private void RecordActualSend(int byteCount, bool isReliable)
    {
        _curTxBytes += byteCount;
        _curTxMessages++;
        if (isReliable) _curRelBytes += byteCount;
        else _curUnrelBytes += byteCount;
        if (byteCount > _curMaxPayloadBytes) _curMaxPayloadBytes = byteCount;
    }

    private void UpdateMetricsWindow(float now)
    {
        if (now - _metricsWindowStart < 1.0f) return;

        LastSecondTxBytes = _curTxBytes;
        LastSecondTxMessages = _curTxMessages;
        LastSecondReliableBytes = _curRelBytes;
        LastSecondUnreliableBytes = _curUnrelBytes;
        LastSecondDroppedUnreliable = _curDroppedUnrel;
        LastSecondMaxPayloadBytes = _curMaxPayloadBytes;

        _curTxBytes = 0;
        _curTxMessages = 0;
        _curRelBytes = 0;
        _curUnrelBytes = 0;
        _curDroppedUnrel = 0;
        _curMaxPayloadBytes = 0;
        _metricsWindowStart = now;
    }

    private static bool IsReliableDelivery(NetworkDelivery delivery)
    {
        return delivery == NetworkDelivery.Reliable
            || delivery == NetworkDelivery.ReliableSequenced
            || delivery == NetworkDelivery.ReliableFragmentedSequenced;
    }
}
