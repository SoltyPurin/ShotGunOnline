using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// 突発ワールドイベント等から「指定座標の周囲に敵を一斉出現させる」「イベント専用ターゲット敵を出す」ためのスポーン基盤。
/// ZombiModeSummonEnemy の通常枠（s_spawnedEnemies）とは完全に独立した予約枠（Reserve Cap）で管理するため、
/// 1. 通常敵が上限に達していてもイベント周辺の敵が確実に湧く
/// 2. 通常ウェーブの全滅判定（ClearAllOnly / TimerOrClearAll）と一切競合しない
/// という分離を保証する。
/// </summary>
public class SurvivalEnemySpawnerService
{
    // 1ステップあたりの最大ネットワークスポーン数と間隔（高FPSホストでも秒間Spawnレートが跳ね上がらないよう時間ベースで制御）
    private const int MaxSpawnsPerStep = 2;
    private const float SpawnStepIntervalSeconds = 0.05f; // 最大40体/秒
    private float _nextSpawnStepTime = 0f;

    private struct PendingEventSpawn
    {
        public GameObject Prefab;
        public Vector3 Position;
        public SurvivalSpawnCategory Category;
        public int EventInstanceId;
        public float CustomHpScale;
    }

    private readonly List<GameObject> _activeEventEnemies = new List<GameObject>(32);
    private readonly List<Vector3> _positionBuffer = new List<Vector3>(24);
    private readonly List<PendingEventSpawn> _pendingSpawns = new List<PendingEventSpawn>(24);

    /// <summary>現在生存しているイベント枠の敵総数（待機キュー含む）</summary>
    public int AliveEventEnemyCount
    {
        get
        {
            PruneDestroyedEnemies();
            return _activeEventEnemies.Count + _pendingSpawns.Count;
        }
    }

    public void ResetServer()
    {
        _activeEventEnemies.Clear();
        _positionBuffer.Clear();
        _pendingSpawns.Clear();
        _nextSpawnStepTime = 0f;
    }

    /// <summary>
    /// フレーム分散キューに溜まっているイベント敵を時間ベースで少量ずつスポーンする（サーバーUpdateから毎フレーム呼ぶ）。
    /// </summary>
    public void ProcessPendingSpawnsServer()
    {
        if (_pendingSpawns.Count == 0 || !IsServerReady()) return;

        float now = Time.unscaledTime;
        if (now < _nextSpawnStepTime) return;
        _nextSpawnStepTime = now + SpawnStepIntervalSeconds;

        int count = Mathf.Min(MaxSpawnsPerStep, _pendingSpawns.Count);
        for (int i = 0; i < count; i++)
        {
            PendingEventSpawn entry = _pendingSpawns[0];
            _pendingSpawns.RemoveAt(0);
            if (entry.Prefab == null) continue;

            SpawnTaggedEnemyInternal(
                entry.Prefab,
                entry.Position,
                entry.Category,
                entry.EventInstanceId,
                entry.CustomHpScale);
        }
    }

    /// <summary>
    /// 指定プレハブ由来で現在生存しているイベント枠の敵数を返す。
    /// </summary>
    public int CountAliveByPrefab(GameObject prefab)
    {
        if (prefab == null) return 0;
        PruneDestroyedEnemies();
        string baseName = prefab.name;
        string cloneName = baseName + "(Clone)";
        int count = 0;
        for (int i = 0; i < _activeEventEnemies.Count; i++)
        {
            var go = _activeEventEnemies[i];
            if (go != null && (go.name == baseName || go.name == cloneName))
            {
                count++;
            }
        }
        for (int i = 0; i < _pendingSpawns.Count; i++)
        {
            var p = _pendingSpawns[i].Prefab;
            if (p != null && (p.name == baseName || p.name == cloneName))
            {
                count++;
            }
        }
        return count;
    }

    /// <summary>
    /// 指定したイベントインスタンスIDに紐づいて現在生存している敵の数を返す。
    /// </summary>
    public int GetAliveCountByEvent(int eventInstanceId)
    {
        PruneDestroyedEnemies();
        int count = 0;
        for (int i = 0; i < _activeEventEnemies.Count; i++)
        {
            var go = _activeEventEnemies[i];
            if (go != null &&
                go.TryGetComponent<SurvivalSpawnedEnemyTag>(out var tag) &&
                tag.EventInstanceId == eventInstanceId)
            {
                count++;
            }
        }
        for (int i = 0; i < _pendingSpawns.Count; i++)
        {
            if (_pendingSpawns[i].EventInstanceId == eventInstanceId)
            {
                count++;
            }
        }
        return count;
    }

