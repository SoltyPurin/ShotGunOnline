using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// 全雑魚敵（Slow/FatSlow/CockRoach/Bomb/LockOn/Turret 等）と敵弾の同期を
/// 1 本の圧縮バイナリ通信へ集約する中央マネージャ。
/// - 雑魚敵は NetworkObject.Spawn() を呼ばずにローカル生成し、ushort ID で管理する。
/// - サーバー→クライアントは 1 Tick あたり Reliable 1 通（Spawn/State・HP/Death/Bomb）と
///   Unreliable 1 通（圧縮XY位置/被弾演出/敵弾発射）へ完全統合する。
/// - クライアント→サーバーのショットガン命中も 1 発につき 1 通のバッチメッセージで送信する。
/// </summary>
[DisallowMultipleComponent]
public class EnemySyncManager : MonoBehaviour
{
    /// <summary>
    /// true の場合、対応雑魚敵・敵弾を軽量 1 本化同期で管理する。
    /// false にすると従来の NetworkObject.Spawn() 方式へ即座にフォールバックできる。
    /// </summary>
    public static bool EnableLightweightSync = true;

    private const string MsgReliableBatch = "EnemySync_Rel_v1";
    private const string MsgUnreliableBatch = "EnemySync_Unrel_v1";
    private const string MsgClientHitBatch = "EnemySync_HitC2S_v1";
    private const string MsgClientBombTrigger = "EnemySync_BombC2S_v1";

    // 座標量子化（0.01m 精度で ±327.67m）
    private const float PosQuantizeScale = 100f;
    private const float PosDequantizeScale = 0.01f;
    // 角度量子化（0.01度精度）
    private const float AngleQuantizeScale = 100f;
    private const float AngleDequantizeScale = 0.01f;
    // チャージ時間量子化（0.001秒精度、最大65.5秒）
    private const float ChargeQuantizeScale = 1000f;
    private const float ChargeDequantizeScale = 0.001f;

    // 送信間隔（秒）
    // DTLS (UDP) 時は遅延ゼロ（毎フレーム集約・60Hz座標同期）、WSS (TCP) 時のみ帯域節約のため間引く
    private const float UdpReliableBatchInterval = 0f;     // 毎フレーム即送信（遅延なし）
    private const float WssReliableBatchInterval = 0.05f;  // 20Hz（120FPS時の細かいReliable連発を1パケットへ集約）
    private const float UdpPosTickInterval = 0.016f;       // 60Hz（DTLS TickRateと同等）
    private const float WssPosTickInterval = 0.08f;        // 12.5Hz（基準値：敵数・人数に応じて自動間引き）
    private const float UdpNormalPosInterval = 0.05f;      // 20Hz（DTLS時は高レスポンス）
    private const float WssNormalPosInterval = 0.25f;      // 4Hz
    private const float WssEventFlushInterval = 0.04f;     // HitFx / Bullet の最小送信間隔（WSS時 25Hz上限）

    private const float HighFreqMoveThreshSqr = 0.02f * 0.02f;
    private const float NormalMoveThreshSqr = 0.04f * 0.04f;

    // 1 パケットあたりの最大件数（MTU 超過・分割を防止）
    private const int MaxSpawnsPerPacket = 40;
    private const int MaxStatesPerPacket = 56;
    private const int MaxDeathsPerPacket = 64;
    private const int MaxPositionsPerPacket = 96;
    private const int MaxHitFxPerPacket = 16;
    private const int MaxBulletsPerPacket = 24;
    private const int MaxDeathFxPerFrame = 6;

    // Death フラグ
    private const byte DeathFlagMoneySound = 1 << 0;
    private const byte DeathFlagRoadKill = 1 << 1;
    private const byte DeathFlagFall = 1 << 2;
    private const byte DeathFlagPlayFx = 1 << 3;
    private const byte DeathFlagBombExplosion = 1 << 4;

    // HitFx / ClientHit フラグ
    private const byte HitFlagCrit = 1 << 0;
    private const byte HitFlagUlt = 1 << 1;
    private const byte HitFlagPlayDamage = 1 << 2;

    private struct PendingSpawnEntry
    {
        public byte PrefabId;
        public ushort EnemyId;
        public short Qx;
        public short Qy;
        public ushort MaxHp;
    }

    private struct PendingStateEntry
    {
        public ushort EnemyId;
        public byte StateByte;
        public ushort CurHp;
        public ushort MaxHp;
        public byte SlowByte;
    }

    private struct PendingDeathEntry
    {
        public ushort EnemyId;
        public byte Flags;
    }

    private struct PendingHitFxEntry
    {
        public ushort EnemyId;
        public byte Flags;
        public byte ChargeQ; // 0〜255 (0.02秒単位, 最大5.1秒)
        public ulong AttackerClientId; // ulong.MaxValue = 不明/なし
    }

    private struct PendingBulletEntry
    {
        public byte PrefabId;
        public short Qx;
        public short Qy;
        public short AngleQ;
        public ulong TargetClientId; // ulong.MaxValue = ターゲットなし
    }

    private static EnemySyncManager s_instance;
    private static readonly Dictionary<ushort, LightweightEnemyHandle> s_handlesById = new Dictionary<ushort, LightweightEnemyHandle>(256);
    private static readonly List<LightweightEnemyHandle> s_activeHandles = new List<LightweightEnemyHandle>(256);
    private static readonly Dictionary<ulong, GameObject> s_playerByClientId = new Dictionary<ulong, GameObject>(8);
    private static readonly List<ulong> s_nonHostClientIdsScratch = new List<ulong>(8);
    private static readonly List<GameObject> s_prefabsById = new List<GameObject>(128);
    private static readonly Dictionary<string, byte> s_prefabIdByName = new Dictionary<string, byte>(128, StringComparer.Ordinal);
    private static readonly Dictionary<GameObject, byte> s_prefabIdByObject = new Dictionary<GameObject, byte>(128);
    private static bool s_prefabTableBuilt = false;
    private static ushort s_nextEnemyId = 1;
    private static int s_posSlotCounter = 0;
    private static bool s_isSceneTransitioning = false;

    private readonly List<PendingSpawnEntry> _pendingSpawns = new List<PendingSpawnEntry>(64);
    private readonly List<PendingStateEntry> _pendingStates = new List<PendingStateEntry>(64);
    private readonly List<PendingDeathEntry> _pendingDeaths = new List<PendingDeathEntry>(64);
    private readonly List<ushort> _pendingBombStarts = new List<ushort>(16);
    private readonly List<PendingHitFxEntry> _pendingHitFx = new List<PendingHitFxEntry>(32);
    private readonly List<PendingBulletEntry> _pendingBullets = new List<PendingBulletEntry>(32);
    private readonly List<LightweightEnemyHandle> _posScratch = new List<LightweightEnemyHandle>(160);
    private readonly List<ushort> _recvHitIdsScratch = new List<ushort>(32);
    private readonly HashSet<ushort> _recvHitIdDedupScratch = new HashSet<ushort>();

    private NetworkManager _registeredNetworkManager;
    private bool _handlersRegistered = false;
    private float _nextRelSendTime = 0f;
    private float _nextUnrelSendTime = 0f;
    private float _nextEventFlushTime = 0f;
    private int _highFreqRoundRobinCursor = 0;
    private int _posRoundRobinCursor = 0;
    private int _lastDeathFxFrame = -1;
    private int _deathFxCountThisFrame = 0;

