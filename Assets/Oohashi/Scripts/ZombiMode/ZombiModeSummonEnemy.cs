using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

public class ZombiModeSummonEnemy : NetworkBehaviour
{
    [System.Serializable]
    public struct EnemyAndSpawnOdds
    {
        [Tooltip("出現させる敵")]
        public GameObject enemy;
        [Tooltip("出現確率")]
        public int odds;
    }

    [SerializeField, Header("出現させる敵の格納場所")]
    private List<EnemyAndSpawnOdds> _enemyList = new List<EnemyAndSpawnOdds>();
    [SerializeField, Header("敵が湧く半径")]
    private int _enemySpawnRadius = 5;
    [SerializeField, Header("1ウェーブ終わるたびに何m出現範囲を広げるか")]
    private int _spawnRadiusPlusValue = 1;
    [SerializeField, Header("何mに一体敵が湧くか")]
    private int _enemyApartSpawnMeters = 2;
    [SerializeField, Header("敵が湧く間隔")]
    private float _enemySpawnInterval = 5;
    public float EnemySpawnInterval
    {
        get { return _enemySpawnInterval; }
    }
    [SerializeField, Header("インターバルを何秒ずつ短縮するか")]
    private float _intervalReductionTime = 0.1f;


    private float _enemyPopTime = 10f;
    private float _popTimer = 0;

    private List<Vector2> _spawnPositions =  new List<Vector2>();
    private Vector2 _center = Vector2.zero;

    private int _divisionValueIncludeValue = 0;

    private bool _isSpawnStop = false;

    private int _spawnCount = 0;
    public int SpawnCount
    {
        get { return _spawnCount; }
    }
    private bool _hasPoppedAtLeastOnce = false;
    private float _clearAllDelayTimer = 0f;
    private bool _isWaitingForClearAll = false;

    // 1 FixedUpdate あたりの最大ネットワークスポーン数（一斉SpawnによるTCP送信バッファ溢れ・切断を防止）
    private const int MAX_NETWORK_SPAWNS_PER_STEP = 2;

    private struct PendingSpawnEntry
    {
        public GameObject Prefab;
        public Vector3 Position;
    }

    private readonly Queue<PendingSpawnEntry> _pendingSpawns = new Queue<PendingSpawnEntry>();

    // --- サバイバルモード用: ポップのタイミング通知・生存数上限管理 ---
    private static readonly List<ZombiModeSummonEnemy> s_instances = new List<ZombiModeSummonEnemy>();
    private static readonly List<GameObject> s_spawnedEnemies = new List<GameObject>();
    public static event System.Action<ZombiModeSummonEnemy> OnAnyPopped;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStaticState()
    {
        s_instances.Clear();
        s_spawnedEnemies.Clear();
        OnAnyPopped = null;
    }

    /// <summary>ウェーブ進行・スライダー表示の基準にする、実際に稼働中のスポナー</summary>
    public static ZombiModeSummonEnemy Primary
    {
        get
        {
            bool isNetworked = NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening;
            for (int i = 0; i < s_instances.Count; i++)
            {
                var inst = s_instances[i];
                if (inst == null || !inst.isActiveAndEnabled) continue;
                // Wave プレハブ内の未スポーンなダミーではなく、実際にサーバーで稼働しているスポナーのみ採用
                if (isNetworked && (!inst.IsSpawned || !inst.IsServer)) continue;
                return inst;
            }
            return null;
        }
    }

    public static void StopAllActiveSpawners()
    {
        for (int i = 0; i < s_instances.Count; i++)
        {
            if (s_instances[i] != null)
            {
                s_instances[i].SpawnStop();
            }
        }
    }

    public static void RestartAllActiveSpawners()
    {
        for (int i = 0; i < s_instances.Count; i++)
        {
            var inst = s_instances[i];
            if (inst != null && inst.IsSpawned && inst.IsServer)
            {
                inst.SpawnRestart();
            }
        }
    }

    public static int TotalSpawnCountAcrossInstances()
    {
        int total = 0;
        for (int i = 0; i < s_instances.Count; i++)
        {
            if (s_instances[i] != null)
            {
                total += s_instances[i].SpawnCount;
            }
        }
        return total;
    }