    /// <summary>
    /// 指定座標（祭壇や宝箱など）の周囲リング上に、イベント専用枠を使って敵を一斉スポーンさせる（サーバー権威）。
    /// customEnemyTable が未指定の場合は現在のウェーブティアの敵テーブルを自動使用する。
    /// </summary>
    public int SpawnBurstAroundServer(
        Vector3 center,
        int desiredCount,
        float minRadius,
        float maxRadius,
        int eventInstanceId,
        int maxEventAliveCap,
        SurvivalArenaLocator locator,
        IReadOnlyList<SurvivalEnemySpawnEntry> customEnemyTable = null,
        float customHpScale = 1f)
    {
        if (!IsServerReady() || desiredCount <= 0 || locator == null) return 0;

        PruneDestroyedEnemies();
        int room = Mathf.Max(0, Mathf.Max(1, maxEventAliveCap) - (_activeEventEnemies.Count + _pendingSpawns.Count));
        int spawnCount = Mathf.Min(desiredCount, room);
        if (spawnCount <= 0) return 0;

        IReadOnlyList<SurvivalEnemySpawnEntry> tableToUse = customEnemyTable;
        if ((tableToUse == null || tableToUse.Count == 0) && SurvivalModeManager.Instance != null)
        {
            tableToUse = SurvivalModeManager.Instance.CurrentResolvedTier.EnemyTable;
        }
        if (tableToUse == null || tableToUse.Count == 0) return 0;

        locator.SampleBurstPositionsAround(center, spawnCount, minRadius, maxRadius, _positionBuffer);

        bool isNetworked = NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening;
        int actualSpawned = 0;
        int immediateCount = 0;
        for (int i = 0; i < _positionBuffer.Count; i++)
        {
            GameObject prefab = SurvivalWaveConfig.PickEnemyPrefab(
                tableToUse,
                ZombiModeSummonEnemy.CountAliveAcrossSurvivalByPrefab);
            if (prefab == null) continue;

            if (isNetworked && immediateCount >= MaxSpawnsPerStep)
            {
                _pendingSpawns.Add(new PendingEventSpawn
                {
                    Prefab = prefab,
                    Position = _positionBuffer[i],
                    Category = SurvivalSpawnCategory.EventAssault,
                    EventInstanceId = eventInstanceId,
                    CustomHpScale = customHpScale
                });
                actualSpawned++;
                continue;
            }

            GameObject spawned = SpawnTaggedEnemyInternal(
                prefab,
                _positionBuffer[i],
                SurvivalSpawnCategory.EventAssault,
                eventInstanceId,
                customHpScale);
            if (spawned != null)
            {
                actualSpawned++;
                immediateCount++;
            }
        }

        return actualSpawned;
    }

    /// <summary>
    /// トレジャー敵やイベント護衛中ボスなど、イベントの主目標となる単体敵をスポーンさせる（サーバー権威）。
    /// イベント主目標は通常のイベント雑魚枠上限に関わらず確実にスポーンできる。
    /// </summary>
    public GameObject SpawnObjectiveEnemyServer(
        GameObject enemyPrefab,
        Vector3 position,
        int eventInstanceId,
        float customHpScale = 1f)
    {
        if (!IsServerReady() || enemyPrefab == null) return null;
        PruneDestroyedEnemies();
        return SpawnTaggedEnemyInternal(
            enemyPrefab,
            position,
            SurvivalSpawnCategory.EventObjective,
            eventInstanceId,
            customHpScale);
    }