    public static int ActiveLightweightEnemyCount
    {
        get
        {
            PruneNullHandles();
            return s_activeHandles.Count;
        }
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStaticState()
    {
        s_instance = null;
        s_handlesById.Clear();
        s_activeHandles.Clear();
        s_playerByClientId.Clear();
        s_nonHostClientIdsScratch.Clear();
        s_prefabsById.Clear();
        s_prefabIdByName.Clear();
        s_prefabIdByObject.Clear();
        s_prefabTableBuilt = false;
        s_nextEnemyId = 1;
        s_posSlotCounter = 0;
        s_isSceneTransitioning = false;
    }

    /// <summary>
    /// シーン遷移直前に呼び出し、アンロード中の軽量敵 OnDestroy による消滅通知暴発や
    /// クライアント側でのシーン切替中 Destroy/Spawn によるデッドロックを防止する。
    /// </summary>
    public static void PrepareForSceneTransition()
    {
        s_isSceneTransitioning = true;

        for (int i = 0; i < s_activeHandles.Count; i++)
        {
            var handle = s_activeHandles[i];
            if (handle != null)
            {
                handle.DeathReportedToClients = true;
            }
        }

        if (s_instance != null)
        {
            s_instance.ClearRuntimeState();
        }
        else
        {
            for (int i = 0; i < s_activeHandles.Count; i++)
            {
                if (s_activeHandles[i] != null) s_activeHandles[i].ActiveListIndex = -1;
            }
            s_handlesById.Clear();
            s_activeHandles.Clear();
            s_playerByClientId.Clear();
            s_nextEnemyId = 1;
        }
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void AutoInitialize()
    {
        EnsureInstance();
    }

    public static EnemySyncManager EnsureInstance()
    {
        if (s_instance != null) return s_instance;
        var existing = FindAnyObjectByType<EnemySyncManager>();
        if (existing != null)
        {
            s_instance = existing;
            return s_instance;
        }

        var go = new GameObject("[EnemySyncManager]");
        s_instance = go.AddComponent<EnemySyncManager>();
        DontDestroyOnLoad(go);
        return s_instance;
    }

    /// <summary>
    /// 指定された敵プレハブが軽量 1 本化同期の対象かどうかを判定する。
    /// 雑魚敵（EnemyNetworkTransform を持ち、BossHP / ArmorMove ではない）のみ対象とする。
    /// </summary>
    public static bool CanUseLightweightEnemySync(GameObject prefab)
    {
        if (!EnableLightweightSync || prefab == null) return false;

        var nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsListening || !nm.IsServer) return false;

        if (prefab.GetComponent<EnemyNetworkTransform>() == null) return false;
        if (prefab.GetComponent<BossHP>() != null) return false;
        if (prefab.GetComponent<ArmorMove>() != null) return false;

        return TryGetPrefabId(prefab, out _);
    }

    /// <summary>
    /// 指定された敵弾プレハブが軽量イベント同期の対象かどうかを判定する。
    /// 反射弾（EnemyMirrorBullet）は反射同期が独自のため除外し、通常敵弾・ホーミング弾を対象とする。
    /// </summary>
    public static bool CanUseLightweightBulletSync(GameObject bulletPrefab)
    {
        if (!EnableLightweightSync || bulletPrefab == null) return false;

        var nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsListening || !nm.IsServer) return false;

        if (bulletPrefab.GetComponent<EnemyMirrorBullet>() != null) return false;
        if (bulletPrefab.GetComponent<EnemyShotBullet>() == null) return false;

        return TryGetPrefabId(bulletPrefab, out _);
    }

    /// <summary>
    /// サーバー側で雑魚敵を軽量モードで生成し、Reliable 統合キューへ積む。
    /// </summary>
    public static GameObject SpawnLightweightEnemyServer(
        GameObject prefab,
        Vector3 position,
        Quaternion rotation,
        Action<GameObject> beforeQueueCallback = null)
    {
        var inst = EnsureInstance();
        if (prefab == null || !TryGetPrefabId(prefab, out byte prefabId))
        {
            return null;
        }

        ushort enemyId = AllocateEnemyId();
        GameObject enemy = Instantiate(prefab, position, rotation);

        var handle = enemy.GetComponent<LightweightEnemyHandle>();
        if (handle == null)
        {
            handle = enemy.AddComponent<LightweightEnemyHandle>();
        }

        int slot = (s_posSlotCounter++ & 7);
        handle.Initialize(enemyId, prefabId, position, Time.unscaledTime + (WssNormalPosInterval * slot / 8f));
        RegisterHandle(handle);

        // スポーン直前の HP スケーリングやタグ付けを適用してから初期 MaxHP を読み取る
        beforeQueueCallback?.Invoke(enemy);

        ushort initialMaxHp = 1000;
        if (enemy.TryGetComponent<EnemyTakeDamage>(out var takeDamage))
        {
            float hpVal = takeDamage.CurrentMaxHpValue;
            initialMaxHp = (ushort)Mathf.Clamp(Mathf.RoundToInt(hpVal), 1, ushort.MaxValue);
        }

        if (enemy.TryGetComponent<WaveObj>(out var waveObj))
        {
            waveObj.PopAnimLocal();
        }

        inst._pendingSpawns.Add(new PendingSpawnEntry
        {
            PrefabId = prefabId,
            EnemyId = enemyId,
            Qx = QuantizePos(position.x),
            Qy = QuantizePos(position.y),
            MaxHp = initialMaxHp
        });

        return enemy;
    }

    /// <summary>
    /// サーバー側で雑魚敵の弾を軽量ローカル生成し、クライアントへ 8 バイトの発射イベントとして送信予約する。
    /// </summary>
    public static GameObject SpawnLightweightBulletServer(
        GameObject bulletPrefab,
        Vector3 position,
        GameObject targetPlayer,
        Vector2 direction)
    {
        var inst = EnsureInstance();
        if (bulletPrefab == null || !TryGetPrefabId(bulletPrefab, out byte prefabId))
        {
            return null;
        }

        GameObject bullet = Instantiate(bulletPrefab, position, Quaternion.identity);
        if (bullet.TryGetComponent<EnemyShotBullet>(out var bulletScript))
        {
            bulletScript.SetupLightweightLocal(targetPlayer, direction);
        }

        ulong targetClientId = ulong.MaxValue;
        if (targetPlayer != null && targetPlayer.TryGetComponent<NetworkObject>(out var playerNetObj) && playerNetObj.IsSpawned)
        {
            targetClientId = playerNetObj.OwnerClientId;
        }

        float angleDeg = Mathf.Atan2(direction.y, direction.x) * Mathf.Rad2Deg;
        if (inst._pendingBullets.Count < MaxBulletsPerPacket * 4)
        {
            inst._pendingBullets.Add(new PendingBulletEntry
            {
                PrefabId = prefabId,
                Qx = QuantizePos(position.x),
                Qy = QuantizePos(position.y),
                AngleQ = QuantizeAngle(angleDeg),
                TargetClientId = targetClientId
            });
        }

        return bullet;
    }