    /// <summary>このスポナーが生成して現在フィールドに残っている敵（およびスポーン待機キュー）の総数</summary>
    public static int AliveSpawnedCount
    {
        get
        {
            s_spawnedEnemies.RemoveAll(e => e == null);
            int pendingTotal = 0;
            for (int i = 0; i < s_instances.Count; i++)
            {
                if (s_instances[i] != null)
                {
                    pendingTotal += s_instances[i]._pendingSpawns.Count;
                }
            }
            return s_spawnedEnemies.Count + pendingTotal;
        }
    }

    public float PopRemainingSeconds =>
        SurvivalModeManager.Instance != null && SurvivalModeManager.Instance.IsWaitingForStartBanner
            ? PopIntervalSeconds
            : Mathf.Max(0f, _enemySpawnInterval - _popTimer);
    public float PopIntervalSeconds => Mathf.Max(0.1f, _enemySpawnInterval);
    public bool IsSpawnStopped => _isSpawnStop;
    public bool IsWaitingForClearAll => _isWaitingForClearAll;

    /// <summary>
    /// SurvivalWaveConfig が割り当てられている場合、現在のティアに応じたポップ間隔・スポーン半径を反映する。
    /// </summary>
    public void ApplySurvivalWaveConfigIfPresent()
    {
        var survival = SurvivalModeManager.Instance;
        if (survival == null || survival.WaveConfig == null) return;

        SurvivalResolvedTier tier = survival.CurrentResolvedTier;
        _enemySpawnInterval = tier.PopIntervalSeconds;
        _enemySpawnRadius = tier.SpawnRadius;
    }

    private void OnEnable()
    {
        if (!s_instances.Contains(this)) s_instances.Add(this);
    }

    private void OnDisable()
    {
        _pendingSpawns.Clear();
        s_instances.Remove(this);
    }

    private void ShufflePositions()
    {
        for (int i = _spawnPositions.Count - 1; i > 0; i--)
        {
            int j = Random.Range(0, i + 1);
            (_spawnPositions[i], _spawnPositions[j]) = (_spawnPositions[j], _spawnPositions[i]);
        }
    }

    private void Start()
    {
        if (JsonSaver.Instance != null && JsonSaver.Instance.EnemyJson != null)
        {
            _enemyPopTime = JsonSaver.Instance.EnemyJson.EnemyPopTime;
        }

        ApplySurvivalWaveConfigIfPresent();

        // サバイバルモードではスタートバナー終了直後に WAVE 01 の敵を即座にポップさせる
        _popTimer = SurvivalModeManager.Instance != null
            ? _enemySpawnInterval
            : Mathf.Max(0, _enemyPopTime - 5f);

        _center = this.transform.position;
        //円形のスポーン地点、東西南北に1体ずつスポーンさせるため最小単位は4
        //ウェーブが増えるたびに範囲が広がり、_enemySpawnRadiusを_enemyApartSpawnMetersで割った数(x)*4
        //centerに_enemyApartSpawnMetersにxを掛けた値を足し算or引き算した座標をスポーン地点とする
        CalcAndSetSpawnPos();
    }

