using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Netcode;
using UnityEngine;

public class EnemyCountAndCreateTime : NetworkBehaviour
{
    #region Serialize変数群

    [SerializeField, Header("敵一体倒すのに想定される最大時間")]
    private float _expectedClearTime = 10;

    [SerializeField, Header("プレイヤー一人当たりの制限時間の増量を抑制する値")]
    private float _modifyTimeForPlayers = 1.25f;

    [SerializeField, Header("被弾スコアを出す際に敵の数に掛ける数字")]
    private float _damageMultiplication = 0.3f;

    [SerializeField, Header("ボスを倒すのに想定される時間")]
    private float _bossExpectedTime = 50;

    [SerializeField,Header("中ボスを倒すのに想定される時間")]
    private float _mediumBossExpectedTime = 30;

    [SerializeField, Header("ボス戦の時は想定時間の何割以内にクリアすればSランクか")]
    private float _bossTimeSRankRatio = 0.3f;

    [SerializeField, Header("ボス戦の時は想定時間の何割以内にクリアすればAランクか")]
    private float _bossTimeARankRatio = 0.6f;

    [SerializeField, Header("何割以内にクリアすればSランクか")]
    private float _timeSRankRatio = 0.6f;

    [SerializeField, Header("何割以内にクリアすればAランクか")]
    private float _timeARankRatio = 0.9f;

    [SerializeField, Header("一回の被弾で減らす最低値")]
    private float _oneDamageDecExTime = 3;

    [SerializeField, Header("スコアデータを取得するスクリプト")]
    private ScoreData _scoreData = default;

    [SerializeField, Header("プレイヤーの被弾スクリプト")]
    private PlayerDamageKnockBack _playerDamage = default;

    [SerializeField, Header("サークルを描くスクリプト")]
    private RealTimeScoreCircle _realTimeCircle = default;

    #endregion

    #region 変数


    //一回の被弾でタイムから減らす値
    private float _damageDecValue = 0;

    //今回のウェーブの想定最大時間を代入
    private float _baseTime = 0;

    //今回のウェーブのSランク時間を代入
    private float _sRankTime = 0;

    //今回のウェーブのAランク時間を代入
    private float _aRankTime = 0;

    private bool _canCountTimer = false;

    private const int SRANK = 3;

    private const int ARANK = 2;

    private const int BRANK = 1;

    //時間のランクを入れる
    private int _timeRank = 0;

    private GameObject _player;

    private ZombiWave _zombiWave = default;
    #endregion

    #region ゲッター変数
    //そのウェーブの現在の経過時間
    private float _currentWaveTime = 0;
    public float CurrentWaveTime
    {
        get { return _currentWaveTime; }
    }

    #endregion

    #region 定数
    private readonly string PLAYER_TAG = "Player";
    private readonly string RANK_GAGE = "RankGage";
    #endregion