    /// <summary>
    /// サーバー側：軽量敵の死亡を Reliable 統合キューへ積む。
    /// </summary>
    public static void ReportEnemyDeathServer(
        LightweightEnemyHandle handle,
        bool playMoneySound,
        bool isRoadKill,
        bool isFall,
        bool isBombExplosion = false)
    {
        if (handle == null || !handle.IsLightweightActive || !LightweightEnemyHandle.IsServerOrOffline) return;
        if (handle.DeathReportedToClients) return;
        handle.DeathReportedToClients = true;

        var inst = EnsureInstance();
        byte flags = 0;
        if (playMoneySound) flags |= DeathFlagMoneySound;
        if (isRoadKill) flags |= DeathFlagRoadKill;
        if (isFall) flags |= DeathFlagFall;
        if (isBombExplosion) flags |= DeathFlagBombExplosion;

        int frame = Time.frameCount;
        if (frame != inst._lastDeathFxFrame)
        {
            inst._lastDeathFxFrame = frame;
            inst._deathFxCountThisFrame = 0;
        }
        if (inst._deathFxCountThisFrame < MaxDeathFxPerFrame)
        {
            inst._deathFxCountThisFrame++;
            flags |= DeathFlagPlayFx;
        }

        inst._pendingDeaths.Add(new PendingDeathEntry
        {
            EnemyId = handle.EnemyId,
            Flags = flags
        });

        // 死亡確定後は位置・状態の再送対象から外す
        UnregisterHandle(handle);
    }

    /// <summary>
    /// サーバー側：直接 Destroy された軽量敵がクライアントにゴーストとして残らないよう、演出なしの消滅通知を積む。
    /// </summary>
    internal static void ReportEnemySilentDespawnServer(LightweightEnemyHandle handle)
    {
        if (s_isSceneTransitioning) return;
        if (handle == null || !handle.IsLightweightActive || handle.DeathReportedToClients) return;
        var nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsListening || !nm.IsServer || s_instance == null) return;

