using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using UnityEngine;

/// <summary>
/// 全雑魚敵（EnemyNetworkTransform）の位置同期を1パケットの軽量バイナリ配列にまとめて送信するマネージャ。
/// 1体あたり約5〜6バイト（BitPacked NetworkObjectId + 16bit固定小数点XY）に圧縮するため、
/// 敵が60体以上いても1パケット数百バイトで収まり、WSS(TCP)/Relay環境での切断を防止する。
/// </summary>
[DisallowMultipleComponent]
public class EnemyBatchPositionSync : MonoBehaviour
{
    private const string MsgEnemyBatchPos = "EnemyBatchPos_v1";

    // 送信間隔（秒）
    private const float UdpTickInterval = 0.05f;          // 20Hz（ノックバック等）
    private const float WssTickInterval = 0.066f;         // 15Hz（ノックバック等）
    private const float UdpNormalMoveInterval = 0.125f;   // 8Hz（通常移動）
    private const float WssNormalMoveInterval = 0.25f;    // 4Hz（通常移動）

    // 位置変化しきい値（これ未満の微小移動は送信をスキップ）
    private const float HighFreqMoveThresholdSqr = 0.02f * 0.02f;
    private const float NormalMoveThresholdSqr = 0.04f * 0.04f;

    // 座標量子化スケール（0.01m精度で ±327.67m まで表現可能）
    private const float QuantizeScale = 100f;
    private const float DequantizeScale = 0.01f;

    // 1パケットあたりの最大エントリ数（MTU 1400バイト未満に収める安全上限）
    private const int MaxEntriesPerPacket = 96;
    // 時間ベースの最大 Despawn レート（120FPS等の高FPSホストでもReliable Despawnがスパイクしないよう最大40体/秒に制御）
    private const int MaxDespawnsPerStep = 2;
    private const float DespawnStepIntervalSeconds = 0.05f;
    private float _nextDespawnStepTime = 0f;

    private static EnemyBatchPositionSync s_instance;
    private static readonly List<EnemyNetworkTransform> s_activeEnemies = new List<EnemyNetworkTransform>(128);
    private static readonly Dictionary<ulong, EnemyNetworkTransform> s_enemyByNetId = new Dictionary<ulong, EnemyNetworkTransform>(128);
    private static readonly Queue<NetworkObject> s_pendingDespawns = new Queue<NetworkObject>(64);
    private static readonly HashSet<NetworkObject> s_pendingDespawnSet = new HashSet<NetworkObject>();
    private static int s_offsetCounter = 0;

    private readonly List<EnemyNetworkTransform> _sendScratch = new List<EnemyNetworkTransform>(128);
    private readonly List<ulong> _nonHostClientIdsScratch = new List<ulong>(8);
    private NetworkManager _registeredNetworkManager;
    private bool _handlerRegistered = false;
    private float _nextSendTime = 0f;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStaticState()
    {
        s_instance = null;
        s_activeEnemies.Clear();
        s_enemyByNetId.Clear();
        s_pendingDespawns.Clear();
        s_pendingDespawnSet.Clear();
        s_offsetCounter = 0;
    }

    /// <summary>
    /// サーバー側で敵 NetworkObject の Despawn をフレーム分散キューへ積む。
    /// 範囲スキルで数十体を同時撃破した際の Reliable Despawn バーストによる WSS 切断を防ぐ。
    /// </summary>
    public static void EnqueueDespawn(NetworkObject netObj)
    {
        if (netObj == null || !netObj.IsSpawned) return;

        var nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsListening || !nm.IsServer)
        {
            return;
        }

        // 見た目の遅延が出ないよう、キュー投入時点でコライダーと描画・バッチ位置同期を即座に停止する
        if (netObj.TryGetComponent<EnemyNetworkTransform>(out var ent))
        {
            Unregister(ent);
        }
        var cols = netObj.GetComponentsInChildren<Collider2D>(true);
        for (int i = 0; i < cols.Length; i++)
        {
            if (cols[i] != null) cols[i].enabled = false;
        }
        var renderers = netObj.GetComponentsInChildren<Renderer>(true);
        for (int i = 0; i < renderers.Length; i++)
        {
            if (renderers[i] != null) renderers[i].enabled = false;
        }
        var canvases = netObj.GetComponentsInChildren<Canvas>(true);
        for (int i = 0; i < canvases.Length; i++)
        {
            if (canvases[i] != null) canvases[i].enabled = false;
        }

        EnsureInstance();
        if (s_pendingDespawnSet.Add(netObj))
        {
            s_pendingDespawns.Enqueue(netObj);
        }
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void AutoInitialize()
    {
        EnsureInstance();
    }

    public static void EnsureInstance()
    {
        if (s_instance != null) return;
        var existing = FindAnyObjectByType<EnemyBatchPositionSync>();
        if (existing != null)
        {
            s_instance = existing;
            return;
        }

        var go = new GameObject("[EnemyBatchPositionSync]");
        s_instance = go.AddComponent<EnemyBatchPositionSync>();
        DontDestroyOnLoad(go);
    }