    private void FixedUpdate()
    {
        bool isServerAuthority = NetworkManager.Singleton == null ||
                                 !NetworkManager.Singleton.IsListening ||
                                 (IsSpawned && IsServer);
        if (!isServerAuthority) return;
        if (_isSpawnStop)
        {
            _isWaitingForClearAll = false;
            return;
        }

        // フレーム分散キューに溜まっている敵を少しずつスポーンする
        ProcessPendingSpawns();

        if (SurvivalModeManager.Instance != null && SurvivalModeManager.Instance.IsWaitingForStartBanner)
        {
            return;
        }

        var waveConfig = SurvivalModeManager.Instance != null ? SurvivalModeManager.Instance.WaveConfig : null;
        SurvivalPopTriggerMode triggerMode = waveConfig != null
            ? waveConfig.PopTriggerMode
            : SurvivalPopTriggerMode.TimerOnly;
        float clearDelay = waveConfig != null ? waveConfig.ClearAllNextPopDelaySeconds : 0.8f;

        if (triggerMode == SurvivalPopTriggerMode.ClearAllOnly && _hasPoppedAtLeastOnce)
        {
            if (AliveSpawnedCount > 0)
            {
                _isWaitingForClearAll = true;
                _clearAllDelayTimer = 0f;
                _popTimer = 0f;
                return;
            }

            _isWaitingForClearAll = false;
            _clearAllDelayTimer += Time.fixedDeltaTime;
            _popTimer = Mathf.Clamp(_enemySpawnInterval - Mathf.Max(0f, clearDelay - _clearAllDelayTimer), 0f, _enemySpawnInterval);
            if (_clearAllDelayTimer >= clearDelay)
            {
                _clearAllDelayTimer = 0f;
                CalcAndSetSpawnPos();
                PopEnemy();
            }
            return;
        }

        _isWaitingForClearAll = false;
        _popTimer += Time.fixedDeltaTime;

        // ハイブリッド方式: 敵を全滅させたら残り時間を短いディレイまで一気に短縮して次をポップ
        if (triggerMode == SurvivalPopTriggerMode.TimerOrClearAll && _hasPoppedAtLeastOnce && AliveSpawnedCount == 0)
        {
            float acceleratedTimer = Mathf.Max(0f, _enemySpawnInterval - clearDelay);
            if (_popTimer < acceleratedTimer)
            {
                _popTimer = acceleratedTimer;
            }
        }

        if (_popTimer >= _enemySpawnInterval)
        {
            CalcAndSetSpawnPos();
            PopEnemy();
        }
    }

    public void SpawnStop()
    {
        _isSpawnStop = true;
        _pendingSpawns.Clear();
        Debug.Log("スポーン停止");
    }

    public void SpawnRestart()
    {
        _isSpawnStop = false;
        Debug.Log("スポーン再開");
    }