        handle.DeathReportedToClients = true;
        s_instance._pendingDeaths.Add(new PendingDeathEntry
        {
            EnemyId = handle.EnemyId,
            Flags = 0
        });
    }

    /// <summary>
    /// サーバー側：軽量敵の強制デスポーン（イベント終了・デバッグ消去等、演出なし）を通知する。
    /// </summary>
    public static void DespawnLightweightEnemyServer(GameObject enemy)
    {
        if (enemy == null) return;
        if (enemy.TryGetComponent<LightweightEnemyHandle>(out var handle) && handle.IsLightweightActive)
        {
            if (LightweightEnemyHandle.IsServerOrOffline && !handle.DeathReportedToClients)
            {
                handle.DeathReportedToClients = true;
                var inst = EnsureInstance();
                inst._pendingDeaths.Add(new PendingDeathEntry
                {
                    EnemyId = handle.EnemyId,
                    Flags = 0 // 演出なし即破棄
                });
                UnregisterHandle(handle);
            }
        }
        Destroy(enemy);
    }

    /// <summary>
    /// サーバー側：軽量敵の被弾・ノックバック演出を Unreliable 統合キューへ積む。
    /// </summary>
    public static void ReportEnemyHitFxServer(
        LightweightEnemyHandle handle,
        bool isCrit,
        bool isUlt,
        float chargeTime,
        ulong attackerClientId,
        bool playDamageEffects)
    {
        if (handle == null || !handle.IsLightweightActive || !LightweightEnemyHandle.IsServerOrOffline) return;

        var inst = EnsureInstance();
        if (inst._pendingHitFx.Count >= MaxHitFxPerPacket) return;

        byte flags = 0;
        if (isCrit) flags |= HitFlagCrit;
        if (isUlt) flags |= HitFlagUlt;
        if (playDamageEffects) flags |= HitFlagPlayDamage;

        byte chargeQ = (byte)Mathf.Clamp(Mathf.RoundToInt(chargeTime * 50f), 0, 255);

        inst._pendingHitFx.Add(new PendingHitFxEntry
        {
            EnemyId = handle.EnemyId,
            Flags = flags,
            ChargeQ = chargeQ,
            AttackerClientId = attackerClientId
        });
    }

    /// <summary>
    /// サーバー側：Bomb 敵の自爆開始を Reliable 統合キューへ積む。
    /// </summary>
    public static void ReportBombSelfDestructServer(LightweightEnemyHandle handle)
    {
        if (handle == null || !handle.IsLightweightActive || !LightweightEnemyHandle.IsServerOrOffline) return;

        var inst = EnsureInstance();
        inst._pendingBombStarts.Add(handle.EnemyId);
    }

    /// <summary>
    /// クライアント側：Bomb 敵に接触した際にサーバーへ自爆開始を要求する。
    /// </summary>
    public static void RequestBombSelfDestructToServer(ushort enemyId)
    {
        var nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsListening || nm.IsServer || nm.CustomMessagingManager == null || enemyId == 0) return;

        using var writer = new FastBufferWriter(4, Allocator.Temp);
        writer.WriteValueSafe(enemyId);
        nm.CustomMessagingManager.SendNamedMessage(
            MsgClientBombTrigger,
            NetworkManager.ServerClientId,
            writer,
            NetworkDelivery.ReliableSequenced);
    }

    /// <summary>
    /// クライアント側：ショットガン 1 発で命中した全軽量敵を 1 パケットにまとめてサーバーへ送信する。
    /// ホスト自身が撃った場合はローカルで直接適用する。
    /// </summary>
    public static void SendShotgunHitBatch(
        Vector2 playerPos,
        float chargeTime,
        PlayerState state,
        bool isCrit,
        bool isUlt,
        List<ushort> hitEnemyIds)
    {
        if (hitEnemyIds == null || hitEnemyIds.Count == 0) return;

        var nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsListening || nm.IsServer)
        {
            ulong hostId = nm != null ? nm.LocalClientId : 0;
            ApplyHitBatchOnServer(hostId, playerPos, chargeTime, state, isCrit, isUlt, hitEnemyIds);
            return;
        }

        if (nm.CustomMessagingManager == null) return;

        int count = Mathf.Min(byte.MaxValue, hitEnemyIds.Count);
        using var writer = new FastBufferWriter(12 + count * sizeof(ushort), Allocator.Temp);
        writer.WriteValueSafe(QuantizePos(playerPos.x));
        writer.WriteValueSafe(QuantizePos(playerPos.y));
        writer.WriteValueSafe((ushort)Mathf.Clamp(Mathf.RoundToInt(chargeTime * ChargeQuantizeScale), 0, ushort.MaxValue));

        byte stateAndFlags = (byte)((byte)state & 0x3F);
        if (isCrit) stateAndFlags |= 0x40;
        if (isUlt) stateAndFlags |= 0x80;
        writer.WriteValueSafe(stateAndFlags);
        writer.WriteValueSafe((byte)count);

        for (int i = 0; i < count; i++)
        {
            ushort enemyId = hitEnemyIds[i];
            writer.WriteValueSafe(enemyId);

            // ウルト等を含め、送信した全軽量敵にクライアント側の先行ノックバック・接触ダメージ抑止を確実に立てる
            if (s_handlesById.TryGetValue(enemyId, out var handle) && handle != null)
            {
                if (handle.CachedEnemyMove != null && !handle.CachedEnemyMove.IsClientKnockbackPending)
                {
                    if (handle.CachedKnockBack != null)
                    {
                        handle.CachedKnockBack.PredictLocalKnockBack(playerPos, chargeTime, state, isCrit, isUlt);
                    }
                    else
                    {
                        handle.CachedEnemyMove.OnKnockBackStarted();
                    }
                }
            }
        }

        nm.CustomMessagingManager.SendNamedMessage(
            MsgClientHitBatch,
            NetworkManager.ServerClientId,
            writer,
            NetworkDelivery.ReliableSequenced);
    }

    internal static void RegisterHandle(LightweightEnemyHandle handle)
    {
        if (handle == null || handle.EnemyId == 0) return;
        if (s_handlesById.TryGetValue(handle.EnemyId, out var existing))
        {
            if (existing != handle && existing != null && existing.ActiveListIndex >= 0)
            {
                RemoveActiveHandleAt(existing.ActiveListIndex);
            }
        }

        if (handle.ActiveListIndex < 0)
        {
            handle.ActiveListIndex = s_activeHandles.Count;
            s_activeHandles.Add(handle);
        }
        s_handlesById[handle.EnemyId] = handle;
    }

    internal static void UnregisterHandle(LightweightEnemyHandle handle)
    {
        if (handle == null || handle.EnemyId == 0) return;
        if (s_handlesById.TryGetValue(handle.EnemyId, out var current) && current == handle)
        {
            s_handlesById.Remove(handle.EnemyId);
        }

        int idx = handle.ActiveListIndex;
        if (idx >= 0 && idx < s_activeHandles.Count && s_activeHandles[idx] == handle)
        {
            RemoveActiveHandleAt(idx);
        }
        else if (idx >= 0)
        {
            handle.ActiveListIndex = -1;
            int fallbackIdx = s_activeHandles.IndexOf(handle);
            if (fallbackIdx >= 0)
            {
                RemoveActiveHandleAt(fallbackIdx);
            }
        }
    }

    private static void RemoveActiveHandleAt(int index)
    {
        int lastIdx = s_activeHandles.Count - 1;
        var removed = s_activeHandles[index];
        if (removed != null)
        {
            removed.ActiveListIndex = -1;
        }

        if (index != lastIdx)
        {
            var moved = s_activeHandles[lastIdx];
            s_activeHandles[index] = moved;
            if (moved != null)
            {
                moved.ActiveListIndex = index;
            }
        }
        s_activeHandles.RemoveAt(lastIdx);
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
        SceneManager.sceneLoaded -= HandleSceneLoaded;
        SceneManager.sceneLoaded += HandleSceneLoaded;
    }

    /// <summary>
    /// シーン遷移（特に専用サーバーのロビー復帰時）前に、残存している軽量敵の破棄と全バッファの初期化を行う。
    /// </summary>
    public static void ResetForSceneTransition()
    {
        s_isSceneTransitioning = true;
        if (s_instance != null)
        {
            s_instance.ClearRuntimeState(destroyActiveObjects: true);
        }
        else
        {
            for (int i = 0; i < s_activeHandles.Count; i++)
            {
                if (s_activeHandles[i] != null) s_activeHandles[i].ActiveListIndex = -1;
            }
            s_handlesById.Clear();
            s_activeHandles.Clear();
            s_playerByClientId.Clear();
            s_nextEnemyId = 1;
        }
    }

    private void HandleSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        if (mode == LoadSceneMode.Single)
        {
            // シーン切替時に前シーンの未送信キュー・破棄済みハンドル参照を必ず破棄してリークを防ぐ
            ClearRuntimeState(destroyActiveObjects: false);
            s_isSceneTransitioning = false;
        }
    }

    private void OnDisable()
    {
        UnregisterHandlers();
    }

    private void OnDestroy()
    {
        SceneManager.sceneLoaded -= HandleSceneLoaded;
        UnregisterHandlers();
        if (s_instance == this)
        {
            s_instance = null;
        }
    }

    private void LateUpdate()
    {
        var nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsListening)
        {
            if (s_isSceneTransitioning)
            {
                s_isSceneTransitioning = false;
            }
            if (_handlersRegistered)
            {
                UnregisterHandlers();
                ClearRuntimeState();
            }
            return;
        }

        if (s_isSceneTransitioning)
        {
            return;
        }

        EnsurePrefabTableBuilt(nm);
        EnsureHandlersRegistered(nm);

        if (!nm.IsServer)
        {
            return;
        }

        float now = Time.unscaledTime;
        bool isWebSocket = nm.NetworkConfig?.NetworkTransport is UnityTransport utp && utp.UseWebSockets;
        float relInterval = isWebSocket ? WssReliableBatchInterval : UdpReliableBatchInterval;
        if (now >= _nextRelSendTime)
        {
            // 送信タイミング直前にダーティ状態を一括回収することで、同フレーム・同間隔内の複数HP/状態変化を1件へ集約する
            CollectDirtyStatesServer();
            if (_pendingSpawns.Count > 0 || _pendingStates.Count > 0 || _pendingDeaths.Count > 0 || _pendingBombStarts.Count > 0 || _pendingBullets.Count > 0)
            {
                _nextRelSendTime = now + relInterval;
                FlushReliableBatchServer(nm);
            }
        }

        FlushUnreliableBatchServer(nm, isWebSocket);
    }

    private void ClearRuntimeState(bool destroyActiveObjects = false)
    {
        for (int i = s_activeHandles.Count - 1; i >= 0; i--)
        {
            var handle = s_activeHandles[i];
            if (handle == null) continue;
            handle.ActiveListIndex = -1;
            handle.DeathReportedToClients = true;
            if (destroyActiveObjects && handle.gameObject != null)
            {
                Destroy(handle.gameObject);
            }
        }

        _pendingSpawns.Clear();
        _pendingStates.Clear();
        _pendingDeaths.Clear();
        _pendingBombStarts.Clear();
        _pendingHitFx.Clear();
        _pendingBullets.Clear();
        s_handlesById.Clear();
        s_activeHandles.Clear();
        s_playerByClientId.Clear();
        s_nextEnemyId = 1;
    }

    private void CollectDirtyStatesServer()
    {
        for (int i = s_activeHandles.Count - 1; i >= 0; i--)
        {
            var handle = s_activeHandles[i];
            if (handle == null || !handle.IsLightweightActive)
            {
                RemoveActiveHandleAt(i);
                continue;
            }
            if (!handle.IsStateDirty) continue;

            handle.IsStateDirty = false;
            var td = handle.CachedTakeDamage;
            EnemyState currentState = handle.CachedEnemyMove != null ? handle.CachedEnemyMove.EnemyState : EnemyState.move;
            // 落下死(EnemyState.fall)は1.8秒の落下アニメーション再生のためにクライアントへ必ず同期する
            if (td != null && td.IsDead && currentState != EnemyState.fall) continue;

            byte stateByte = (byte)currentState;
            ushort curHp = td != null ? (ushort)Mathf.Clamp(Mathf.RoundToInt(td.CurrentHpValue), 0, ushort.MaxValue) : (ushort)0;
            ushort maxHp = td != null ? (ushort)Mathf.Clamp(Mathf.RoundToInt(td.CurrentMaxHpValue), 1, ushort.MaxValue) : (ushort)1000;
            byte slowByte = handle.CachedEnemyMove != null
                ? (byte)Mathf.Clamp(Mathf.RoundToInt(handle.CachedEnemyMove.SlowSpeedMultiplier * 100f), 0, 255)
                : (byte)100;

            _pendingStates.Add(new PendingStateEntry
            {
                EnemyId = handle.EnemyId,
                StateByte = stateByte,
                CurHp = curHp,
                MaxHp = maxHp,
                SlowByte = slowByte
            });
        }
    }

    private void FlushReliableBatchServer(NetworkManager nm)
    {
        if (_pendingSpawns.Count == 0 && _pendingStates.Count == 0 && _pendingDeaths.Count == 0 && _pendingBombStarts.Count == 0 && _pendingBullets.Count == 0)
        {
            return;
        }

        if (!HasRemoteClient(nm) || nm.CustomMessagingManager == null)
        {
            _pendingSpawns.Clear();
            _pendingStates.Clear();
            _pendingDeaths.Clear();
            _pendingBombStarts.Clear();
            _pendingBullets.Clear();
            return;
        }

        int spawnIdx = 0;
        int stateIdx = 0;
        int deathIdx = 0;
        int bombIdx = 0;
        int bulletIdx = 0;

        while (spawnIdx < _pendingSpawns.Count || stateIdx < _pendingStates.Count || deathIdx < _pendingDeaths.Count || bombIdx < _pendingBombStarts.Count || bulletIdx < _pendingBullets.Count)
        {
            int sCount = Mathf.Min(MaxSpawnsPerPacket, _pendingSpawns.Count - spawnIdx);
            // 全スポーンを先に払い切ってから状態・死亡を詰める（同一バッチ内の順序逆転によるゴースト敵防止）
            bool spawnsRemainingAfterThisPacket = (spawnIdx + sCount) < _pendingSpawns.Count;
            int stCount = spawnsRemainingAfterThisPacket ? 0 : Mathf.Min(MaxStatesPerPacket, _pendingStates.Count - stateIdx);
            int dCount = spawnsRemainingAfterThisPacket ? 0 : Mathf.Min(MaxDeathsPerPacket, _pendingDeaths.Count - deathIdx);
            int bCount = spawnsRemainingAfterThisPacket ? 0 : Mathf.Min(32, _pendingBombStarts.Count - bombIdx);
            int bulCount = spawnsRemainingAfterThisPacket ? 0 : Mathf.Min(MaxBulletsPerPacket, _pendingBullets.Count - bulletIdx);

            int capacity = 16 + sCount * 9 + stCount * 8 + dCount * 3 + bCount * 2 + bulCount * 16;
            using var writer = new FastBufferWriter(capacity, Allocator.Temp, Mathf.Max(capacity, 2048));

            writer.WriteValueSafe((ushort)sCount);
            if (sCount > 0 && writer.TryBeginWrite(sCount * 9))
            {
                for (int i = 0; i < sCount; i++)
                {
                    var e = _pendingSpawns[spawnIdx + i];
                    writer.WriteValue(e.PrefabId);
                    writer.WriteValue(e.EnemyId);
                    writer.WriteValue(e.Qx);
                    writer.WriteValue(e.Qy);
                    writer.WriteValue(e.MaxHp);
                }
            }

            writer.WriteValueSafe((ushort)stCount);
            if (stCount > 0 && writer.TryBeginWrite(stCount * 8))
            {
                for (int i = 0; i < stCount; i++)
                {
                    var e = _pendingStates[stateIdx + i];
                    writer.WriteValue(e.EnemyId);
                    writer.WriteValue(e.StateByte);
                    writer.WriteValue(e.CurHp);
                    writer.WriteValue(e.MaxHp);
                    writer.WriteValue(e.SlowByte);
                }
            }

            writer.WriteValueSafe((ushort)dCount);
            if (dCount > 0 && writer.TryBeginWrite(dCount * 3))
            {
                for (int i = 0; i < dCount; i++)
                {
                    var e = _pendingDeaths[deathIdx + i];
                    writer.WriteValue(e.EnemyId);
                    writer.WriteValue(e.Flags);
                }
            }

            writer.WriteValueSafe((ushort)bCount);
            if (bCount > 0 && writer.TryBeginWrite(bCount * 2))
            {
                for (int i = 0; i < bCount; i++)
                {
                    writer.WriteValue(_pendingBombStarts[bombIdx + i]);
                }
            }

            writer.WriteValueSafe((ushort)bulCount);
            for (int i = 0; i < bulCount; i++)
            {
                var b = _pendingBullets[bulletIdx + i];
                writer.WriteValueSafe(b.PrefabId);
                writer.WriteValueSafe(b.Qx);
                writer.WriteValueSafe(b.Qy);
                writer.WriteValueSafe(b.AngleQ);
                ulong encodedTarget = b.TargetClientId == ulong.MaxValue ? 0UL : (b.TargetClientId + 1UL);
                BytePacker.WriteValueBitPacked(writer, encodedTarget);
            }

            SendToNonHostClients(nm, MsgReliableBatch, writer, NetworkDelivery.ReliableSequenced);

            spawnIdx += sCount;
            stateIdx += stCount;
            deathIdx += dCount;
            bombIdx += bCount;
            bulletIdx += bulCount;
        }

        _pendingSpawns.Clear();
        _pendingStates.Clear();
        _pendingDeaths.Clear();
        _pendingBombStarts.Clear();
        _pendingBullets.Clear();
    }

    private static int CountRemoteClients(NetworkManager nm)
    {
        if (nm == null || nm.ConnectedClientsIds == null) return 0;
        var ids = nm.ConnectedClientsIds;
        int count = 0;
        bool isHost = nm.IsHost;
        ulong localId = nm.LocalClientId;
        for (int i = 0; i < ids.Count; i++)
        {
            if (isHost && ids[i] == localId) continue;
            count++;
        }
        return count;
    }

    private void FlushUnreliableBatchServer(NetworkManager nm, bool isWebSocket)
    {
        float now = Time.unscaledTime;
        int activeCount = s_activeHandles.Count;
        int remoteClients = CountRemoteClients(nm);

        // 敵数と接続クライアント数（最大8人）に応じて WSS 時の座標送信レートと1パケット上限を動的制御
        float posTickInterval;
        float normalInterval;
        int maxPosPerPacket;
        if (isWebSocket)
        {
            if (activeCount > 180)
            {
                posTickInterval = 0.15f;   // ~6.6Hz
                normalInterval = 0.55f;    // ~1.8Hz
                maxPosPerPacket = 42;
            }
            else if (activeCount > 120)
            {
                posTickInterval = 0.125f;  // 8Hz
                normalInterval = 0.45f;    // ~2.2Hz
                maxPosPerPacket = 50;
            }
            else if (activeCount > 60)
            {
                posTickInterval = 0.10f;   // 10Hz
                normalInterval = 0.35f;    // ~2.8Hz
                maxPosPerPacket = 60;
            }
            else
            {
                posTickInterval = WssPosTickInterval;
                normalInterval = WssNormalPosInterval;
                maxPosPerPacket = 72;
            }

            if (remoteClients >= 4)
            {
                normalInterval *= 1.35f;
                maxPosPerPacket = Mathf.Max(24, Mathf.RoundToInt(maxPosPerPacket * 0.75f));
            }
        }
        else
        {
            posTickInterval = UdpPosTickInterval;
            normalInterval = UdpNormalPosInterval;
            maxPosPerPacket = MaxPositionsPerPacket;
        }

        bool sendPositions = now >= _nextUnrelSendTime && activeCount > 0;
        bool hasEvents = _pendingHitFx.Count > 0;
        bool sendEvents = hasEvents && (!isWebSocket || now >= _nextEventFlushTime);

        if (!sendPositions && !sendEvents)
        {
            return;
        }

        if (remoteClients == 0 || nm.CustomMessagingManager == null)
        {
            _pendingHitFx.Clear();
            return;
        }

        if (sendEvents)
        {
            _nextEventFlushTime = now + WssEventFlushInterval;
        }

        _posScratch.Clear();
        if (sendPositions)
        {
            _nextUnrelSendTime = now + posTickInterval;

            // 無効ハンドルを先に除去
            for (int i = s_activeHandles.Count - 1; i >= 0; i--)
            {
                var h = s_activeHandles[i];
                if (h == null || !h.IsLightweightActive)
                {
                    RemoveActiveHandleAt(i);
                }
            }

            int total = s_activeHandles.Count;
            if (total > 0)
            {
                // 第1パス：ノックバック・落下中など高頻度同期が必要な敵をラウンドロビンで公平に優先（最大で枠の半分まで）
                int highFreqCap = Mathf.Max(8, maxPosPerPacket / 2);
                if (_highFreqRoundRobinCursor >= total) _highFreqRoundRobinCursor = 0;
                int hfScanned = 0;
                int hfCursor = _highFreqRoundRobinCursor;
                while (hfScanned < total && _posScratch.Count < highFreqCap)
                {
                    var handle = s_activeHandles[hfCursor];
                    hfCursor++;
                    if (hfCursor >= total) hfCursor = 0;
                    hfScanned++;

                    if (!handle.gameObject.activeInHierarchy) continue;
                    if (!handle.IsHighFrequencyPositionRequired()) continue;

                    Vector2 curPos = handle.CachedTransform.position;
                    if (!handle.ForceNextPosSend && (curPos - handle.LastSentPosition).sqrMagnitude < HighFreqMoveThreshSqr)
                    {
                        continue;
                    }

                    handle.LastSentPosition = curPos;
                    handle.ForceNextPosSend = false;
                    _posScratch.Add(handle);
                }
                _highFreqRoundRobinCursor = hfCursor;

                // 第2パス：通常移動中の敵をラウンドロビンで公平に選出（切り捨てた敵は送信済みにしない）
                if (_posRoundRobinCursor >= total) _posRoundRobinCursor = 0;
                int scanned = 0;
                int cursor = _posRoundRobinCursor;
                while (scanned < total && _posScratch.Count < maxPosPerPacket)
                {
                    var handle = s_activeHandles[cursor];
                    cursor++;
                    if (cursor >= total) cursor = 0;
                    scanned++;

                    if (!handle.gameObject.activeInHierarchy) continue;
                    if (handle.IsHighFrequencyPositionRequired()) continue;
                    if (now < handle.NextPosSendTime) continue;

                    Vector2 curPos = handle.CachedTransform.position;
                    if (!handle.ForceNextPosSend && (curPos - handle.LastSentPosition).sqrMagnitude < NormalMoveThreshSqr)
                    {
                        handle.NextPosSendTime = now + normalInterval;
                        continue;
                    }

                    // 実際にパケットへ積む敵のみ送信済み位置と次回送信時刻を更新
                    handle.LastSentPosition = curPos;
                    handle.ForceNextPosSend = false;
                    handle.NextPosSendTime = now + normalInterval;
                    _posScratch.Add(handle);
                }
                _posRoundRobinCursor = cursor;
            }
        }

        int pCount = Mathf.Min(maxPosPerPacket, _posScratch.Count);
        int fxCount = sendEvents ? Mathf.Min(MaxHitFxPerPacket, _pendingHitFx.Count) : 0;

        if (pCount == 0 && fxCount == 0)
        {
            return;
        }

        int capacity = 12 + pCount * 6 + fxCount * 13;
        using var writer = new FastBufferWriter(capacity, Allocator.Temp, Mathf.Max(capacity, 1400));

        writer.WriteValueSafe((ushort)pCount);
        if (pCount > 0 && writer.TryBeginWrite(pCount * 6))
        {
            for (int i = 0; i < pCount; i++)
            {
                var h = _posScratch[i];
                writer.WriteValue(h.EnemyId);
                writer.WriteValue(QuantizePos(h.LastSentPosition.x));
                writer.WriteValue(QuantizePos(h.LastSentPosition.y));
            }
        }

        writer.WriteValueSafe((ushort)fxCount);
        for (int i = 0; i < fxCount; i++)
        {
            var fx = _pendingHitFx[i];
            writer.WriteValueSafe(fx.EnemyId);
            writer.WriteValueSafe(fx.Flags);
            writer.WriteValueSafe(fx.ChargeQ);
            ulong encodedAttacker = fx.AttackerClientId == ulong.MaxValue ? 0UL : (fx.AttackerClientId + 1UL);
            BytePacker.WriteValueBitPacked(writer, encodedAttacker);
        }

        SendToNonHostClients(nm, MsgUnreliableBatch, writer, NetworkDelivery.Unreliable);

        if (fxCount > 0)
        {
            _pendingHitFx.RemoveRange(0, fxCount);
        }
    }

    private void OnReceiveReliableBatch(ulong senderClientId, FastBufferReader reader)
    {
        if (s_isSceneTransitioning) return;
        var nm = NetworkManager.Singleton;
        if (nm == null || nm.IsServer || senderClientId != NetworkManager.ServerClientId) return;
        EnsurePrefabTableBuilt(nm);

        // 1. Spawn
        if (!reader.TryBeginRead(sizeof(ushort))) return;
        reader.ReadValue(out ushort sCount);
        for (int i = 0; i < sCount; i++)
        {
            if (!reader.TryBeginRead(9)) return;
            reader.ReadValue(out byte prefabId);
            reader.ReadValue(out ushort enemyId);
            reader.ReadValue(out short qx);
            reader.ReadValue(out short qy);
            reader.ReadValue(out ushort maxHp);

            SpawnLightweightEnemyClient(prefabId, enemyId, new Vector2(qx * PosDequantizeScale, qy * PosDequantizeScale), maxHp);
        }

        // 2. State / HP
        if (!reader.TryBeginRead(sizeof(ushort))) return;
        reader.ReadValue(out ushort stCount);
        for (int i = 0; i < stCount; i++)
        {
            if (!reader.TryBeginRead(8)) return;
            reader.ReadValue(out ushort enemyId);
            reader.ReadValue(out byte stateByte);
            reader.ReadValue(out ushort curHp);
            reader.ReadValue(out ushort maxHp);
            reader.ReadValue(out byte slowByte);

            if (s_handlesById.TryGetValue(enemyId, out var handle) && handle != null)
            {
                if (handle.CachedEnemyMove != null)
                {
                    handle.CachedEnemyMove.ApplyLightweightStateClient((EnemyState)stateByte, slowByte * 0.01f);
                }
                if (handle.CachedTakeDamage != null)
                {
                    handle.CachedTakeDamage.ApplyLightweightHpClient(curHp, maxHp);
                }
            }
        }

        // 3. Death / Despawn
        if (!reader.TryBeginRead(sizeof(ushort))) return;
        reader.ReadValue(out ushort dCount);
        for (int i = 0; i < dCount; i++)
        {
            if (!reader.TryBeginRead(3)) return;
            reader.ReadValue(out ushort enemyId);
            reader.ReadValue(out byte flags);

            if (s_handlesById.TryGetValue(enemyId, out var handle) && handle != null)
            {
                bool playFx = (flags & DeathFlagPlayFx) != 0;
                bool moneySound = (flags & DeathFlagMoneySound) != 0;
                bool roadKill = (flags & DeathFlagRoadKill) != 0;
                bool bombExplosion = (flags & DeathFlagBombExplosion) != 0;

                if (bombExplosion && handle.CachedBombProtocol != null)
                {
                    handle.CachedBombProtocol.PlayBombEffectLocal(handle.transform.position);
                }
                else if (playFx && handle.CachedTakeDamage != null)
                {
                    if (roadKill)
                    {
                        handle.CachedTakeDamage.PlayRoadKillEffectLocal();
                    }
                    else
                    {
                        handle.CachedTakeDamage.PlayDeathEffectsLocal(moneySound);
                    }
                }

                UnregisterHandle(handle);
                Destroy(handle.gameObject);
            }
        }

        // 4. Bomb Self-Destruct Starts
        if (!reader.TryBeginRead(sizeof(ushort))) return;
        reader.ReadValueSafe(out ushort bCount);
        for (int i = 0; i < bCount; i++)
        {
            if (!reader.TryBeginRead(sizeof(ushort))) return;
            reader.ReadValueSafe(out ushort enemyId);

            if (s_handlesById.TryGetValue(enemyId, out var handle) && handle != null && handle.CachedBombProtocol != null)
            {
                handle.CachedBombProtocol.StartSelfDestructLocal();
            }
        }

        // 5. Lightweight Bullets (Reliable 配送によりパケットロス時の見えない弾を防止)
        if (!reader.TryBeginRead(sizeof(ushort))) return;
        reader.ReadValueSafe(out ushort bulCount);
        for (int i = 0; i < bulCount; i++)
        {
            if (!reader.TryBeginRead(7)) return;
            reader.ReadValueSafe(out byte prefabId);
            reader.ReadValueSafe(out short qx);
            reader.ReadValueSafe(out short qy);
            reader.ReadValueSafe(out short angleQ);
            if (!reader.TryBeginRead(1)) return;
            ulong encodedTarget;
            try
            {
                ByteUnpacker.ReadValueBitPacked(reader, out encodedTarget);
            }
            catch (Exception)
            {
                return;
            }
            ulong targetClientId = encodedTarget == 0UL ? ulong.MaxValue : (encodedTarget - 1UL);

            SpawnLightweightBulletClient(
                prefabId,
                new Vector2(qx * PosDequantizeScale, qy * PosDequantizeScale),
                angleQ * AngleDequantizeScale,
                targetClientId);
        }
    }

    private void OnReceiveUnreliableBatch(ulong senderClientId, FastBufferReader reader)
    {
        if (s_isSceneTransitioning) return;
        var nm = NetworkManager.Singleton;
        if (nm == null || nm.IsServer || senderClientId != NetworkManager.ServerClientId) return;
        EnsurePrefabTableBuilt(nm);

        // 1. Positions
        if (!reader.TryBeginRead(sizeof(ushort))) return;
        reader.ReadValue(out ushort pCount);
        for (int i = 0; i < pCount; i++)
        {
            if (!reader.TryBeginRead(6)) return;
            reader.ReadValue(out ushort enemyId);
            reader.ReadValue(out short qx);
            reader.ReadValue(out short qy);

            if (s_handlesById.TryGetValue(enemyId, out var handle) && handle != null)
            {
                handle.ApplyServerPositionFromBatch(new Vector2(qx * PosDequantizeScale, qy * PosDequantizeScale));
            }
        }

        // 2. HitFx
        if (!reader.TryBeginRead(sizeof(ushort))) return;
        reader.ReadValue(out ushort fxCount);
        for (int i = 0; i < fxCount; i++)
        {
            if (!reader.TryBeginRead(4)) return;
            reader.ReadValue(out ushort enemyId);
            reader.ReadValue(out byte flags);
            reader.ReadValue(out byte chargeQ);
            if (!reader.TryBeginRead(1)) return;
            ulong encodedAttacker;
            try
            {
                ByteUnpacker.ReadValueBitPacked(reader, out encodedAttacker);
            }
            catch (Exception)
            {
                return;
            }

            if (s_handlesById.TryGetValue(enemyId, out var handle) && handle != null && handle.CachedKnockBack != null)
            {
                bool isCrit = (flags & HitFlagCrit) != 0;
                bool isUlt = (flags & HitFlagUlt) != 0;
                bool playDamage = (flags & HitFlagPlayDamage) != 0;
                float chargeTime = chargeQ * 0.02f;
                ulong attackerId = encodedAttacker == 0UL ? ulong.MaxValue : (encodedAttacker - 1UL);

                handle.CachedKnockBack.ApplyLightweightKnockBackFxClient(isCrit, isUlt, chargeTime, attackerId, playDamage);
            }
        }
    }

    private void OnReceiveClientHitBatch(ulong senderClientId, FastBufferReader reader)
    {
        var nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsServer) return;
        if (!reader.TryBeginRead(8)) return;

        reader.ReadValueSafe(out short px);
        reader.ReadValueSafe(out short py);
        reader.ReadValueSafe(out ushort chargeQ);
        reader.ReadValueSafe(out byte stateAndFlags);
        reader.ReadValueSafe(out byte count);

        Vector2 playerPos = new Vector2(px * PosDequantizeScale, py * PosDequantizeScale);
        float chargeTime = Mathf.Clamp(chargeQ * ChargeDequantizeScale, 0f, 10f);
        PlayerState state = (PlayerState)(stateAndFlags & 0x3F);
        bool isCrit = (stateAndFlags & 0x40) != 0;
        bool isUlt = (stateAndFlags & 0x80) != 0;

        _recvHitIdsScratch.Clear();
        _recvHitIdDedupScratch.Clear();
        for (int i = 0; i < count; i++)
        {
            if (!reader.TryBeginRead(sizeof(ushort))) break;
            reader.ReadValueSafe(out ushort enemyId);
            if (_recvHitIdDedupScratch.Add(enemyId))
            {
                _recvHitIdsScratch.Add(enemyId);
            }
        }

        ApplyHitBatchOnServer(senderClientId, playerPos, chargeTime, state, isCrit, isUlt, _recvHitIdsScratch);
    }

    private void OnReceiveClientBombTrigger(ulong senderClientId, FastBufferReader reader)
    {
        var nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsServer) return;
        if (!reader.TryBeginRead(sizeof(ushort))) return;

        reader.ReadValueSafe(out ushort enemyId);
        if (s_handlesById.TryGetValue(enemyId, out var handle) && handle != null && handle.CachedBombProtocol != null)
        {
            handle.CachedBombProtocol.StartSelfDestruct();
        }
    }

    private static void ApplyHitBatchOnServer(
        ulong senderClientId,
        Vector2 playerPos,
        float chargeTime,
        PlayerState state,
        bool isCrit,
        bool isUlt,
        List<ushort> enemyIds)
    {
        for (int i = 0; i < enemyIds.Count; i++)
        {
            if (!s_handlesById.TryGetValue(enemyIds[i], out var handle) || handle == null) continue;

            var td = handle.CachedTakeDamage;
            if (td != null && td.IsDead) continue;

            var kb = handle.CachedKnockBack;
            if (kb != null)
            {
                kb.ApplyServerHitFromBatch(playerPos, chargeTime, state, isCrit, isUlt, senderClientId);
            }
            else if (td != null)
            {
                td.ApplyDamageFromServerHit(chargeTime, state, senderClientId);
            }
        }
    }

    private static void SpawnLightweightEnemyClient(byte prefabId, ushort enemyId, Vector2 pos, ushort maxHp)
    {
        if (s_handlesById.ContainsKey(enemyId)) return;
        if (prefabId >= s_prefabsById.Count) return;

        GameObject prefab = s_prefabsById[prefabId];
        if (prefab == null) return;

        GameObject enemy = Instantiate(prefab, new Vector3(pos.x, pos.y, 0f), Quaternion.identity);
        var handle = enemy.GetComponent<LightweightEnemyHandle>();
        if (handle == null)
        {
            handle = enemy.AddComponent<LightweightEnemyHandle>();
        }
        handle.Initialize(enemyId, prefabId, pos, 0f);
        RegisterHandle(handle);

        if (enemy.TryGetComponent<EnemyTakeDamage>(out var td))
        {
            td.InitializeLightweightClientHp(maxHp);
        }

        if (enemy.TryGetComponent<WaveObj>(out var waveObj))
        {
            waveObj.PopAnimLocal();
        }
    }

    private static void SpawnLightweightBulletClient(byte prefabId, Vector2 pos, float angleDeg, ulong targetClientId)
    {
        if (prefabId >= s_prefabsById.Count) return;
        GameObject prefab = s_prefabsById[prefabId];
        if (prefab == null) return;

        GameObject targetPlayer = null;
        if (targetClientId != ulong.MaxValue)
        {
            if (!s_playerByClientId.TryGetValue(targetClientId, out targetPlayer) || targetPlayer == null)
            {
                targetPlayer = null;
                var nm = NetworkManager.Singleton;
                if (nm != null && nm.SpawnManager != null)
                {
                    var spawned = nm.SpawnManager.SpawnedObjectsList;
                    foreach (var netObj in spawned)
                    {
                        if (netObj != null && netObj.OwnerClientId == targetClientId && netObj.CompareTag("Player"))
                        {
                            targetPlayer = netObj.gameObject;
                            s_playerByClientId[targetClientId] = targetPlayer;
                            break;
                        }
                    }
                }
            }
        }

        float rad = angleDeg * Mathf.Deg2Rad;
        Vector2 dir = new Vector2(Mathf.Cos(rad), Mathf.Sin(rad));

        GameObject bullet = Instantiate(prefab, new Vector3(pos.x, pos.y, 0f), Quaternion.identity);
        if (bullet.TryGetComponent<EnemyShotBullet>(out var bulletScript))
        {
            bulletScript.SetupLightweightLocal(targetPlayer, dir);
        }
    }

    private static ushort AllocateEnemyId()
    {
        for (int tries = 0; tries < ushort.MaxValue; tries++)
        {
            ushort id = s_nextEnemyId++;
            if (id == 0) id = s_nextEnemyId++;
            if (!s_handlesById.ContainsKey(id))
            {
                return id;
            }
        }
        return s_nextEnemyId++;
    }

    private static bool TryGetPrefabId(GameObject prefab, out byte prefabId)
    {
        prefabId = 0;
        if (prefab == null) return false;

        EnsurePrefabTableBuilt(NetworkManager.Singleton);
        if (s_prefabIdByObject.TryGetValue(prefab, out prefabId))
        {
            return true;
        }

        string cleanName = prefab.name.Replace("(Clone)", "").Trim();
        if (s_prefabIdByName.TryGetValue(cleanName, out prefabId))
        {
            s_prefabIdByObject[prefab] = prefabId;
            return true;
        }
        return false;
    }

    private static void EnsurePrefabTableBuilt(NetworkManager nm)
    {
        if (s_prefabTableBuilt || nm == null || nm.NetworkConfig == null || nm.NetworkConfig.Prefabs == null) return;

        var uniquePrefabs = new Dictionary<string, GameObject>(StringComparer.Ordinal);
        foreach (var list in nm.NetworkConfig.Prefabs.NetworkPrefabsLists)
        {
            if (list == null) continue;
            foreach (var entry in list.PrefabList)
            {
                if (entry.Prefab == null) continue;
                string name = entry.Prefab.name;
                if (!uniquePrefabs.ContainsKey(name))
                {
                    uniquePrefabs.Add(name, entry.Prefab);
                }
            }
        }

        var sortedNames = new List<string>(uniquePrefabs.Keys);
        sortedNames.Sort(StringComparer.Ordinal);

        s_prefabsById.Clear();
        s_prefabIdByName.Clear();
        int limit = Mathf.Min(sortedNames.Count, 255);
        for (int i = 0; i < limit; i++)
        {
            string name = sortedNames[i];
            s_prefabsById.Add(uniquePrefabs[name]);
            s_prefabIdByName[name] = (byte)i;
        }

        s_prefabTableBuilt = true;
    }

    private static bool HasRemoteClient(NetworkManager nm)
    {
        var ids = nm.ConnectedClientsIds;
        bool isHost = nm.IsHost;
        for (int i = 0; i < ids.Count; i++)
        {
            if (!isHost || ids[i] != nm.LocalClientId) return true;
        }
        return false;
    }

    private static void SendToNonHostClients(NetworkManager nm, string msgName, FastBufferWriter writer, NetworkDelivery delivery)
    {
        var ids = nm.ConnectedClientsIds;
        bool isHost = nm.IsHost;
        ulong localId = nm.LocalClientId;
        s_nonHostClientIdsScratch.Clear();
        for (int i = 0; i < ids.Count; i++)
        {
            ulong clientId = ids[i];
            if (isHost && clientId == localId) continue;
            s_nonHostClientIdsScratch.Add(clientId);
        }

        if (s_nonHostClientIdsScratch.Count > 0)
        {
            nm.CustomMessagingManager.SendNamedMessage(msgName, s_nonHostClientIdsScratch, writer, delivery);
        }
    }

    private static short QuantizePos(float v) => (short)Mathf.RoundToInt(Mathf.Clamp(v * PosQuantizeScale, short.MinValue, short.MaxValue));
    private static short QuantizeAngle(float deg) => (short)Mathf.RoundToInt(Mathf.Clamp(deg * AngleQuantizeScale, short.MinValue, short.MaxValue));

    private static void PruneNullHandles()
    {
        for (int i = s_activeHandles.Count - 1; i >= 0; i--)
        {
            if (s_activeHandles[i] == null)
            {
                RemoveActiveHandleAt(i);
            }
        }
    }

    private void EnsureHandlersRegistered(NetworkManager nm)
    {
        if (nm == null || nm.CustomMessagingManager == null) return;
        if (_registeredNetworkManager != nm) _handlersRegistered = false;
        if (_handlersRegistered) return;

        try
        {
            var cmm = nm.CustomMessagingManager;
            cmm.UnregisterNamedMessageHandler(MsgReliableBatch);
            cmm.UnregisterNamedMessageHandler(MsgUnreliableBatch);
            cmm.UnregisterNamedMessageHandler(MsgClientHitBatch);
            cmm.UnregisterNamedMessageHandler(MsgClientBombTrigger);

            cmm.RegisterNamedMessageHandler(MsgReliableBatch, OnReceiveReliableBatch);
            cmm.RegisterNamedMessageHandler(MsgUnreliableBatch, OnReceiveUnreliableBatch);
            cmm.RegisterNamedMessageHandler(MsgClientHitBatch, OnReceiveClientHitBatch);
            cmm.RegisterNamedMessageHandler(MsgClientBombTrigger, OnReceiveClientBombTrigger);

            _registeredNetworkManager = nm;
            _handlersRegistered = true;
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[EnemySyncManager] ハンドラ登録待機中: {ex.Message}");
        }
    }

    private void UnregisterHandlers()
    {
        var nm = _registeredNetworkManager != null ? _registeredNetworkManager : NetworkManager.Singleton;
        if (nm != null && nm.CustomMessagingManager != null && _handlersRegistered)
        {
            try
            {
                var cmm = nm.CustomMessagingManager;
                cmm.UnregisterNamedMessageHandler(MsgReliableBatch);
                cmm.UnregisterNamedMessageHandler(MsgUnreliableBatch);
                cmm.UnregisterNamedMessageHandler(MsgClientHitBatch);
                cmm.UnregisterNamedMessageHandler(MsgClientBombTrigger);
            }
            catch
            {
                // 終了時例外は無視
            }
        }
        _handlersRegistered = false;
        _registeredNetworkManager = null;
    }
}