    /// <summary>
    /// イベント終了・時間切れ時に、特定イベントIDに紐づく生存敵（例：逃げ切ったトレジャー敵）だけを安全にデスポーンする。
    /// </summary>
    public int DespawnEnemiesByEventIdServer(int eventInstanceId, SurvivalSpawnCategory? filterCategory = null)
    {
        if (!IsServerReady()) return 0;

        int removed = 0;
        for (int i = _pendingSpawns.Count - 1; i >= 0; i--)
        {
            var entry = _pendingSpawns[i];
            if (entry.EventInstanceId != eventInstanceId) continue;
            if (filterCategory.HasValue && entry.Category != filterCategory.Value) continue;
            _pendingSpawns.RemoveAt(i);
            removed++;
        }

        for (int i = _activeEventEnemies.Count - 1; i >= 0; i--)
        {
            GameObject enemy = _activeEventEnemies[i];
            if (enemy == null)
            {
                _activeEventEnemies.RemoveAt(i);
                continue;
            }

            if (!enemy.TryGetComponent<SurvivalSpawnedEnemyTag>(out var tag) || tag.EventInstanceId != eventInstanceId)
            {
                continue;
            }

            if (filterCategory.HasValue && tag.Category != filterCategory.Value)
            {
                continue;
            }

            _activeEventEnemies.RemoveAt(i);
            if (enemy.TryGetComponent<LightweightEnemyHandle>(out var lwHandle) && lwHandle.IsLightweightActive)
            {
                EnemySyncManager.DespawnLightweightEnemyServer(enemy);
            }
            else if (enemy.TryGetComponent<NetworkObject>(out var netObj) && netObj.IsSpawned)
            {
                netObj.Despawn(true);
            }
            else
            {
                Object.Destroy(enemy);
            }
            removed++;
        }

        return removed;
    }

    private GameObject SpawnTaggedEnemyInternal(
        GameObject prefab,
        Vector3 position,
        SurvivalSpawnCategory category,
        int eventInstanceId,
        float customHpScale)
    {
        // イベント主目標（トレジャー敵・護衛中ボス等）以外の雑魚敵は軽量統合同期モードで生成する
        if (category != SurvivalSpawnCategory.EventObjective && EnemySyncManager.CanUseLightweightEnemySync(prefab))
        {
            GameObject lwEnemy = EnemySyncManager.SpawnLightweightEnemyServer(prefab, position, Quaternion.identity, spawned =>
            {
                var lwTag = spawned.GetComponent<SurvivalSpawnedEnemyTag>();
                if (lwTag == null)
                {
                    lwTag = spawned.AddComponent<SurvivalSpawnedEnemyTag>();
                }
                lwTag.Initialize(category, eventInstanceId);

                if (spawned.TryGetComponent<EnemyTakeDamage>(out var lwTakeDamage))
                {
                    lwTakeDamage.SetZombiMode();
                    bool isBossOrMidBoss = lwTakeDamage is MediumArmorTakeDamage || lwTakeDamage is BossHP;
                    float baseMul = SurvivalModeManager.Instance != null
                        ? SurvivalModeManager.Instance.GetEnemyHpMultiplier(isBossOrMidBoss)
                        : 1f;
                    float totalHpMul = Mathf.Max(0.1f, baseMul * Mathf.Max(0.1f, customHpScale));
                    lwTakeDamage.ApplySurvivalWaveScaling(totalHpMul);
                }
            });

            if (lwEnemy != null)
            {
                _activeEventEnemies.Add(lwEnemy);
                return lwEnemy;
            }
        }

        GameObject enemy = Object.Instantiate(prefab, position, Quaternion.identity);
        if (!enemy.TryGetComponent<NetworkObject>(out var netObj))
        {
            Object.Destroy(enemy);
            return null;
        }

        var tag = enemy.GetComponent<SurvivalSpawnedEnemyTag>();
        if (tag == null)
        {
            tag = enemy.AddComponent<SurvivalSpawnedEnemyTag>();
        }
        tag.Initialize(category, eventInstanceId);

        netObj.Spawn(destroyWithScene: true);
        _activeEventEnemies.Add(enemy);

        if (enemy.TryGetComponent<EnemyTakeDamage>(out var takeDamage))
        {
            takeDamage.SetZombiMode();
            bool isBossOrMidBoss = takeDamage is MediumArmorTakeDamage || takeDamage is BossHP;
            float baseMul = SurvivalModeManager.Instance != null
                ? SurvivalModeManager.Instance.GetEnemyHpMultiplier(isBossOrMidBoss)
                : 1f;
            float totalHpMul = Mathf.Max(0.1f, baseMul * Mathf.Max(0.1f, customHpScale));
            takeDamage.ApplySurvivalWaveScaling(totalHpMul);
        }

        return enemy;
    }

    private void PruneDestroyedEnemies()
    {
        for (int i = _activeEventEnemies.Count - 1; i >= 0; i--)
        {
            if (_activeEventEnemies[i] == null)
            {
                _activeEventEnemies.RemoveAt(i);
            }
        }
    }

    private static bool IsServerReady()
    {
        var nm = NetworkManager.Singleton;
        return nm == null || !nm.IsListening || nm.IsServer;
    }
}