    public static void Register(EnemyNetworkTransform enemy)
    {
        if (enemy == null || !enemy.IsSpawned) return;
        EnsureInstance();

        ulong netId = enemy.NetworkObjectId;
        if (s_enemyByNetId.TryGetValue(netId, out var existing))
        {
            if (existing != enemy && existing != null && existing.BatchListIndex >= 0)
            {
                RemoveActiveEnemyAt(existing.BatchListIndex);
            }
        }

        if (enemy.BatchListIndex < 0)
        {
            enemy.BatchListIndex = s_activeEnemies.Count;
            s_activeEnemies.Add(enemy);
        }
        s_enemyByNetId[netId] = enemy;

        // 初期送信タイミングを分散して1回のパケットサイズを平準化する
        int slot = (s_offsetCounter++ & 7);
        enemy.InitializeBatchSyncState(Time.unscaledTime + (WssNormalMoveInterval * slot / 8f));
    }

    public static void Unregister(EnemyNetworkTransform enemy)
    {
        if (enemy == null) return;

        ulong netId = enemy.NetworkObjectId;
        if (s_enemyByNetId.TryGetValue(netId, out var current) && current == enemy)
        {
            s_enemyByNetId.Remove(netId);
        }

        int idx = enemy.BatchListIndex;
        if (idx >= 0 && idx < s_activeEnemies.Count && s_activeEnemies[idx] == enemy)
        {
            RemoveActiveEnemyAt(idx);
        }
        else if (idx >= 0)
        {
            enemy.BatchListIndex = -1;
            int fallbackIdx = s_activeEnemies.IndexOf(enemy);
            if (fallbackIdx >= 0)
            {
                RemoveActiveEnemyAt(fallbackIdx);
            }
        }
    }

    private static void RemoveActiveEnemyAt(int index)
    {
        int lastIdx = s_activeEnemies.Count - 1;
        var removed = s_activeEnemies[index];
        if (removed != null)
        {
            removed.BatchListIndex = -1;
        }

        if (index != lastIdx)
        {
            var moved = s_activeEnemies[lastIdx];
            s_activeEnemies[index] = moved;
            if (moved != null)
            {
                moved.BatchListIndex = index;
            }
        }
        s_activeEnemies.RemoveAt(lastIdx);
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

    private void OnDisable()
    {
        UnregisterMessageHandler();
    }

    private void OnDestroy()
    {
        UnregisterMessageHandler();
        if (s_instance == this)
        {
            s_instance = null;
        }
    }

    private void Update()
    {
        if (!EnemyNetworkTransform.UseBatchPositionSync) return;

        var nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsListening)
        {
            if (_handlerRegistered)
            {
                UnregisterMessageHandler();
                for (int i = 0; i < s_activeEnemies.Count; i++)
                {
                    if (s_activeEnemies[i] != null) s_activeEnemies[i].BatchListIndex = -1;
                }
                s_activeEnemies.Clear();
                s_enemyByNetId.Clear();
                s_pendingDespawns.Clear();
                s_pendingDespawnSet.Clear();
            }
            return;
        }

        EnsureHandlerRegistered(nm);

        if (!nm.IsServer)
        {
            return;
        }

        ProcessPendingDespawns();

        if (s_activeEnemies.Count == 0)
        {
            return;
        }

        bool isWebSocket = nm.NetworkConfig?.NetworkTransport is UnityTransport utp && utp.UseWebSockets;
        float tickInterval = isWebSocket ? WssTickInterval : UdpTickInterval;
        float now = Time.unscaledTime;
        if (now < _nextSendTime)
        {
            return;
        }
        _nextSendTime = now + tickInterval;

        SendBatchPositionsFromServer(nm, isWebSocket, now);
    }

    private void ProcessPendingDespawns()
    {
        if (s_pendingDespawns.Count == 0) return;

        float now = Time.unscaledTime;
        if (now < _nextDespawnStepTime) return;
        _nextDespawnStepTime = now + DespawnStepIntervalSeconds;

        int processed = 0;
        while (s_pendingDespawns.Count > 0 && processed < MaxDespawnsPerStep)
        {
            var netObj = s_pendingDespawns.Dequeue();
            s_pendingDespawnSet.Remove(netObj);
            if (netObj == null || !netObj.IsSpawned) continue;

            netObj.Despawn(true);
            processed++;
        }
    }

