using System;
using System.Collections;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// MP_SurvivalMode シーンに直接配置し、サバイバルモード固有のルール（体力制・敵攻撃力・全滅終了・下部HP HUD）を管理するクラス。
/// 通常モードのシーン（MP_GameScene）には配置しないため、シーン単位で完全に分離される。
/// </summary>
public class SurvivalModeManager : MonoBehaviour
{
    public static SurvivalModeManager Instance { get; private set; }

    private const float AllDeadTransitionDelaySeconds = 1.5f;

    [Header("サバイバル基本ルール")]
    [Tooltip("プレイヤーの体力（HP）制を有効にするか")]
    [SerializeField] private bool _enablePlayerHealth = true;

    [Tooltip("各プレイヤーの最大体力")]
    [Min(1)] [SerializeField] private int _maxPlayerHealth = 100;

    [Tooltip("全プレイヤーの体力が 0 になったら終了するか")]
    [SerializeField] private bool _endOnAllPlayersDead = true;

    [Tooltip("制限時間（秒）。0 以下の場合は制限時間なし（全滅するまで継続）")]
    [Min(0f)] [SerializeField] private float _timeLimitSeconds = 0f;

    [Header("敵の種類・攻撃ごとのデフォルト攻撃力")]
    [SerializeField] private SurvivalDamageTable _damageTable = SurvivalDamageTable.Default;

    [Header("シーン内参照")]
    [Tooltip("シーン内の WaveManager（ZombiModeSequence を再生）")]
    [SerializeField] private WaveManager _waveManager;

    [Tooltip("シーン内の画面下部マルチプレイヤーHP HUD（最大8人分）")]
    [SerializeField] private SurvivalPlayerHudUI _playerHudUI;

    private bool _isGameActive;
    private bool _hasTriggeredAllDeadEnd;
    private Coroutine _endCoroutine;

    public bool EnablePlayerHealth => _enablePlayerHealth;
    public int MaxPlayerHealth => Mathf.Max(1, _maxPlayerHealth);
    public bool EndOnAllPlayersDead => _endOnAllPlayersDead;
    public float TimeLimitSeconds => _timeLimitSeconds;
    public SurvivalDamageTable DamageTable => _damageTable;

    public ZombiWave ActiveSurvivalWave =>
        _waveManager != null && _waveManager.CurrentStageInstance != null
            ? _waveManager.CurrentStageInstance.StageWave as ZombiWave
            : FindAnyObjectByType<ZombiWave>();

    public event Action<SurvivalModeManager> OnSurvivalStarted;
    public event Action<SurvivalModeManager> OnAllPlayersDead;

    private void Awake()
    {
        if (Instance == null)
        {
            Instance = this;
        }
        else if (Instance != this)
        {
            Destroy(gameObject);
            return;
        }

        if (_waveManager == null)
        {
            _waveManager = FindAnyObjectByType<WaveManager>();
        }

        ApplyScoreDataSurvivalFlag(true);

        // 開始ムービー中は下部HP HUDを非表示にし、ゲームプレイ開始時に表示する
        if (_playerHudUI != null)
        {
            _playerHudUI.gameObject.SetActive(false);
        }
    }

    private void OnEnable()
    {
        PlayerDamageKnockBack.OnAnySurvivalPlayerDied -= HandleAnyPlayerDied;
        PlayerDamageKnockBack.OnAnySurvivalPlayerDied += HandleAnyPlayerDied;
        PlayerDamageKnockBack.OnActivePlayersChanged -= HandleActivePlayersChanged;
        PlayerDamageKnockBack.OnActivePlayersChanged += HandleActivePlayersChanged;
    }

    private void OnDisable()
    {
        PlayerDamageKnockBack.OnAnySurvivalPlayerDied -= HandleAnyPlayerDied;
        PlayerDamageKnockBack.OnActivePlayersChanged -= HandleActivePlayersChanged;
    }

