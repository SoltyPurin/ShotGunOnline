using System.Collections;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
/// <summary>
/// ゾンビモードのクラス
/// 毎回同じ展開に同じ展開にしないためにObjListからランダムに敵を抜き出す
/// </summary>
public class ZombiWave : Wave
{
    [System.Serializable]
    public struct BossSpawnStruct
    {
        [Tooltip("出現させるボスのスポナー")]
        public GameObject bossSpawner;
        [Tooltip("何ウェーブに一回出現させる?")]
        public int spawnWaveCount;
    }
    [SerializeField, Header("ボス出現後何秒間雑魚のスポーンを止めるか")]
    private float _mobSpawnStopTime = 5.0f;
    [SerializeField,Header("ボスのスポナーと何ウェーブに一回出現させるか")]
    private List<BossSpawnStruct> _bossSpawnWaves = new List<BossSpawnStruct>();
    protected List<ZombiModeSummonEnemy> _summonEnemys = new List<ZombiModeSummonEnemy>();
    private int _currentWaveCount = 0;

    [SerializeField, Header("何秒でゾンビモードを終了するか")]
    private float _zombiModeEndTime = 120.0f;
    private bool _hasFinishedSurvival = false;

    public override void Start()
    {
        base.Start();
        _hasFinishedSurvival = false;

        // サバイバルモードで制限時間設定がある場合はそちらを反映
        if (SurvivalModeManager.Instance != null && SurvivalModeManager.Instance.TimeLimitSeconds > 0f)
        {
            _zombiModeEndTime = SurvivalModeManager.Instance.TimeLimitSeconds;
        }

        foreach (GimmickData data in _gimmickList)
        {
            ZombiModeSummonEnemy zombi = data._waveGimmick.GetComponent<ZombiModeSummonEnemy>();
            if (zombi != null )
            {
                _enemySpawnInterval += zombi.EnemySpawnInterval;
                _summonEnemys.Add(zombi);
            }
        }

        if (_summonEnemys.Count > 0)
        {
            _enemySpawnInterval /= _summonEnemys.Count;
        }

        // SurvivalModeManager がウェーブ進行・インターバルを管理している場合はそちらに任せる
        if (SurvivalModeManager.Instance == null)
        {
            StartCoroutine(CallCreateTime());
        }
    }

    public override void FixedUpdate()
    {
        base.FixedUpdate();
        if (_hasFinishedSurvival) return;

        // サバイバルモードで「全員の体力が0になったら終了（制限時間なし）」の場合は時間経過で終了しない
        bool endByAllDeadOnly = SurvivalModeManager.Instance != null &&
                                SurvivalModeManager.Instance.EndOnAllPlayersDead &&
                                SurvivalModeManager.Instance.TimeLimitSeconds <= 0f;
        if (endByAllDeadOnly)
        {
            return;
        }

        _zombiModeEndTime -= Time.fixedDeltaTime;
        if (_zombiModeEndTime <= 0)
        {
            FinishSurvivalMode();
        }
    }

    /// <summary>
    /// サバイバルモードを終了し、敵スポーン停止・スコア集計・リザルト遷移を実行する。
    /// </summary>
    public void FinishSurvivalMode()
    {
        if (_hasFinishedSurvival) return;
        _hasFinishedSurvival = true;

        ZombiModeSummonEnemy.StopAllActiveSpawners();
        int totalEnemyCount = ZombiModeSummonEnemy.TotalSpawnCountAcrossInstances();
        foreach (ZombiModeSummonEnemy summons in _summonEnemys)
        {
            if (summons == null) continue;
            summons.SpawnStop();
        }

        ScoreData scoreData = ScoreData._scoreData != null ? ScoreData._scoreData : FindAnyObjectByType<ScoreData>();
        if (scoreData != null)
        {
            scoreData.GetTotalEnemyCount(totalEnemyCount);
            if (SurvivalModeManager.Instance != null)
            {
                scoreData.SetSurvivalWaveRecord(
                    SurvivalModeManager.Instance.CurrentWaveNumber,
                    SurvivalModeManager.Instance.BestWaveNumber);
            }
        }

        SceneTransitionManager sceneTransition = FindAnyObjectByType<SceneTransitionManager>();
        if (sceneTransition != null)
        {
            sceneTransition.StartSceneTransition();
        }
    }

    public void PauseSpawnersForIntermission()
    {
        foreach (ZombiModeSummonEnemy summon in _summonEnemys)
        {
            summon?.SpawnStop();
        }
    }

