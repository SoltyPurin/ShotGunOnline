using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using System.Collections;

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

    /// <summary>このスポナーが生成して現在フィールドに残っている敵の総数</summary>
    public static int AliveSpawnedCount
    {
        get
        {
            s_spawnedEnemies.RemoveAll(e => e == null);
            return s_spawnedEnemies.Count;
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
                // サバイバルモードでは 1 回のポップ数と同時生存数に上限を設けて過剰スポーン（クラッシュ）を防ぐ
                int maxAlive = useWaveConfig ? tier.MaxAliveEnemies : survival.MaxAliveEnemies;
                int maxPerPop = useWaveConfig ? tier.MaxEnemiesPerPop : survival.MaxEnemiesPerPop;
                int room = Mathf.Max(0, maxAlive - AliveSpawnedCount);
                spawnNum = Mathf.Min(spawnNum, maxPerPop, room);
            }
            if (spawnNum < _spawnPositions.Count)
            {
                ShufflePositions();
            }

            for (int i = 0; i < spawnNum; i++)
            {
                GameObject spawnEnemy = hasConfigEnemies
                    ? SurvivalWaveConfig.PickEnemyPrefab(tier.EnemyTable)
                    : OddsLotteryGameObjectReturn();
                if (spawnEnemy == null && _enemyList != null && _enemyList.Count > 0)
                {
                    spawnEnemy = _enemyList[0].enemy;
                }
                SpawnEnemy(spawnEnemy, _spawnPositions[i]);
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
        Debug.Log("ここまで湧いた敵の数は" + _spawnCount);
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
    private void SpawnEnemy(GameObject prefab, Vector3 pos)
    {
        if (prefab == null) return;

        GameObject enemy = Instantiate(prefab, pos, Quaternion.identity);
        NetworkObject nEnemy = enemy.GetComponent<NetworkObject>();

        if (nEnemy != null)
        {
            // ネットワーク上にスポーンさせる（WaveObj.OnNetworkSpawn() 内で PopAnim が自動再生される）
            nEnemy.Spawn();
            s_spawnedEnemies.Add(enemy);

            EnemyTakeDamage takeDamage = enemy.GetComponent<EnemyTakeDamage>();
            if(takeDamage != null)
            {
                takeDamage.SetZombiMode();
                if (SurvivalModeManager.Instance != null)
                {
                    takeDamage.ApplySurvivalWaveScaling(SurvivalModeManager.Instance.GetEnemyHpMultiplier());
                }
            }
        }
    }




    private void CalcAndSetSpawnPos()
    {
        _divisionValueIncludeValue = _enemySpawnRadius / _enemyApartSpawnMeters;
        _spawnPositions.Clear();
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

    public void AdditionBossInList(GameObject bossObj, int odds)
    {
        EnemyAndSpawnOdds eAo = new EnemyAndSpawnOdds();
        eAo.enemy = bossObj;
        eAo.odds = odds;
        _enemyList.Add(eAo);
    }
}