    private void OnDestroy()
    {
        PlayerDamageKnockBack.OnAnySurvivalPlayerDied -= HandleAnyPlayerDied;
        PlayerDamageKnockBack.OnActivePlayersChanged -= HandleActivePlayersChanged;

        if (_endCoroutine != null)
        {
            StopCoroutine(_endCoroutine);
            _endCoroutine = null;
        }

        if (Instance == this)
        {
            Instance = null;
        }
    }

    /// <summary>
    /// MP_GameManager から開始ムービー終了時にサーバー側で呼ばれる。
    /// </summary>
    public void OnGameplayStartServer()
    {
        ApplyScoreDataSurvivalFlag(true);
        _isGameActive = true;
        _hasTriggeredAllDeadEnd = false;

        if (_enablePlayerHealth)
        {
            var players = PlayerDamageKnockBack.ActivePlayers;
            for (int i = 0; i < players.Count; i++)
            {
                if (players[i] != null)
                {
                    players[i].InitializeSurvivalHealthServer(MaxPlayerHealth);
                }
            }
        }
    }

    /// <summary>
    /// MP_GameManager から開始ムービー終了時に全端末で呼ばれる。
    /// </summary>
    public void OnGameplayStartClient()
    {
        ApplyScoreDataSurvivalFlag(true);
        _isGameActive = true;

        if (_enablePlayerHealth && _playerHudUI != null)
        {
            _playerHudUI.gameObject.SetActive(true);
            _playerHudUI.RefreshAllCards();
        }

        OnSurvivalStarted?.Invoke(this);
    }

    private void HandleAnyPlayerDied(PlayerDamageKnockBack deadPlayer)
    {
        EvaluateAllPlayersDeadOnServer();
    }

    private void HandleActivePlayersChanged()
    {
        EvaluateAllPlayersDeadOnServer();
    }

    private void EvaluateAllPlayersDeadOnServer()
    {
        if (!_isGameActive || _hasTriggeredAllDeadEnd) return;
        if (!_enablePlayerHealth || !_endOnAllPlayersDead) return;

        bool isServerAuthority = NetworkManager.Singleton == null ||
                                 !NetworkManager.Singleton.IsListening ||
                                 NetworkManager.Singleton.IsServer;
        if (!isServerAuthority) return;

        var players = PlayerDamageKnockBack.ActivePlayers;
        int validCount = 0;
        int aliveCount = 0;

        for (int i = 0; i < players.Count; i++)
        {
            var p = players[i];
            if (p == null) continue;
            validCount++;
            if (!p.IsSurvivalDead)
            {
                aliveCount++;
            }
        }

        if (validCount > 0 && aliveCount == 0)
        {
            _hasTriggeredAllDeadEnd = true;
            Debug.Log("[SurvivalModeManager] 全プレイヤーの体力が 0 になりました。サバイバルモードを終了します。");
            OnAllPlayersDead?.Invoke(this);

            if (_endCoroutine != null)
            {
                StopCoroutine(_endCoroutine);
            }
            _endCoroutine = StartCoroutine(FinishAfterDelayRoutine());
        }
    }

    private IEnumerator FinishAfterDelayRoutine()
    {
        yield return new WaitForSecondsRealtime(AllDeadTransitionDelaySeconds);
        _endCoroutine = null;

        var zombiWave = ActiveSurvivalWave;
        if (zombiWave != null)
        {
            zombiWave.FinishSurvivalMode();
        }
        else
        {
            var transition = FindAnyObjectByType<SceneTransitionManager>();
            transition?.StartSceneTransition();
        }
    }

    private static void ApplyScoreDataSurvivalFlag(bool isSurvivalMode)
    {
        if (ScoreData._scoreData != null)
        {
            ScoreData._scoreData.SetZombiMode(isSurvivalMode);
            return;
        }

        var scoreData = FindAnyObjectByType<ScoreData>();
        if (scoreData != null)
        {
            scoreData.SetZombiMode(isSurvivalMode);
        }
    }
}