    private void PopEnemy()
    {
        SurvivalModeManager survival = SurvivalModeManager.Instance;
        bool useWaveConfig = survival != null && survival.WaveConfig != null;
        SurvivalResolvedTier tier = useWaveConfig ? survival.CurrentResolvedTier : default;
        bool hasConfigEnemies = useWaveConfig && tier.EnemyTable != null && tier.EnemyTable.Count > 0;

        if (hasConfigEnemies || (_enemyList != null && _enemyList.Count > 0))
        {
            int spawnNum = _spawnPositions.Count;
            if (survival != null)
            {
                // サバイバルモードでは人数別スケーリング反映済みのポップ数・同時生存数上限を使用
                int maxAlive = survival.MaxAliveEnemies;
                int maxPerPop = survival.MaxEnemiesPerPop;
                int room = Mathf.Max(0, maxAlive - AliveSpawnedCount);
                spawnNum = Mathf.Min(spawnNum, maxPerPop, room);
            }
            if (spawnNum < _spawnPositions.Count)
            {
                ShufflePositions();
            }

            bool isNetworked = NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening;
            int spawnedImmediately = 0;
            int capBonus = survival != null ? survival.SpecialEnemyCapBonus : 0;
            for (int i = 0; i < spawnNum; i++)
            {
                GameObject spawnEnemy = hasConfigEnemies
                    ? SurvivalWaveConfig.PickEnemyPrefab(tier.EnemyTable, CountAliveAcrossSurvivalByPrefab, capBonus)
                    : OddsLotteryGameObjectReturn();
                if (spawnEnemy == null && !hasConfigEnemies && _enemyList != null && _enemyList.Count > 0)
                {
                    spawnEnemy = _enemyList[0].enemy;
                }
                if (spawnEnemy == null) continue;

                if (isNetworked && spawnedImmediately >= MAX_NETWORK_SPAWNS_PER_STEP)
                {
                    _pendingSpawns.Enqueue(new PendingSpawnEntry
                    {
                        Prefab = spawnEnemy,
                        Position = _spawnPositions[i]
                    });
                }
                else
                {
                    SpawnEnemy(spawnEnemy, _spawnPositions[i]);
                    spawnedImmediately++;
                }
                _spawnCount++;
            }
        }

        if (!useWaveConfig)
        {
            _enemySpawnRadius += _spawnRadiusPlusValue;
            _enemySpawnInterval -= _intervalReductionTime;
            if (survival != null)
            {
                _enemySpawnRadius = Mathf.Min(_enemySpawnRadius, survival.MaxSpawnRadius);
                _enemySpawnInterval = Mathf.Max(_enemySpawnInterval, survival.MinPopIntervalSeconds);
            }
        }

        _hasPoppedAtLeastOnce = true;
        _clearAllDelayTimer = 0f;
        _popTimer = 0;
        OnAnyPopped?.Invoke(this);
        ApplySurvivalWaveConfigIfPresent();
    }
    /// <summary>
    /// ランダムな値を生成し、それに対応した配列番号を返す
    /// </summary>
    /// <returns></returns>
    private GameObject OddsLotteryGameObjectReturn()
    {

        int totalOdds = 0;
        //確率の合計値を求める
        foreach (EnemyAndSpawnOdds data in _enemyList)
        {
            totalOdds += data.odds;
        }

        // 合計が0以下の場合は抽選できないため終了
        if (totalOdds <= 0) return null;
        int randomValue = Random.Range(1, totalOdds);
        foreach(EnemyAndSpawnOdds data in _enemyList)
        {
            if(randomValue < data.odds)
            {
                return data.enemy;
            }
            randomValue -= data.odds;
        }

        return null;
    }
    /// <summary>
    /// 指定プレハブ由来で現在フィールド上に生存している通常ウェーブ敵＋イベント敵の合計数を返す。
    /// </summary>
    public static int CountAliveAcrossSurvivalByPrefab(GameObject prefab)
    {
        if (prefab == null) return 0;

        string baseName = prefab.name;
        string cloneName = baseName + "(Clone)";
        int count = 0;

        for (int i = s_spawnedEnemies.Count - 1; i >= 0; i--)
        {
            var go = s_spawnedEnemies[i];
            if (go == null)
            {
                s_spawnedEnemies.RemoveAt(i);
                continue;
            }
            if (go.name == baseName || go.name == cloneName)
            {
                count++;
            }
        }

        for (int i = 0; i < s_instances.Count; i++)
        {
            var inst = s_instances[i];
            if (inst == null || inst._pendingSpawns.Count == 0) continue;
            foreach (var entry in inst._pendingSpawns)
            {
                if (entry.Prefab != null && (entry.Prefab.name == baseName || entry.Prefab.name == cloneName))
                {
                    count++;
                }
            }
        }

        var survival = SurvivalModeManager.Instance;
        if (survival != null && survival.EnemySpawnerService != null)
        {
            count += survival.EnemySpawnerService.CountAliveByPrefab(prefab);
        }

        return count;
    }

    private void ProcessPendingSpawns()
    {
        if (_pendingSpawns.Count == 0) return;

        int spawned = 0;
        while (_pendingSpawns.Count > 0 && spawned < MAX_NETWORK_SPAWNS_PER_STEP)
        {
            PendingSpawnEntry entry = _pendingSpawns.Dequeue();
            SpawnEnemy(entry.Prefab, entry.Position);
            spawned++;
        }
    }