    public void EnemyCount(int count,int difficulty, Wave.WaveEnemyType type,float zombiModeSpawnInterval)
    {
        // ネットワーク接続中かつサーバーなら ClientRpc で全端末に同期
        if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening && IsServer)
        {
            if (!IsServer)
            {
                return;
            }
            if (!IsSpawned)
            {
                Debug.LogError("EnemyCountAndCreateTimeがSpawnされていません");
                return;
            }

            int serverPlayerCount = Mathf.Max(1, NetworkManager.Singleton.ConnectedClientsIds.Count);
            // Dedicated Server (IsServer && !IsClient) では ClientRpc が自端末で実行されないため、サーバー側もタイマーを初期化する
            if (!IsClient)
            {
                SetupTimerLocal(count, difficulty, type, zombiModeSpawnInterval, serverPlayerCount);
            }
            EnemyCountClientRpc(count, difficulty, type, zombiModeSpawnInterval, serverPlayerCount);

            return;
        }
        // オフライン / ソロプレイ時は直接ローカルで実行
        SetupTimerLocal(count, difficulty, type, zombiModeSpawnInterval, 1);
    }

    [ClientRpc]
    private void EnemyCountClientRpc(int count, int difficulty, Wave.WaveEnemyType type, float zombiModeSpawnInterval, int playerCount)
    {
        SetupTimerLocal(count, difficulty, type, zombiModeSpawnInterval, playerCount);
    }

    private void SetupTimerLocal(int count, int difficulty, Wave.WaveEnemyType type, float zombiModeSpawnInterval, int playerCount = 1)
    {
        _currentWaveTime = 0f;
        _canCountTimer = false;

        int curPlayerCount = Mathf.Max(1, playerCount);
        float modifyValue = curPlayerCount * _modifyTimeForPlayers;
        switch (type)
        {
            case Wave.WaveEnemyType.Normal:
                _baseTime = count * _expectedClearTime * modifyValue;
                _sRankTime = _baseTime * _timeSRankRatio;
                _aRankTime = _baseTime * _timeARankRatio;
                StartCoroutine(TimerFlagStart(false));
                break;

            case Wave.WaveEnemyType.Boss:
                _baseTime = count * _bossExpectedTime * modifyValue;
                _sRankTime = _baseTime * _bossTimeSRankRatio;
                _aRankTime = _baseTime * _bossTimeARankRatio;
                StartCoroutine(TimerFlagStart(true));
                break;

            case Wave.WaveEnemyType.MediumBoss:
                _baseTime = count * _mediumBossExpectedTime * modifyValue;
                _sRankTime = _baseTime * _bossTimeSRankRatio;
                _aRankTime = _baseTime * _bossTimeARankRatio;
                StartCoroutine(TimerFlagStart(false));
                break;

            case Wave.WaveEnemyType.Survival:
                _baseTime = zombiModeSpawnInterval;
                StartCoroutine(TimerFlagStart(false));

                break;
        }

        if (_realTimeCircle != null)
        {
            if (type == Wave.WaveEnemyType.Survival)
            {
                _realTimeCircle.SetTimerOnSurvivalMode(_baseTime);
            }
            else
            {
                _damageDecValue = _oneDamageDecExTime * difficulty;

                _realTimeCircle.SetValue(_sRankTime, _aRankTime, difficulty, _damageDecValue);
            }
            _realTimeCircle.StartTimer();
        }
        else if (type != Wave.WaveEnemyType.Survival)
        {
            _damageDecValue = _oneDamageDecExTime * difficulty;
        }
    }
    private IEnumerator TimerFlagStart(bool isBossWave)
    {
        yield return new WaitForSeconds(1);
        //if (!isBossWave)
        //{
            _canCountTimer = true;
        //}

    }

    public void TakeDamage()
    {
        _currentWaveTime += _damageDecValue;

        if (_realTimeCircle != null)
        {
            _realTimeCircle.Trenble();
        }

    }


    private void FixedUpdate()
    {
        //FindPlayerAndTimerStart();
        if (_canCountTimer)
        {
            _currentWaveTime += Time.fixedDeltaTime;
        }
    }

    public void TimerStart()
    {
        _canCountTimer = true;
    }

    public void TimerStop()
    {
        _canCountTimer = false;
    }

    public void Calculator()
    {
        // サーバーのみがスコア計算を実行（WaveScorer は NetworkObject を持たないため NetworkManager.Singleton.IsServer で判定）
        if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening && !NetworkManager.Singleton.IsServer)
        {
            return;
        }
        // --- プレイヤーを安全に自動取得する処理を追加 ---
        if (_playerDamage == null)
        {
            // シーン内のすべてのプレイヤーオブジェクトを探す
            GameObject[] players = GameObject.FindGameObjectsWithTag(PLAYER_TAG);
            foreach (GameObject p in players)
            {
                NetworkObject netObj = p.GetComponent<Unity.Netcode.NetworkObject>();
                // 自分が操作しているローカルプレイヤーのコンポーネントを取得
                if (netObj != null && netObj.IsLocalPlayer)
                {
                    _playerDamage = p.GetComponent<PlayerDamageKnockBack>();
                    break;
                }
            }
        }

        bool isDedicatedServer = NetworkManager.Singleton != null &&
                                 NetworkManager.Singleton.IsListening &&
                                 NetworkManager.Singleton.IsServer &&
                                 !NetworkManager.Singleton.IsClient;

        // 保険のガード：Dedicated Server にはローカルプレイヤーが存在しないため _playerDamage が null でも計算を続行する
        if (_playerDamage == null && !isDedicatedServer)
        {
            Debug.LogWarning("現在のシーンに操作可能なローカルプレイヤー(PlayerDamageKnockBack)が見つからないため、スコア計算をスキップしました。");
            _currentWaveTime = 0;
            return;
        }
        if (_scoreData == null)
        {
            Debug.LogError("ScoreData スクリプトへの参照がありません。インスペクターを確認してください。");
            _currentWaveTime = 0;
            return;
        }
        if (_currentWaveTime <= _sRankTime)
        {
            _timeRank = SRANK;
        }
        else if (_currentWaveTime <= _aRankTime)
        {
            _timeRank = ARANK;
        }
        else
        {
            _timeRank = BRANK;
        }

        WaveManager waveManager = FindAnyObjectByType<WaveManager>();
        if (waveManager != null)
        {
            int damageCount = _scoreData.DamageTakenCount;
            // Dedicated Server では ClientRpc が自端末で実行されないため、サーバー側の ScoreData にも反映して最終同期に備える
            if (isDedicatedServer)
            {
                _scoreData.SetScore(_timeRank, damageCount, _currentWaveTime);
            }
            waveManager.SyncScoreClientRpc(_timeRank, damageCount, _currentWaveTime);
        }
        //_scoreData.SetScore(_timeRank, _playerDamage.DamageCount, _initWaveTime);
        if (_playerDamage != null)
        {
            _playerDamage.ResetDamageCount();
        }


        _currentWaveTime = 0;

    }

}