    private void SendBatchPositionsFromServer(NetworkManager nm, bool isWebSocket, float now)
    {
        var clientIds = nm.ConnectedClientsIds;
        bool isHost = nm.IsHost;
        ulong localId = nm.LocalClientId;
        _nonHostClientIdsScratch.Clear();
        for (int i = 0; i < clientIds.Count; i++)
        {
            ulong cid = clientIds[i];
            if (!isHost || cid != localId)
            {
                _nonHostClientIdsScratch.Add(cid);
            }
        }
        if (_nonHostClientIdsScratch.Count == 0 || nm.CustomMessagingManager == null) return;

        float normalInterval = isWebSocket ? WssNormalMoveInterval : UdpNormalMoveInterval;
        _sendScratch.Clear();

        for (int i = s_activeEnemies.Count - 1; i >= 0; i--)
        {
            var enemy = s_activeEnemies[i];
            if (enemy == null || !enemy.IsSpawned)
            {
                RemoveActiveEnemyAt(i);
                continue;
            }
            if (!enemy.gameObject.activeInHierarchy) continue;

            bool highFreq = enemy.IsHighFrequencySyncRequired();
            if (!highFreq && now < enemy.NextBatchSendTime)
            {
                continue;
            }

            Vector2 curPos = enemy.CachedTransform != null ? enemy.CachedTransform.position : enemy.transform.position;
            float thresholdSqr = highFreq ? HighFreqMoveThresholdSqr : NormalMoveThresholdSqr;
            if (!enemy.ForceNextBatchSend && (curPos - enemy.LastBatchSentPosition).sqrMagnitude < thresholdSqr)
            {
                if (!highFreq)
                {
                    enemy.NextBatchSendTime = now + normalInterval;
                }
                continue;
            }

            enemy.LastBatchSentPosition = curPos;
            enemy.ForceNextBatchSend = false;
            if (!highFreq)
            {
                enemy.NextBatchSendTime = now + normalInterval;
            }
            _sendScratch.Add(enemy);
        }

        int total = _sendScratch.Count;
        if (total == 0) return;

        int offset = 0;
        while (offset < total)
        {
            int chunkCount = Mathf.Min(MaxEntriesPerPacket, total - offset);
            // 1エントリあたり最大 9バイト(BitPacked ulong) + 4バイト(short×2) = 13バイト想定で十分な初期容量を確保
            int capacity = 4 + chunkCount * 13;
            using var writer = new FastBufferWriter(capacity, Allocator.Temp);
            writer.WriteValueSafe((ushort)chunkCount);

            for (int i = 0; i < chunkCount; i++)
            {
                var enemy = _sendScratch[offset + i];
                Vector2 pos = enemy.LastBatchSentPosition;
                short qx = QuantizeCoord(pos.x);
                short qy = QuantizeCoord(pos.y);

                BytePacker.WriteValueBitPacked(writer, enemy.NetworkObjectId);
                writer.WriteValueSafe(qx);
                writer.WriteValueSafe(qy);
            }

            nm.CustomMessagingManager.SendNamedMessage(
                MsgEnemyBatchPos,
                _nonHostClientIdsScratch,
                writer,
                NetworkDelivery.Unreliable);

            offset += chunkCount;
        }
    }

    private void OnReceiveBatchPos(ulong senderClientId, FastBufferReader reader)
    {
        var nm = NetworkManager.Singleton;
        if (nm == null || nm.IsServer || senderClientId != NetworkManager.ServerClientId) return;
        if (!reader.TryBeginRead(sizeof(ushort))) return;

        reader.ReadValue(out ushort count);
        for (int i = 0; i < count; i++)
        {
            if (!reader.TryBeginRead(1)) break;
            ulong netId;
            try
            {
                ByteUnpacker.ReadValueBitPacked(reader, out netId);
            }
            catch (Exception)
            {
                break;
            }
            if (!reader.TryBeginRead(sizeof(short) * 2)) break;
            reader.ReadValue(out short qx);
            reader.ReadValue(out short qy);

            if (s_enemyByNetId.TryGetValue(netId, out var enemy) && enemy != null && enemy.IsSpawned)
            {
                enemy.ApplyBatchServerPosition(new Vector2(qx * DequantizeScale, qy * DequantizeScale));
            }
        }
    }

    private static short QuantizeCoord(float value)
    {
        float scaled = Mathf.Clamp(value * QuantizeScale, short.MinValue, short.MaxValue);
        return (short)Mathf.RoundToInt(scaled);
    }

    private void EnsureHandlerRegistered(NetworkManager nm)
    {
        if (nm == null || nm.CustomMessagingManager == null) return;
        if (_registeredNetworkManager != nm)
        {
            _handlerRegistered = false;
        }
        if (_handlerRegistered) return;

        try
        {
            nm.CustomMessagingManager.UnregisterNamedMessageHandler(MsgEnemyBatchPos);
            nm.CustomMessagingManager.RegisterNamedMessageHandler(MsgEnemyBatchPos, OnReceiveBatchPos);
            _registeredNetworkManager = nm;
            _handlerRegistered = true;
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[EnemyBatchPositionSync] ハンドラ登録待機中: {ex.Message}");
        }
    }

    private void UnregisterMessageHandler()
    {
        var nm = _registeredNetworkManager != null ? _registeredNetworkManager : NetworkManager.Singleton;
        if (nm != null && nm.CustomMessagingManager != null && _handlerRegistered)
        {
            try
            {
                nm.CustomMessagingManager.UnregisterNamedMessageHandler(MsgEnemyBatchPos);
            }
            catch
            {
                // 終了時例外は無視
            }
        }
        _handlerRegistered = false;
        _registeredNetworkManager = null;
    }
}