    private void SpawnEnemy(GameObject prefab, Vector3 pos)
    {
        if (prefab == null) return;

        // 雑魚敵（EnemyNetworkTransform持ち・非ボス・非アーマー）は軽量統合同期モードで生成し、
        // NGO NetworkObject.Spawn() の通信負荷を完全に回避する
        if (EnemySyncManager.CanUseLightweightEnemySync(prefab))
        {
            GameObject lwEnemy = EnemySyncManager.SpawnLightweightEnemyServer(prefab, pos, Quaternion.identity, enemy =>
            {
                EnemyTakeDamage takeDamage = enemy.GetComponent<EnemyTakeDamage>();
                if (takeDamage != null)
                {
                    takeDamage.SetZombiMode();
                    if (SurvivalModeManager.Instance != null)
                    {
                        bool isBossOrMidBoss = takeDamage is MediumArmorTakeDamage || takeDamage is BossHP;
                        takeDamage.ApplySurvivalWaveScaling(SurvivalModeManager.Instance.GetEnemyHpMultiplier(isBossOrMidBoss));
                    }
                }
            });
            if (lwEnemy != null)
            {
                s_spawnedEnemies.Add(lwEnemy);
                return;
            }
        }

        GameObject enemy = Instantiate(prefab, pos, Quaternion.identity);
        NetworkObject nEnemy = enemy.GetComponent<NetworkObject>();

        if (nEnemy != null)
        {
            // ネットワーク上にスポーンさせる（WaveObj.OnNetworkSpawn() 内で PopAnim が自動再生される）
            nEnemy.Spawn(destroyWithScene: true);
            s_spawnedEnemies.Add(enemy);

            EnemyTakeDamage takeDamage = enemy.GetComponent<EnemyTakeDamage>();
            if (takeDamage != null)
            {
                takeDamage.SetZombiMode();
                if (SurvivalModeManager.Instance != null)
                {
                    bool isBossOrMidBoss = takeDamage is MediumArmorTakeDamage || takeDamage is BossHP;
                    takeDamage.ApplySurvivalWaveScaling(SurvivalModeManager.Instance.GetEnemyHpMultiplier(isBossOrMidBoss));
                }
            }
        }
    }




    private void CalcAndSetSpawnPos()
    {
        _spawnPositions.Clear();

        var survival = SurvivalModeManager.Instance;
        if (survival != null)
        {
            BuildSurvivalFormationPositions(survival);
            return;
        }

        _divisionValueIncludeValue = _enemySpawnRadius / Mathf.Max(1, _enemyApartSpawnMeters);
        for (int i = 1; i <= _divisionValueIncludeValue; i++)
        {
            int calcValue = _enemyApartSpawnMeters * i;
            //北
            _spawnPositions.Add(new Vector2(_center.x, _center.y + calcValue));
            //南
            _spawnPositions.Add(new Vector2(_center.x, _center.y - calcValue));
            //東
            _spawnPositions.Add(new Vector2(_center.x + calcValue, _center.y));
            //西
            _spawnPositions.Add(new Vector2(_center.x - calcValue, _center.y));
        }
    }

    /// <summary>
    /// サバイバルモード専用: ステージプレハブ内の SurvivalEnemySpawnPoint が設定されている場合は
    /// 人数に応じた複数スポーンポイントからランダム範囲内へ出現位置を生成する。
    /// 未設定時は従来のフォーメーション湧きへフォールバックする。
    /// </summary>
    private void BuildSurvivalFormationPositions(SurvivalModeManager survival)
    {
        int wave = Mathf.Max(1, survival.CurrentWaveNumber);
        int desiredPerPop = Mathf.Max(4, survival.MaxEnemiesPerPop);
        var locator = survival.ArenaLocator;

        if (TryBuildFromStageSpawnPoints(survival, wave, desiredPerPop, locator))
        {
            return;
        }

        float maxRadius = Mathf.Max(3f, _enemySpawnRadius);
        float minRadius = Mathf.Max(2.2f, maxRadius * 0.45f);

        // ウェーブが上がるほど全方位化・多重化
        int directions = wave <= 2 ? 4 : (wave <= 5 ? 8 : (wave <= 9 ? 12 : 16));
        int ringCount = wave <= 3 ? 1 : (wave <= 8 ? 2 : 3);
        int candidateCount = Mathf.Max(desiredPerPop, directions * ringCount);

        if (locator != null)
        {
            var sampled = new List<Vector3>(candidateCount);
            Vector3 ringCenter = new Vector3(_center.x, _center.y, 0f);

            // 中盤以降（WAVE 6+）は3回に1回、生存プレイヤー群の周囲を包囲するフォーメーションを混ぜる
            if (wave >= 6 && (wave % 3 == 0) && SurvivalPlayerAgent.ActiveAgents.Count > 0)
            {
                Vector3 playerSum = Vector3.zero;
                int standing = 0;
                var agents = SurvivalPlayerAgent.ActiveAgents;
                for (int i = 0; i < agents.Count; i++)
                {
                    if (agents[i] == null) continue;
                    var st = agents[i].State;
                    if (st != null && st.IsIncapacitated) continue;
                    playerSum += agents[i].transform.position;
                    standing++;
                }
                if (standing > 0)
                {
                    ringCenter = playerSum / standing;
                    minRadius = Mathf.Max(4.5f, minRadius);
                    maxRadius = Mathf.Max(minRadius + 2.5f, maxRadius);
                }
            }

            locator.SampleBurstPositionsAround(ringCenter, candidateCount, minRadius, maxRadius, sampled);
            for (int i = 0; i < sampled.Count; i++)
            {
                _spawnPositions.Add(new Vector2(sampled[i].x, sampled[i].y));
            }
            return;
        }

        // フォールバック（Locator 不在時）
        float angleOffset = Random.Range(0f, Mathf.PI * 2f);
        for (int r = 1; r <= ringCount; r++)
        {
            float rad = Mathf.Lerp(minRadius, maxRadius, ringCount == 1 ? 1f : (float)(r - 1) / (ringCount - 1));
            for (int d = 0; d < directions; d++)
            {
                float angle = angleOffset + (Mathf.PI * 2f * d) / directions + (r * 0.25f);
                _spawnPositions.Add(new Vector2(_center.x + Mathf.Cos(angle) * rad, _center.y + Mathf.Sin(angle) * rad));
            }
        }
    }