    public void ResumeSpawnersForWave(int waveNumber)
    {
        _currentWaveCount = waveNumber;
        foreach (ZombiModeSummonEnemy summon in _summonEnemys)
        {
            summon?.SpawnRestart();
        }

        SpawnBossesForWave(waveNumber);
    }

    /// <summary>
    /// 指定ウェーブ数でボスを出現させる設定のスポナーを起動する（サーバーのみ）。
    /// </summary>
    public void SpawnBossesForWave(int waveNumber)
    {
        _currentWaveCount = waveNumber;
        if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsServer)
        {
            return;
        }

        // サバイバル最終ウェーブ到達時は、通常ボスではなく「覚醒・最終ボス」を1体だけ降臨させる
        var survival = SurvivalModeManager.Instance;
        if (survival != null && survival.IsFinalBossWave(waveNumber))
        {
            if (survival.HasSpawnedFinalBoss)
            {
                return;
            }

            foreach (BossSpawnStruct structs in _bossSpawnWaves)
            {
                if (structs.bossSpawner == null) continue;
                BossCharacterSpawn mainBossSpawner = structs.bossSpawner.GetComponent<BossCharacterSpawn>();
                if (mainBossSpawner == null) continue;

                mainBossSpawner.SpawnBoss();
                GameObject finalBossObj = mainBossSpawner.LastSpawnedBoss;
                if (finalBossObj != null && finalBossObj.TryGetComponent<SurvivalFinalBossController>(out var finalCtrl))
                {
                    finalCtrl.ActivateFinalBossServer(survival.FinalBossHpMultiplier);
                }
                survival.NotifyFinalBossSpawnedServer(finalBossObj);
                return;
            }
        }

        // 大ボスが出現するウェーブでは中ボスの同時重複スポーンと二重通知を避ける
        bool hasMainBossThisWave = false;
        foreach (BossSpawnStruct structs in _bossSpawnWaves)
        {
            if (structs.spawnWaveCount > 0 && waveNumber % structs.spawnWaveCount == 0 && structs.bossSpawner != null)
            {
                if (structs.bossSpawner.GetComponent<BossCharacterSpawn>() != null)
                {
                    hasMainBossThisWave = true;
                    break;
                }
            }
        }

        foreach (BossSpawnStruct structs in _bossSpawnWaves)
        {
            if (structs.spawnWaveCount > 0 && waveNumber % structs.spawnWaveCount == 0 && structs.bossSpawner != null)
            {
                MiddleBossCharacterSpawner spawner = structs.bossSpawner.GetComponent<MiddleBossCharacterSpawner>();
                if (spawner == null) continue;

                bool isMainBoss = spawner is BossCharacterSpawn;
                if (hasMainBossThisWave && !isMainBoss)
                {
                    continue;
                }

                spawner.SpawnBoss();
                SurvivalModeManager.Instance?.NotifyBossSpawnedServer(isMainBoss, spawner.LastSpawnedBoss);
            }
        }
    }
    public override void ObjSetFalse()
    {
        if (_objList != null)
        {
            //敵を一旦全て無効化
            for (int i = 0; i < _objList.Count; i++)
            {
                if (_objList[i]._waveObj != null)
                {
                    _objList[i]._waveObj.gameObject.SetActive(false);
                }
            }
        }

    }
    private IEnumerator CallCreateTime()
    {
        yield return new WaitForSeconds(_enemySpawnInterval);
        _currentWaveCount++;
        _enemySpawnInterval = 0;
        foreach(ZombiModeSummonEnemy summon in  _summonEnemys)
        {
            _enemySpawnInterval += summon.EnemySpawnInterval;
        }
        if (_summonEnemys.Count > 0)
        {
            _enemySpawnInterval /= _summonEnemys.Count;
        }
        _counter.EnemyCount(0, (int)_difficulty, _waveType, _enemySpawnInterval);
        StartCoroutine(CallCreateTime());
        if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsServer)
        {
            yield break;
        }
        foreach (BossSpawnStruct structs in _bossSpawnWaves)
        {
            if (_currentWaveCount %structs.spawnWaveCount  == 0)
            {
                MiddleBossCharacterSpawner spawner = structs.bossSpawner.GetComponent<MiddleBossCharacterSpawner>();
                spawner.SpawnBoss();
            }
        }
    }

    public override bool IsEnd()
    {
        return false;
    }

    public override bool IsDelete()
    {
        // サバイバル／ゾンビモードは _objList が空（動的スポナーのみ）でも終了するまで Wave を破棄させない
        return _hasFinishedSurvival;
    }
}
