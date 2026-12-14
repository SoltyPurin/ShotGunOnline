using System;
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
    // WSS (TCP) 専用の帯域・メッセージ数リミット（時間ベースで FPS 非依存）
    private const float WssReliableBytesPerSecond = 24f * 1024f;
    private const float WssReliableBurstBytes = 8f * 1024f;
    private const float WssReliableMsgsPerSecond = 160f;
    private const float WssReliableBurstMsgs = 24f;

    private const float WssUnreliableBytesPerSecond = 16f * 1024f;
    private const float WssUnreliableBurstBytes = 4f * 1024f;
    private const float WssUnreliableMsgsPerSecond = 120f;
    private const float WssUnreliableBurstMsgs = 16f;

    private struct QueuedReliablePacket
    {
        public ulong ClientId;
        public byte[] Data;
        public int Length;
        public NetworkDelivery Delivery;
    }

    private readonly Queue<QueuedReliablePacket> _reliableQueue = new Queue<QueuedReliablePacket>(64);
    private int _reliableQueueBytes = 0;

    // トークンバケット残量
    private float _relByteTokens = WssReliableBurstBytes;
    private float _relMsgTokens = WssReliableBurstMsgs;
    private float _unrelByteTokens = WssUnreliableBurstBytes;
    private float _unrelMsgTokens = WssUnreliableBurstMsgs;
    private float _lastTokenUpdateTime = 0f;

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
    public int PendingReliableQueueCount => _reliableQueue.Count;
    public int PendingReliableQueueBytes => _reliableQueueBytes;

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
        ResetThrottleState();
        base.Initialize(networkManager);
    }

    public override void Shutdown()
    {
        ResetThrottleState();
        base.Shutdown();
    }

    private void ResetThrottleState()
    {
        _reliableQueue.Clear();
        _reliableQueueBytes = 0;
        _relByteTokens = WssReliableBurstBytes;
        _relMsgTokens = WssReliableBurstMsgs;
        _unrelByteTokens = WssUnreliableBurstBytes;
        _unrelMsgTokens = WssUnreliableBurstMsgs;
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

        if (!UseWebSockets) return;

        RefillTokens(now);
        FlushReliableQueue();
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

        if (isReliable)
        {
            // 既にキューに待機がある場合は順序逆転を防ぐため末尾へ積む
            if (_reliableQueue.Count == 0 && _relByteTokens >= byteCount && _relMsgTokens >= 1f)
            {
                _relByteTokens -= byteCount;
                _relMsgTokens -= 1f;
                RecordActualSend(byteCount, isReliable: true);
                base.Send(clientId, payload, networkDelivery);
                return;
            }

            // バジェット超過分は捨てずにコピー保持し、次フレーム以降へ平準化送信する
            byte[] copy = new byte[byteCount];
            if (payload.Array != null && byteCount > 0)
            {
                Buffer.BlockCopy(payload.Array, payload.Offset, copy, 0, byteCount);
            }
            _reliableQueue.Enqueue(new QueuedReliablePacket
            {
                ClientId = clientId,
                Data = copy,
                Length = byteCount,
                Delivery = networkDelivery
            });
            _reliableQueueBytes += byteCount;
            return;
        }

        // Unreliable は瞬間バースト超過分を安全にドロップして WSS/Relay 切断を防ぐ
        if (_unrelByteTokens >= byteCount && _unrelMsgTokens >= 1f)
        {
            _unrelByteTokens -= byteCount;
            _unrelMsgTokens -= 1f;
            RecordActualSend(byteCount, isReliable: false);
            base.Send(clientId, payload, networkDelivery);
        }
        else
        {
            _curDroppedUnrel++;
        }
    }

    private void FlushReliableQueue()
    {
        while (_reliableQueue.Count > 0)
        {
            var next = _reliableQueue.Peek();
            // 1パケットがバースト上限より大きい巨大Reliableメッセージも詰まらないよう、満タン時なら通す
            bool canSendLarge = next.Length > WssReliableBurstBytes && _relByteTokens >= WssReliableBurstBytes * 0.9f;
            if (!canSendLarge && (_relByteTokens < next.Length || _relMsgTokens < 1f))
            {
                break;
            }

            _reliableQueue.Dequeue();
            _reliableQueueBytes = Mathf.Max(0, _reliableQueueBytes - next.Length);
            _relByteTokens = Mathf.Max(0f, _relByteTokens - next.Length);
            _relMsgTokens = Mathf.Max(0f, _relMsgTokens - 1f);

            RecordActualSend(next.Length, isReliable: true);
            base.Send(next.ClientId, new ArraySegment<byte>(next.Data, 0, next.Length), next.Delivery);
        }
    }

    private void RefillTokens(float now)
    {
        float dt = Mathf.Clamp(now - _lastTokenUpdateTime, 0f, 0.25f);
        _lastTokenUpdateTime = now;
        if (dt <= 0f) return;

        _relByteTokens = Mathf.Min(WssReliableBurstBytes, _relByteTokens + WssReliableBytesPerSecond * dt);
        _relMsgTokens = Mathf.Min(WssReliableBurstMsgs, _relMsgTokens + WssReliableMsgsPerSecond * dt);
        _unrelByteTokens = Mathf.Min(WssUnreliableBurstBytes, _unrelByteTokens + WssUnreliableBytesPerSecond * dt);
        _unrelMsgTokens = Mathf.Min(WssUnreliableBurstMsgs, _unrelMsgTokens + WssUnreliableMsgsPerSecond * dt);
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