    private bool TryBuildFromStageSpawnPoints(
        SurvivalModeManager survival,
        int wave,
        int desiredPerPop,
        SurvivalArenaLocator locator)
    {
        int playerCount = Mathf.Max(1, SurvivalPlayerAgent.ActiveAgents.Count);
        var eligiblePoints = new List<SurvivalEnemySpawnPoint>(8);

        var stage = StageController.ActiveStage;
        if (stage != null && stage.SurvivalEnemySpawnPoints != null && stage.SurvivalEnemySpawnPoints.Count > 0)
        {
            var pts = stage.SurvivalEnemySpawnPoints;
            for (int i = 0; i < pts.Count; i++)
            {
                if (pts[i] != null && pts[i].IsEligibleForPlayerCount(playerCount))
                {
                    eligiblePoints.Add(pts[i]);
                }
            }
        }
        else
        {
            var found = FindObjectsByType<SurvivalEnemySpawnPoint>(FindObjectsSortMode.None);
            for (int i = 0; i < found.Length; i++)
            {
                if (found[i] != null && found[i].IsEligibleForPlayerCount(playerCount))
                {
                    eligiblePoints.Add(found[i]);
                }
            }
        }

        if (eligiblePoints.Count == 0)
        {
            return false;
        }

        // 人数が多いほど同時に使用するスポーンポイント数を増やす（1人:1〜2箇所 / 2人:2箇所 / 3人:3箇所 / 4人+:4箇所）
        int targetPointCount = playerCount == 1
            ? (wave >= 4 ? 2 : 1)
            : Mathf.Clamp(playerCount, 2, 4);
        int activePointCount = Mathf.Min(eligiblePoints.Count, targetPointCount);

        // ランダムにスポーンポイントを選出（毎回同じ場所ばかりにならないようシャッフル）
        for (int i = eligiblePoints.Count - 1; i > 0; i--)
        {
            int j = Random.Range(0, i + 1);
            (eligiblePoints[i], eligiblePoints[j]) = (eligiblePoints[j], eligiblePoints[i]);
        }

        // 選出された複数ポイントへ均等に敵の出現座標を割り振る
        int candidateCount = Mathf.Max(desiredPerPop, activePointCount * 2);
        for (int i = 0; i < candidateCount; i++)
        {
            var point = eligiblePoints[i % activePointCount];
            _spawnPositions.Add(point.SampleRandomPosition(locator));
        }

        return _spawnPositions.Count > 0;
    }

    public void AdditionBossInList(GameObject bossObj, int odds)
    {
        EnemyAndSpawnOdds eAo = new EnemyAndSpawnOdds();
        eAo.enemy = bossObj;
        eAo.odds = odds;
        _enemyList.Add(eAo);
    }
}
