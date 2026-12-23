using System;
using System.Collections;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// MP_SurvivalMode シーンに直接配置し、サバイバルモード全体の進行を統括するコーディネーター。
/// 各責務（プレイヤー状態・蘇生・経験値・回復オーブ）は専用クラスへ分離して委譲する。
/// </summary>
public class SurvivalModeManager : MonoBehaviour
{
    public static SurvivalModeManager Instance { get; private set; }

    private const string BestWavePrefsKey = "SurvivalBestWave";
    private const string SyncStateMsg = "SurvivalSyncState";
    private const string SyncPlayersMsg = "SurvivalSyncPlayers";
    private const string PlayerRevivedMsg = "SurvivalPlayerRevived";
    private const string ReportHitMsg = "SurvivalReportHit";
    private const string RequestUpgradeMsg = "SurvivalRequestUpgrade";
    private const string LevelUpMsg = "SurvivalLevelUp";
    private const string OrbSpawnMsg = "SurvivalOrbSpawn";
    private const string OrbCollectMsg = "SurvivalOrbCollect";
    private const string ExpSoulSpawnMsg = "SurvivalExpSoulSpawn";
    private const string ExpSoulCollectMsg = "SurvivalExpSoulCollect";
    private const string BannerMsg = "SurvivalBanner";
    private const string SwitchBgmMsg = "SurvivalSwitchBgm";
    private const string PlaySurvivalSeMsg = "SurvivalPlaySe";
    private const string LiveActionMsg = "SurvivalLiveAction";
    private const string ReportUltimateMsg = "SurvivalReportUltimate";
    private const string ShowResultMsg = "SurvivalShowResult";
    private const string WorldEventMsg = "SurvivalWorldEvent";
    private const string BonusUpgradeMsg = "SurvivalBonusUpgrade";
    private const string RequestRerollMsg = "SurvivalRequestReroll";
    private const string SkillVfxMsg = "SurvivalSkillVfx";
    private const string SkillCooldownMsg = "SurvivalSkillCooldown";
    private const string ReportShotMsg = "SurvivalReportShot";
    private const string ReportOverHeatMsg = "SurvivalReportOverHeat";
    private const string HeatVentCoolDownMsg = "SurvivalHeatVentCoolDown";
    private const float AllDeadTransitionDelaySeconds = 4.5f;

    public enum SkillVfxKind : byte
    {
        Explosion = 0,
        ThunderStrike = 1,
        ChainSpark = 2,
        BackBlast = 3,
        HeatVent = 4,
        VioletThunderStrike = 5,
        GoldenChainSpark = 6,
        CrimsonNova = 7,
        ZeroShockwave = 8,
        HealPulse = 9,
        FlameBurn = 10,
        FrostChill = 11,
    }

    private enum SurvivalSeKind : byte
    {
        Knockdown = 0,
        Death = 1,
        AllDead = 2,
        LevelUp = 3,
    }

    private readonly struct PendingUpgradePrompt
    {
        public readonly int DisplayLevel;
        public readonly SurvivalUpgradeRarity MinRarity;
        public readonly bool BossChestOnly;

        public PendingUpgradePrompt(int displayLevel, SurvivalUpgradeRarity minRarity, bool bossChestOnly = false)
        {
            DisplayLevel = displayLevel;
            MinRarity = minRarity;
            BossChestOnly = bossChestOnly;
        }
    }

    [Header("サバイバル基本ルール")]
    [Tooltip("プレイヤーの体力（HP）制を有効にするか")]
    [SerializeField] private bool _enablePlayerHealth = true;

    [Tooltip("各プレイヤーの最大体力")]
    [Min(1)] [SerializeField] private int _maxPlayerHealth = 100;

    [Tooltip("全プレイヤーの体力が 0 になったら終了するか")]
    [SerializeField] private bool _endOnAllPlayersDead = true;

    [Tooltip("制限時間（秒）。0 以下の場合は制限時間なし（全滅するまで継続）")]
    [Min(0f)] [SerializeField] private float _timeLimitSeconds = 0f;

    [Header("ダウン・蘇生ルール")]
    [SerializeField] private bool _enableReviveSystem = true;
    [Min(1f)] [SerializeField] private float _reviveRadius = 2.6f;
    [Min(0.5f)] [SerializeField] private float _reviveDurationSeconds = 2.5f;
    [Min(5f)] [SerializeField] private float _bleedoutSeconds = 20f;

    [Header("ウェーブ進行・敵テーブル設定（ScriptableObject）")]
    [Tooltip("割り当てるとポップ間隔・ティアごとの敵種類・強さ倍率をこの設定アセットから制御する")]
    [SerializeField] private SurvivalWaveConfig _waveConfig;

    [Header("レベルアップ強化カタログ（ScriptableObject）")]
    [Tooltip("Inspector でアップグレード項目を追加・調整するとランダム3択に自動反映される")]
    [SerializeField] private SurvivalUpgradeCatalogConfig _upgradeCatalog;
    [Tooltip("各プレイヤーの初期リロール（引き直し）トークン数")]
    [Min(0)] [SerializeField] private int _initialRerollTokens = 2;

    [Header("突発ワールドイベント設定（ScriptableObject）")]
    [Tooltip("割り当てると協力・競争・奪い合いイベントが設定間隔で発生する")]
    [SerializeField] private SurvivalEventCatalogConfig _eventCatalog;
    [Tooltip("通常ウェーブ上限とは別枠で同時に存在できるイベント敵の最大数")]
    [Min(2)] [SerializeField] private int _maxEventAliveEnemies = 16;

    [Header("敵ポップ制御・スケーリング（WaveConfig 未割り当て時のフォールバック）")]
    [Tooltip("フィールド上に同時に存在できる敵の上限数")]
    [Min(5)] [SerializeField] private int _maxAliveEnemies = 35;

    [Tooltip("1回のポップで出現する敵の最大数")]
    [Min(1)] [SerializeField] private int _maxEnemiesPerPop = 12;

    [Tooltip("敵が湧く範囲の最大半径")]
    [Min(4)] [SerializeField] private int _maxSpawnRadius = 12;

    [Tooltip("敵ポップ間隔の最小値（秒）")]
    [Min(1f)] [SerializeField] private float _minPopIntervalSeconds = 4.0f;

    [Range(0f, 1f)] [SerializeField] private float _enemyHpScalingPerWave = 0.15f;
    [Range(0f, 1f)] [SerializeField] private float _enemyDamageScalingPerWave = 0.10f;

    [Header("経験値・レベルアップ強化")]
    [Min(1)] [SerializeField] private int _baseExpToNextLevel = 5;
    [Min(0)] [SerializeField] private int _expIncreasePerLevel = 3;
    [Min(1)] [SerializeField] private int _expNormalEnemy = 1;
    [Min(1)] [SerializeField] private int _expMiddleBoss = 5;
    [Min(1)] [SerializeField] private int _expBoss = 12;
    [Min(0)] [SerializeField] private int _levelUpHealAmount = 15;

    [Header("経験値ソウルドロップ")]
    [Tooltip("経験値ソウルを取得して吸い寄せアニメーションを開始する距離")]
    [Min(0.5f)] [SerializeField] private float _expSoulMagnetRadius = 2.2f;
    [Tooltip("取得後にプレイヤーへ吸い寄せられるアニメーションの基本速度")]
    [Min(1f)] [SerializeField] private float _expSoulMagnetSpeed = 6.5f;
    [Tooltip("吸い寄せアニメーション中にプレイヤーへ到達して消滅する距離")]
    [Min(0.2f)] [SerializeField] private float _expSoulPickupRadius = 0.75f;
    [Tooltip("経験値ソウルが消滅するまでの時間（秒）")]
    [Min(2f)] [SerializeField] private float _expSoulLifetimeSeconds = 12.0f;
    [Tooltip("未指定の場合は自動で光るソウル画像を生成する")]
    [SerializeField] private Sprite _expSoulSprite;

    [Header("回復オーブ")]
    [Range(0f, 1f)] [SerializeField] private float _normalEnemyOrbChance = 0.15f;
    [Min(1)] [SerializeField] private int _healOrbAmount = 20;
    [Min(0.5f)] [SerializeField] private float _healOrbPickupRadius = 1.5f;

    [Header("敵の種類・攻撃ごとのデフォルト攻撃力")]
    [SerializeField] private SurvivalDamageTable _damageTable = SurvivalDamageTable.Default;

    [Header("BGM設定（BGMManager のプレイリスト番号）")]
    [SerializeField] private int _normalBgmIndex = 0;
    [SerializeField] private int _bossBgmIndex = 1;
    [SerializeField] private int _finalBossBgmIndex = 2;

    [Header("サバイバル専用SE設定")]
    [SerializeField] private AudioClip _knockdownSe;
    [SerializeField] private AudioClip _deathSe;
    [SerializeField] private AudioClip _allDeadSe;
    [SerializeField] private AudioClip _levelUpSe;
    [Range(0f, 1.5f)] [SerializeField] private float _survivalSeVolume = 1.0f;

    [Header("シーン内参照")]
    [SerializeField] private WaveManager _waveManager;
    [SerializeField] private SurvivalPlayerHudUI _playerHudUI;
    [SerializeField] private SurvivalWaveHudUI _waveHudUI;
    [SerializeField] private SurvivalUpgradePanelUI _upgradePanelUI;
    [SerializeField] private SurvivalResultOverlayUI _resultOverlayUI;
    [SerializeField] private SurvivalLiveActionFeedUI _liveActionFeedUI;

    private readonly Dictionary<ulong, SurvivalPlayerState> _playerStates = new Dictionary<ulong, SurvivalPlayerState>();
    private readonly Dictionary<ulong, int> _pendingUpgradeGrants = new Dictionary<ulong, int>();
    private readonly Dictionary<ulong, float> _lastShotReportTimeByClient = new Dictionary<ulong, float>();
    private readonly Dictionary<ulong, float> _lastOverHeatReportTimeByClient = new Dictionary<ulong, float>();
    private readonly Dictionary<ulong, float> _lastUltimateReportTimeByClient = new Dictionary<ulong, float>();
    private static PlayTheBombEffect s_cachedBombEffect;
    private static SEManager s_cachedSeManager;
    private readonly SurvivalReviveSystem _reviveSystem = new SurvivalReviveSystem();
    private readonly SurvivalHealOrbSystem _healOrbSystem = new SurvivalHealOrbSystem();
    private readonly SurvivalExpSoulSystem _expSoulSystem = new SurvivalExpSoulSystem();
    private readonly SurvivalCombatEventBus _combatEventBus = new SurvivalCombatEventBus();
    private readonly SurvivalArenaLocator _arenaLocator = new SurvivalArenaLocator();
    private readonly SurvivalEnemySpawnerService _enemySpawnerService = new SurvivalEnemySpawnerService();
    private readonly SurvivalEventDirector _eventDirector = new SurvivalEventDirector();
    private SurvivalExperienceSystem _experienceSystem;
    private SurvivalEventContext _eventContext;

    private bool _isGameActive;
    private bool _hasTriggeredAllDeadEnd;
    private bool _hasInitialWavePopped;
    private Coroutine _endCoroutine;

    private int _currentWaveNumber = 1;
    private int _bestWaveNumber = 1;
    private float _matchStartUnscaledTime = 0f;
    private float _popRemainingSeconds = 5f;
    private float _popIntervalSeconds = 5f;
    private bool _isSpawnerPaused;
    private bool _isWaitingForStartBanner;
    private float _startBannerDelayRemaining;
    private bool _isWaitingForClearAll;
    private int _aliveEnemyCount;
    private float _lastSyncSendTime;
    private float _lastPlayerSyncSendTime;
    private bool _playerStatesDirty;

    // 経験値ソウルのスポーン・回収通知を1フレーム分まとめて1パケットで送るためのバッファ
    private struct PendingSoulSpawnMsg
    {
        public int SoulId;
        public Vector3 Pos;
        public int ExpValue;
    }

    private struct PendingSoulCollectMsg
    {
        public int SoulId;
        public ulong CollectorClientId;
    }

    private const int MaxSoulsPerBatchPacket = 32;
    private const int MaxSkillVfxPerBatchFrame = 10;

    private struct PendingSkillVfxMsg
    {
        public byte Kind;
        public Vector3 PosA;
        public Vector3 PosB;
        public float Radius;
        public ulong SubjectClientId;
        public float ExtraParam;
    }

    private readonly List<PendingSoulSpawnMsg> _pendingSoulSpawns = new List<PendingSoulSpawnMsg>(32);
    private readonly List<PendingSoulCollectMsg> _pendingSoulCollects = new List<PendingSoulCollectMsg>(32);
    private readonly List<PendingSkillVfxMsg> _pendingSkillVfx = new List<PendingSkillVfxMsg>(16);
    private readonly Queue<PendingUpgradePrompt> _pendingLevelUpChoices = new Queue<PendingUpgradePrompt>();
    private readonly Dictionary<int, int> _localUpgradeStacks = new Dictionary<int, int>();
    private readonly List<GameObject> _activeTrackedBosses = new List<GameObject>();
    private GameObject _activeFinalBoss;
    private bool _hasSpawnedFinalBoss;
    private bool _isPlayingBossBgm;
    private bool _isPlayingFinalBossBgm;
    private float _lastLevelUpSeTime = -10f;
    private bool _debugGodMode;
    public bool IsDebugGodMode => _debugGodMode;
    private BGMControl_Ver2 _bgmControl;
    private bool _messagingRegistered;

    public bool EnablePlayerHealth => _enablePlayerHealth;
    public int MaxPlayerHealth => Mathf.Max(1, _maxPlayerHealth);
    public bool EndOnAllPlayersDead => _endOnAllPlayersDead;
    public float TimeLimitSeconds => _timeLimitSeconds;
    public SurvivalDamageTable DamageTable => _damageTable;

    public bool EnableReviveSystem => _enableReviveSystem;
    public float ReviveRadius => _reviveRadius;
    public float ReviveDurationSeconds => _reviveDurationSeconds;
    public float BleedoutSeconds => _bleedoutSeconds;

    public SurvivalWaveConfig WaveConfig => _waveConfig;
    public SurvivalUpgradeCatalogConfig UpgradeCatalog => _upgradeCatalog;
    public SurvivalEventCatalogConfig EventCatalog => _eventCatalog;
    public SurvivalCombatEventBus CombatEventBus => _combatEventBus;
    public SurvivalArenaLocator ArenaLocator => _arenaLocator;
    public SurvivalEnemySpawnerService EnemySpawnerService => _enemySpawnerService;
    public SurvivalEventDirector EventDirector => _eventDirector;
    public event Action<SurvivalWorldEventSnapshot> OnWorldEventSnapshotUpdated;
    public int ActivePlayerCount
    {
        get
        {
            int count = SurvivalPlayerAgent.ActiveAgents.Count;
            if (count <= 0) count = _playerStates.Count;
            if (count <= 0 && NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening)
            {
                count = NetworkManager.Singleton.ConnectedClientsList.Count;
            }
            return Mathf.Max(1, count);
        }
    }

    public SurvivalPlayerCountScaling CurrentPlayerCountScaling => _waveConfig != null
        ? _waveConfig.GetPlayerCountScaling(ActivePlayerCount)
        : SurvivalWaveConfig.GetDefaultPlayerCountScaling(ActivePlayerCount);

    public int SpecialEnemyCapBonus => CurrentPlayerCountScaling.SpecialEnemyCapBonus;

    public int ScaledBaseExpToNextLevel => Mathf.Max(1, Mathf.RoundToInt(_baseExpToNextLevel * CurrentPlayerCountScaling.ExpRequiredMultiplier));
    public int ScaledExpIncreasePerLevel => Mathf.Max(0, Mathf.RoundToInt(_expIncreasePerLevel * CurrentPlayerCountScaling.ExpRequiredMultiplier));

    public int MaxAliveEnemies
    {
        get
        {
            int baseMax = _waveConfig != null ? CurrentResolvedTier.MaxAliveEnemies : _maxAliveEnemies;
            int hardCap = _waveConfig != null ? _waveConfig.HardMaxAliveEnemies : 55;
            return Mathf.Clamp(Mathf.RoundToInt(baseMax * CurrentPlayerCountScaling.EnemyCountMultiplier), 4, hardCap);
        }
    }

    public int MaxEnemiesPerPop
    {
        get
        {
            int basePerPop = _waveConfig != null ? CurrentResolvedTier.MaxEnemiesPerPop : _maxEnemiesPerPop;
            return Mathf.Max(1, Mathf.RoundToInt(basePerPop * CurrentPlayerCountScaling.EnemyCountMultiplier));
        }
    }
    public int MaxSpawnRadius => _waveConfig != null ? CurrentResolvedTier.SpawnRadius : _maxSpawnRadius;
    public float MinPopIntervalSeconds => _minPopIntervalSeconds;

    public int CurrentWaveNumber => _currentWaveNumber;
    public int BestWaveNumber => _bestWaveNumber;
    public bool IsSpawnerPaused => _isSpawnerPaused;
    public bool IsGameActive => _isGameActive && !_hasTriggeredAllDeadEnd;
    public bool EnableFinalWaveClear => _waveConfig != null && _waveConfig.EnableFinalWaveClear;
    public int FinalBossWaveNumber => _waveConfig != null ? _waveConfig.FinalBossWaveNumber : 60;
    public float FinalBossHpMultiplier => _waveConfig != null ? _waveConfig.FinalBossHpMultiplier : 1.65f;
    public bool HasSpawnedFinalBoss => _hasSpawnedFinalBoss;
    public bool IsFinalBossWave(int waveNumber) => EnableFinalWaveClear && waveNumber >= FinalBossWaveNumber;

    public SurvivalPlayerState GetLocalPlayerState()
    {
        ulong localId = NetworkManager.Singleton != null ? NetworkManager.Singleton.LocalClientId : 0;
        return GetPlayerState(localId);
    }
    public bool IsWaitingForStartBanner => _isWaitingForStartBanner;
    public int CurrentTierLevel => _waveConfig != null
        ? _waveConfig.EvaluateForPopCount(Mathf.Max(0, _currentWaveNumber - 1)).TierLevel
        : (Mathf.Max(0, _currentWaveNumber - 1) / 5) + 1;

    public SurvivalResolvedTier CurrentResolvedTier => _waveConfig != null
        ? _waveConfig.EvaluateForPopCount(Mathf.Max(0, _currentWaveNumber - 1))
        : new SurvivalResolvedTier
        {
            TierLevel = CurrentTierLevel,
            TierName = $"TIER {CurrentTierLevel}",
            PopIntervalSeconds = Mathf.Max(_minPopIntervalSeconds, 5f),
            MaxEnemiesPerPop = _maxEnemiesPerPop,
            MaxAliveEnemies = _maxAliveEnemies,
            SpawnRadius = _maxSpawnRadius,
            EnemyHpMultiplier = 1f + Mathf.Max(0, _currentWaveNumber - 1) * _enemyHpScalingPerWave,
            EnemyDamageMultiplier = 1f + Mathf.Max(0, _currentWaveNumber - 1) * _enemyDamageScalingPerWave,
            EnemyTable = null,
        };
    public int CurrentLevel
    {
        get
        {
            var localAgent = SurvivalPlayerAgent.FindLocalAgent();
            var st = localAgent != null ? GetPlayerState(localAgent.OwnerClientId) : null;
            return st?.Level ?? 1;
        }
    }

    public int CurrentExp
    {
        get
        {
            var localAgent = SurvivalPlayerAgent.FindLocalAgent();
            var st = localAgent != null ? GetPlayerState(localAgent.OwnerClientId) : null;
            return st?.Exp ?? 0;
        }
    }

    public int ExpToNextLevel
    {
        get
        {
            var localAgent = SurvivalPlayerAgent.FindLocalAgent();
            var st = localAgent != null ? GetPlayerState(localAgent.OwnerClientId) : null;
            return st?.ExpToNextLevel ?? _baseExpToNextLevel;
        }
    }

    public ZombiWave ActiveSurvivalWave =>
        _waveManager != null && _waveManager.CurrentStageInstance != null
            ? _waveManager.CurrentStageInstance.StageWave as ZombiWave
            : FindAnyObjectByType<ZombiWave>();

    public event Action<SurvivalModeManager> OnSurvivalStarted;
    public event Action<SurvivalModeManager> OnAllPlayersDead;
    public event Action OnPlayerStatesChanged;
    public event Action<ulong, int, int> OnPlayerHealthChanged;

    private bool IsServerAuthority =>
        NetworkManager.Singleton == null ||
        !NetworkManager.Singleton.IsListening ||
        NetworkManager.Singleton.IsServer;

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

        _experienceSystem = new SurvivalExperienceSystem(
            _baseExpToNextLevel,
            _expIncreasePerLevel,
            _expNormalEnemy,
            _expMiddleBoss,
            _expBoss);

        _eventContext = new SurvivalEventContext(
            _arenaLocator,
            _enemySpawnerService,
            _combatEventBus,
            () => _currentWaveNumber,
            () => CurrentTierLevel,
            () => _maxEventAliveEnemies,
            GetPlayerState,
            GrantBonusExpToPlayerServer,
            ScatterBonusExpSoulsServer,
            GrantBonusUpgradeChoiceToPlayerServer,
            GrantTeamBonusUpgradeChoiceServer,
            HealAllPlayersFromEventServer,
            ShowBannerAllServer,
            PublishWorldEventSnapshotServer);

        _bestWaveNumber = Mathf.Max(1, PlayerPrefs.GetInt(BestWavePrefsKey, 1));
        ApplyScoreDataSurvivalFlag(true);

        if (_playerHudUI != null) _playerHudUI.gameObject.SetActive(false);
        if (_waveHudUI != null) _waveHudUI.gameObject.SetActive(false);
    }

    private void OnEnable()
    {
        SurvivalPlayerAgent.OnActiveAgentsChanged -= HandleActiveAgentsChanged;
        SurvivalPlayerAgent.OnActiveAgentsChanged += HandleActiveAgentsChanged;
        ZombiModeSummonEnemy.OnAnyPopped -= HandleEnemyPopped;
        ZombiModeSummonEnemy.OnAnyPopped += HandleEnemyPopped;
        SurvivalPlayerState.OnSkillCooldownTriggeredServer -= HandleSkillCooldownTriggeredServer;
        SurvivalPlayerState.OnSkillCooldownTriggeredServer += HandleSkillCooldownTriggeredServer;
        RegisterNetworkMessages();
    }

    private void OnDisable()
    {
        SurvivalPlayerAgent.OnActiveAgentsChanged -= HandleActiveAgentsChanged;
        ZombiModeSummonEnemy.OnAnyPopped -= HandleEnemyPopped;
        SurvivalPlayerState.OnSkillCooldownTriggeredServer -= HandleSkillCooldownTriggeredServer;
        UnregisterNetworkMessages();
    }

    private void OnDestroy()
    {
        SurvivalPlayerAgent.OnActiveAgentsChanged -= HandleActiveAgentsChanged;
        ZombiModeSummonEnemy.OnAnyPopped -= HandleEnemyPopped;
        SurvivalPlayerState.OnSkillCooldownTriggeredServer -= HandleSkillCooldownTriggeredServer;
        UnregisterNetworkMessages();

        if (_endCoroutine != null)
        {
            StopCoroutine(_endCoroutine);
            _endCoroutine = null;
        }

        // シーンアンロード中に OnDestroy からローカルビュー（SpriteRenderer 付き）を手動 Destroy すると
        // Unity 内部でデッドロックするため、参照クリアのみ行いオブジェクト破棄はシーンアンロードへ委ねる
        _healOrbSystem.ClearReferencesOnly();
        _expSoulSystem.ClearReferencesOnly();
        _eventDirector.ClearReferencesOnly();
        _combatEventBus.Reset();
        if (Instance == this)
        {
            Instance = null;
        }
    }

    /// <summary>
    /// シーン遷移直前に呼び出し、サバイバル固有の更新・イベント・ネットワーク受信・コルーチンを完全停止する
    /// </summary>
    public void PrepareForSceneTransition()
    {
        _isGameActive = false;
        _hasTriggeredAllDeadEnd = true;
        _isSpawnerPaused = true;

        if (_endCoroutine != null)
        {
            StopCoroutine(_endCoroutine);
            _endCoroutine = null;
        }
        StopAllCoroutines();

        SurvivalPlayerAgent.OnActiveAgentsChanged -= HandleActiveAgentsChanged;
        ZombiModeSummonEnemy.OnAnyPopped -= HandleEnemyPopped;
        SurvivalPlayerState.OnSkillCooldownTriggeredServer -= HandleSkillCooldownTriggeredServer;
        UnregisterNetworkMessages();

        _pendingSoulSpawns.Clear();
        _pendingSoulCollects.Clear();
        _pendingSkillVfx.Clear();
        _playerStates.Clear();
        _pendingUpgradeGrants.Clear();
        _lastShotReportTimeByClient.Clear();
        _lastOverHeatReportTimeByClient.Clear();
        _lastUltimateReportTimeByClient.Clear();
        _pendingLevelUpChoices.Clear();
        _liveActionFeedUI?.ClearAll();
        _healOrbSystem.ClearReferencesOnly();
        _expSoulSystem.ClearReferencesOnly();
        _eventDirector.ClearReferencesOnly();
        _combatEventBus.Reset();

        enabled = false;
    }

    #region プレイヤー状態クエリ・操作API
    public SurvivalPlayerState GetPlayerState(ulong clientId)
    {
        return _playerStates.TryGetValue(clientId, out var state) ? state : null;
    }

    public SurvivalPlayerState EnsurePlayerState(ulong clientId)
    {
        if (!_playerStates.TryGetValue(clientId, out var state))
        {
            state = new SurvivalPlayerState(clientId, MaxPlayerHealth, _bleedoutSeconds, ScaledBaseExpToNextLevel, _initialRerollTokens);
            _playerStates[clientId] = state;
        }
        return state;
    }

    public bool IsPlayerIncapacitated(ulong clientId)
    {
        return _playerStates.TryGetValue(clientId, out var state) && state.IsIncapacitated;
    }

    public int GetTotalTeamKills()
    {
        int total = 0;
        foreach (var kv in _playerStates)
        {
            total += kv.Value.Stats.Kills;
        }
        return total;
    }

    public float GetPlayerAttackMultiplier(GameObject attackerObject, EnemyType targetEnemyType = EnemyType.Normal)
    {
        if (attackerObject == null) return 1f;
        SurvivalPlayerState state = null;
        if (attackerObject.TryGetComponent<SurvivalPlayerAgent>(out var agent))
        {
            state = GetPlayerState(agent.OwnerClientId);
        }
        else if (attackerObject.TryGetComponent<NetworkObject>(out var netObj))
        {
            state = GetPlayerState(netObj.OwnerClientId);
        }
        if (state == null) return 1f;

        float mul = state.EffectiveAttackMultiplier;
        if (targetEnemyType == EnemyType.Normal)
        {
            mul *= Mathf.Max(0.1f, state.Upgrades.NormalEnemyDamageMultiplier);
        }
        else
        {
            mul *= Mathf.Max(0.1f, state.Upgrades.BossEnemyDamageMultiplier);
        }

        if (state.Upgrades.HasSmgMode)
        {
            mul *= 0.30f;
        }

        return mul;
    }

    public float GetPlayerKnockbackMultiplier(ulong clientId)
    {
        var state = GetPlayerState(clientId);
        return state != null ? Mathf.Max(0.1f, state.Upgrades.KnockbackMultiplier) : 1f;
    }

    public float GetLocalPlayerKnockbackMultiplier()
    {
        var localAgent = SurvivalPlayerAgent.FindLocalAgent();
        if (localAgent == null) return 1f;
        return GetPlayerKnockbackMultiplier(localAgent.OwnerClientId);
    }

    public void RecordPlayerKillServer(
        GameObject attackerObject,
        GameObject victimObject = null,
        Vector3 killPosition = default,
        EnemyType enemyType = default)
    {
        if (!IsServerAuthority || !_isGameActive || _hasTriggeredAllDeadEnd) return;

        ulong clientId = ulong.MaxValue;
        if (attackerObject != null)
        {
            if (attackerObject.TryGetComponent<SurvivalPlayerAgent>(out var agent))
            {
                clientId = agent.OwnerClientId;
            }
            else if (attackerObject.TryGetComponent<NetworkObject>(out var netObj))
            {
                clientId = netObj.OwnerClientId;
            }
        }

        if (clientId != ulong.MaxValue)
        {
            var state = EnsurePlayerState(clientId);
            state.Stats.Kills++;
            _playerStatesDirty = true;
        }

        Vector3 resolvedPos = victimObject != null ? victimObject.transform.position : killPosition;
        var killEv = new SurvivalKillEvent(clientId, attackerObject, victimObject, resolvedPos, enemyType);
        _combatEventBus.PublishEnemyKilledServer(in killEv, _upgradeCatalog, BuildUpgradeContextForPlayerServer);
    }

    public void NotifyPlayerShotFiredServer(
        ulong shooterClientId,
        Vector3 origin,
        Vector2 direction,
        float chargeRatio01,
        bool isFullCharge,
        bool isNoCharge = false,
        bool hasHitEnemy = false,
        Vector3 firstHitPosition = default)
    {
        if (!IsServerAuthority || !_isGameActive || _hasTriggeredAllDeadEnd) return;
        var shotEv = new SurvivalShotEvent(
            shooterClientId,
            origin,
            direction,
            chargeRatio01,
            isFullCharge,
            isNoCharge,
            hasHitEnemy,
            firstHitPosition);
        _combatEventBus.PublishShotFiredServer(in shotEv, _upgradeCatalog, BuildUpgradeContextForPlayerServer);
    }

    public void ReportLocalShotFired(
        Vector3 origin,
        Vector2 direction,
        float chargeRatio01,
        bool isFullCharge,
        bool isNoCharge,
        bool hasHitEnemy,
        Vector3 firstHitPosition)
    {
        if (!_isGameActive || _hasTriggeredAllDeadEnd) return;
        var localAgent = SurvivalPlayerAgent.FindLocalAgent();
        if (localAgent == null) return;

        // 射撃連動の強化カードを1枚も所持していない場合は通信を送らない
        var localState = GetPlayerState(localAgent.OwnerClientId);
        if (localState == null || localState.OwnedUpgradeStacks.Count == 0) return;

        if (IsServerAuthority)
        {
            NotifyPlayerShotFiredServer(
                localAgent.OwnerClientId,
                origin,
                direction,
                chargeRatio01,
                isFullCharge,
                isNoCharge,
                hasHitEnemy,
                firstHitPosition);
            return;
        }

        var nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsClient || nm.CustomMessagingManager == null) return;

        using var writer = new FastBufferWriter(48, Unity.Collections.Allocator.Temp);
        writer.WriteValueSafe(origin);
        writer.WriteValueSafe(direction);
        writer.WriteValueSafe(chargeRatio01);
        writer.WriteValueSafe(isFullCharge);
        writer.WriteValueSafe(isNoCharge);
        writer.WriteValueSafe(hasHitEnemy);
        writer.WriteValueSafe(firstHitPosition);
        nm.CustomMessagingManager.SendNamedMessage(ReportShotMsg, NetworkManager.ServerClientId, writer, NetworkDelivery.Unreliable);
    }

    public void ReportLocalOverHeat(Vector3 position)
    {
        if (!_isGameActive || _hasTriggeredAllDeadEnd) return;
        var localAgent = SurvivalPlayerAgent.FindLocalAgent();
        if (localAgent == null) return;

        var localState = GetPlayerState(localAgent.OwnerClientId);
        if (localState == null || localState.OwnedUpgradeStacks.Count == 0) return;

        if (IsServerAuthority)
        {
            var ev = new SurvivalOverHeatEvent(localAgent.OwnerClientId, position);
            _combatEventBus.PublishOverHeatServer(in ev, _upgradeCatalog, BuildUpgradeContextForPlayerServer);
            return;
        }

        var nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsClient || nm.CustomMessagingManager == null) return;

        using var writer = new FastBufferWriter(20, Unity.Collections.Allocator.Temp);
        writer.WriteValueSafe(position);
        nm.CustomMessagingManager.SendNamedMessage(ReportOverHeatMsg, NetworkManager.ServerClientId, writer, NetworkDelivery.ReliableSequenced);
    }

    /// <summary>
    /// PlayerDamageKnockBack から呼ばれる被弾通知。ダメージ計算とサーバー権威適用を行う。
    /// </summary>
    public void ReportPlayerHit(ulong clientId, GameObject collision, EnemyAttackType attackTypeHint)
    {
        if (!_enablePlayerHealth || !_isGameActive || _hasTriggeredAllDeadEnd) return;
        if (IsPlayerIncapacitated(clientId)) return;

        int baseDamage = SurvivalDamageResolver.ResolveDamage(collision, attackTypeHint, _damageTable);
        int damageAmount = Mathf.Max(1, Mathf.RoundToInt(baseDamage * GetEnemyDamageMultiplier()));

        if (IsServerAuthority)
        {
            ApplyPlayerDamageServer(clientId, damageAmount);
        }
        else
        {
            SendReportHitToServer(damageAmount);
        }
    }

    public float GetEnemyHpMultiplier(bool isBossOrMidBoss = false)
    {
        var scaling = CurrentPlayerCountScaling;
        float playerScale = isBossOrMidBoss ? scaling.BossHpMultiplier : scaling.MobHpMultiplier;

        if (_waveConfig != null)
        {
            return CurrentResolvedTier.EnemyHpMultiplier * playerScale;
        }

        float waveMul = 1f + Mathf.Max(0, _currentWaveNumber - 1) * _enemyHpScalingPerWave;
        return waveMul * playerScale;
    }

    public float GetEnemyDamageMultiplier()
    {
        if (_waveConfig != null)
        {
            return CurrentResolvedTier.EnemyDamageMultiplier;
        }
        return 1f + Mathf.Max(0, _currentWaveNumber - 1) * _enemyDamageScalingPerWave;
    }
    #endregion

    #region ゲーム開始・フレーム更新
    /// <summary>
    /// MP_GameManager から開始ムービー終了時にサーバー側で呼ばれる。
    /// </summary>
    public void OnGameplayStartServer()
    {
        RegisterNetworkMessages();
        ApplyScoreDataSurvivalFlag(true);
        _isGameActive = true;
        _hasTriggeredAllDeadEnd = false;
        _hasInitialWavePopped = false;
        _currentWaveNumber = 1;
        _matchStartUnscaledTime = Time.unscaledTime;
        SurvivalResultSnapshot.Clear();
        _experienceSystem.Reset();
        _playerStates.Clear();
        _pendingUpgradeGrants.Clear();
        _lastShotReportTimeByClient.Clear();
        _lastOverHeatReportTimeByClient.Clear();
        _lastUltimateReportTimeByClient.Clear();
        _pendingLevelUpChoices.Clear();
        _liveActionFeedUI?.ClearAll();
        _localUpgradeStacks.Clear();
        _activeTrackedBosses.Clear();
        _activeFinalBoss = null;
        _hasSpawnedFinalBoss = false;
        _isPlayingBossBgm = false;
        _isPlayingFinalBossBgm = false;
        _healOrbSystem.ResetServer();
        _expSoulSystem.ResetServer();
        _expSoulSystem.ClearAllLocalViews();
        _combatEventBus.Reset();
        _enemySpawnerService.ResetServer();
        _eventDirector.ResetServer(_eventCatalog, _eventContext);
        _eventDirector.ClearAllLocalViews();

        AttachAgentsToExistingPlayers();

        _isWaitingForStartBanner = true;
        _startBannerDelayRemaining = SurvivalWaveHudUI.BannerTotalDuration;
        _popIntervalSeconds = CurrentResolvedTier.PopIntervalSeconds;
        _popRemainingSeconds = _popIntervalSeconds;

        if (_enablePlayerHealth)
        {
            var agents = SurvivalPlayerAgent.ActiveAgents;
            for (int i = 0; i < agents.Count; i++)
            {
                var agent = agents[i];
                if (agent == null) continue;
                var state = EnsurePlayerState(agent.OwnerClientId);
                state.Reset(MaxPlayerHealth, _bleedoutSeconds, ScaledBaseExpToNextLevel, _initialRerollTokens);
                agent.ApplyState(state);
            }
        }

        UpdateBestWaveIfHigher(_currentWaveNumber);
        BroadcastSyncState();
        BroadcastPlayerStates();
        OnPlayerStatesChanged?.Invoke();

        string startTitle = _waveConfig != null ? _waveConfig.StartBannerTitle : "サバイバル スタート";
        string startSub = _waveConfig != null ? _waveConfig.StartBannerSubTitle : "TIER 1";
        ShowBannerAllServer(startTitle, startSub, 0);
    }

    /// <summary>
    /// MP_GameManager から開始ムービー終了時に全端末で呼ばれる。
    /// </summary>
    public void OnGameplayStartClient()
    {
        RegisterNetworkMessages();
        ApplyScoreDataSurvivalFlag(true);
        _isGameActive = true;

        AttachAgentsToExistingPlayers();
        var agents = SurvivalPlayerAgent.ActiveAgents;
        for (int i = 0; i < agents.Count; i++)
        {
            if (agents[i] != null)
            {
                var state = EnsurePlayerState(agents[i].OwnerClientId);
                agents[i].ApplyState(state);
            }
        }

        if (_enablePlayerHealth && _playerHudUI != null)
        {
            _playerHudUI.gameObject.SetActive(true);
            _playerHudUI.RefreshAllCards();
        }

        if (_waveHudUI != null)
        {
            _waveHudUI.gameObject.SetActive(true);
            RefreshWaveHudLocal();
        }

        _liveActionFeedUI?.ClearAll();

        OnSurvivalStarted?.Invoke(this);
    }

    private void AttachAgentsToExistingPlayers()
    {
        var knockbacks = FindObjectsByType<PlayerDamageKnockBack>(FindObjectsSortMode.None);
        for (int i = 0; i < knockbacks.Length; i++)
        {
            if (knockbacks[i] != null)
            {
                SurvivalPlayerAgent.EnsureAttached(knockbacks[i].gameObject);
            }
        }
    }

    private void Update()
    {
        if (!_isGameActive || _hasTriggeredAllDeadEnd) return;

        if (IsServerAuthority)
        {
            if (_isWaitingForStartBanner)
            {
                _startBannerDelayRemaining -= Time.deltaTime;
                if (_startBannerDelayRemaining <= 0f)
                {
                    _isWaitingForStartBanner = false;
                    BroadcastSyncState();
                }
            }

            var primary = ZombiModeSummonEnemy.Primary;
            if (primary != null)
            {
                _popRemainingSeconds = primary.PopRemainingSeconds;
                _popIntervalSeconds = primary.PopIntervalSeconds;
                _isSpawnerPaused = primary.IsSpawnStopped;
                _isWaitingForClearAll = primary.IsWaitingForClearAll;
                _aliveEnemyCount = ZombiModeSummonEnemy.AliveSpawnedCount;
            }

            if (_enableReviveSystem && _enablePlayerHealth)
            {
                bool reviveChanged = _reviveSystem.Tick(
                    Time.deltaTime,
                    _reviveRadius,
                    _reviveDurationSeconds,
                    _bleedoutSeconds,
                    SurvivalPlayerAgent.ActiveAgents,
                    GetPlayerState,
                    HandlePlayerRevivedServer,
                    HandlePlayerBledOutServer);

                if (reviveChanged)
                {
                    _playerStatesDirty = true;
                }
            }

            _healOrbSystem.TickServer(
                _healOrbPickupRadius,
                SurvivalPlayerAgent.ActiveAgents,
                GetPlayerState,
                HandleHealOrbCollectedServer);

            _expSoulSystem.TickServer(
                _expSoulMagnetRadius,
                _expSoulMagnetSpeed,
                _expSoulPickupRadius,
                _expSoulLifetimeSeconds,
                SurvivalPlayerAgent.ActiveAgents,
                GetPlayerState,
                HandleExpSoulCollectedServer,
                HandleExpSoulExpiredServer);

            if (!_isWaitingForStartBanner)
            {
                _eventDirector.TickServer(Time.deltaTime, _eventCatalog, _eventContext);
                _enemySpawnerService.ProcessPendingSpawnsServer();
            }

            foreach (var kv in _playerStates)
            {
                if (kv.Value != null && kv.Value.TickBuffs(Time.deltaTime))
                {
                    _playerStatesDirty = true;
                }
            }

            if (Time.unscaledTime - _lastSyncSendTime >= 0.25f)
            {
                BroadcastSyncState();
            }

            float playerSyncInterval = GetPlayerStateSyncInterval();
            if (_playerStatesDirty && Time.unscaledTime - _lastPlayerSyncSendTime >= playerSyncInterval)
            {
                ApplyAllAgentStatesLocal();
                BroadcastPlayerStates();
                OnPlayerStatesChanged?.Invoke();
            }

            FlushPendingExpSoulMessages();
            FlushPendingSkillVfxMessages();
            UpdateBossBgmReturnOnServer();
        }
        else
        {
            if (!_isSpawnerPaused && !_isWaitingForStartBanner)
            {
                _popRemainingSeconds = Mathf.Max(0f, _popRemainingSeconds - Time.deltaTime);
            }

            var localAgent = SurvivalPlayerAgent.FindLocalAgent();
            if (localAgent != null)
            {
                var localState = GetPlayerState(localAgent.OwnerClientId);
                if (localState != null && localState.TickBuffs(Time.deltaTime))
                {
                    ApplyAgentStateLocal(localAgent.OwnerClientId, localState);
                }
            }
        }

        RefreshWaveHudLocal();
    }
    #endregion

    #region サーバー側ゲームロジック（ダメージ・回復・蘇生・強化・経験値・オーブ）
    private void ApplyPlayerDamageServer(ulong clientId, int damageAmount)
    {
        if (!IsServerAuthority || !_enablePlayerHealth) return;
        if (_debugGodMode) return;
        var state = EnsurePlayerState(clientId);
        if (state.IsIncapacitated) return;

        int appliedDamage = state.ApplyDamage(damageAmount);

        bool becameDowned = false;
        bool becameDead = false;
        if (state.CurrentHp <= 0)
        {
            bool hasStandingAlly = _reviveSystem.HasOtherStandingAlly(
                clientId,
                SurvivalPlayerAgent.ActiveAgents,
                GetPlayerState);

            if (_enableReviveSystem && hasStandingAlly)
            {
                state.ReviveProgress = 0f;
                state.BleedoutRemaining = _bleedoutSeconds;
                state.IsDowned = true;
                becameDowned = true;
            }
            else
            {
                state.IsDead = true;
                becameDead = true;
            }
        }

        if (appliedDamage > 0)
        {
            var dmgEv = new SurvivalDamageEvent(clientId, appliedDamage, state.CurrentHp, state.MaxHp);
            _combatEventBus.PublishPlayerDamagedServer(in dmgEv, _upgradeCatalog, BuildUpgradeContextForPlayerServer);
        }

        ApplyAgentStateLocal(clientId, state);
        OnPlayerHealthChanged?.Invoke(clientId, state.CurrentHp, state.MaxHp);
        OnPlayerStatesChanged?.Invoke();
        BroadcastPlayerStates();

        if (state.IsIncapacitated)
        {
            EvaluateAllPlayersDeadOnServer();
            if (!_hasTriggeredAllDeadEnd)
            {
                if (becameDowned)
                {
                    PlaySurvivalSeAllServer(SurvivalSeKind.Knockdown);
                    NotifyLiveActionAllServer(SurvivalLiveActionKind.Knockdown, clientId);
                }
                else if (becameDead)
                {
                    PlaySurvivalSeAllServer(SurvivalSeKind.Death);
                    NotifyLiveActionAllServer(SurvivalLiveActionKind.Death, clientId);
                }
            }
        }
    }

    private readonly List<SurvivalPlayerState> _allStatesBuffer = new List<SurvivalPlayerState>(8);

    private SurvivalUpgradeContext? BuildUpgradeContextForPlayerServer(ulong clientId)
    {
        if (!_playerStates.TryGetValue(clientId, out var targetState) && !IsServerAuthority)
        {
            return null;
        }
        targetState ??= EnsurePlayerState(clientId);
        var targetAgent = SurvivalPlayerAgent.FindByClientId(clientId);

        _allStatesBuffer.Clear();
        var agents = SurvivalPlayerAgent.ActiveAgents;
        for (int i = 0; i < agents.Count; i++)
        {
            if (agents[i] != null)
            {
                _allStatesBuffer.Add(EnsurePlayerState(agents[i].OwnerClientId));
            }
        }

        return new SurvivalUpgradeContext(
            clientId,
            targetState,
            targetAgent,
            _allStatesBuffer,
            NotifyPlayerHealthChangedServer,
            () => { _playerStatesDirty = true; });
    }

    private void ApplyPlayerUpgradeIndexServer(ulong clientId, int upgradeIndex)
    {
        if (!IsServerAuthority || !_enablePlayerHealth) return;

        if (_upgradeCatalog != null && _upgradeCatalog.Upgrades != null && _upgradeCatalog.Upgrades.Count > 0)
        {
            ISurvivalUpgradeEffect effect = _upgradeCatalog.FindByIndex(upgradeIndex);
            if (effect == null) return;

            var nullableCtx = BuildUpgradeContextForPlayerServer(clientId);
            if (!nullableCtx.HasValue) return;
            var context = nullableCtx.Value;

            if (!effect.CanOffer(upgradeIndex, context.TargetState, context.TargetState.OwnedUpgradeStacks, _upgradeCatalog))
            {
                return;
            }

            context.TargetState.RecordUpgradeStack(upgradeIndex);
            effect.Apply(context);

            ApplyAllAgentStatesLocal();
            OnPlayerStatesChanged?.Invoke();
            BroadcastPlayerStates();
            return;
        }

        if (Enum.IsDefined(typeof(SurvivalUpgradeKind), upgradeIndex))
        {
            ApplyPlayerUpgradeServer(clientId, (SurvivalUpgradeKind)upgradeIndex);
        }
    }

    private void NotifyPlayerHealthChangedServer(ulong clientId)
    {
        var st = GetPlayerState(clientId);
        if (st != null)
        {
            OnPlayerHealthChanged?.Invoke(clientId, st.CurrentHp, st.MaxHp);
        }
    }

    private void ApplyPlayerUpgradeServer(ulong clientId, SurvivalUpgradeKind kind)
    {
        if (!IsServerAuthority || !_enablePlayerHealth) return;
        var state = EnsurePlayerState(clientId);
        int prevHp = state.CurrentHp;
        int prevMax = state.MaxHp;

        state.ApplyUpgrade(kind);
        ApplyAgentStateLocal(clientId, state);

        if (state.CurrentHp != prevHp || state.MaxHp != prevMax)
        {
            OnPlayerHealthChanged?.Invoke(clientId, state.CurrentHp, state.MaxHp);
        }
        OnPlayerStatesChanged?.Invoke();
        BroadcastPlayerStates();
    }

    private void HandlePlayerRevivedServer(ulong clientId)
    {
        var state = EnsurePlayerState(clientId);
        ApplyAgentStateLocal(clientId, state);
        var agent = SurvivalPlayerAgent.FindByClientId(clientId);
        agent?.OnRevivedEffect(2.0f);

        Vector3 revivedPos = agent != null ? agent.transform.position : Vector3.zero;
        var revEv = new SurvivalReviveEvent(clientId, revivedPos);
        _combatEventBus.PublishPlayerRevivedServer(
            in revEv,
            SurvivalPlayerAgent.ActiveAgents,
            _reviveRadius,
            _upgradeCatalog,
            BuildUpgradeContextForPlayerServer);

        OnPlayerHealthChanged?.Invoke(clientId, state.CurrentHp, state.MaxHp);
        OnPlayerStatesChanged?.Invoke();
        BroadcastPlayerStates();
        BroadcastPlayerRevived(clientId);
        NotifyLiveActionAllServer(SurvivalLiveActionKind.Revived, clientId);
    }

    private void HandlePlayerBledOutServer(ulong clientId)
    {
        var state = EnsurePlayerState(clientId);
        ApplyAgentStateLocal(clientId, state);
        OnPlayerStatesChanged?.Invoke();
        BroadcastPlayerStates();
        EvaluateAllPlayersDeadOnServer();
        if (!_hasTriggeredAllDeadEnd)
        {
            PlaySurvivalSeAllServer(SurvivalSeKind.Death);
            NotifyLiveActionAllServer(SurvivalLiveActionKind.Death, clientId);
        }
    }

    private void HandleHealOrbCollectedServer(ulong collectorClientId, int orbId)
    {
        var state = EnsurePlayerState(collectorClientId);
        if (state.Heal(_healOrbAmount))
        {
            ApplyAgentStateLocal(collectorClientId, state);
            OnPlayerHealthChanged?.Invoke(collectorClientId, state.CurrentHp, state.MaxHp);
            OnPlayerStatesChanged?.Invoke();
            BroadcastPlayerStates();
        }
        BroadcastOrbCollect(orbId);
    }

    private void HandleEnemyPopped(ZombiModeSummonEnemy spawner)
    {
        if (!_isGameActive || _hasTriggeredAllDeadEnd || !IsServerAuthority) return;
        if (spawner != ZombiModeSummonEnemy.Primary) return;

        int previousTier = CurrentTierLevel;
        if (!_hasInitialWavePopped)
        {
            // 初回ポップは WAVE 01 の敵出現として扱い、ウェーブ番号を 1 のまま維持する
            _hasInitialWavePopped = true;
        }
        else
        {
            _currentWaveNumber++;
        }
        int nextTier = CurrentTierLevel;

        spawner.ApplySurvivalWaveConfigIfPresent();
        _popRemainingSeconds = spawner.PopRemainingSeconds;
        _popIntervalSeconds = spawner.PopIntervalSeconds;
        _isSpawnerPaused = spawner.IsSpawnStopped;
        _isWaitingForClearAll = spawner.IsWaitingForClearAll;
        _aliveEnemyCount = ZombiModeSummonEnemy.AliveSpawnedCount;
        UpdateBestWaveIfHigher(_currentWaveNumber);

        if (nextTier > previousTier)
        {
            string tierTitle = CurrentResolvedTier.TierName;
            string tierSub = _waveConfig != null ? _waveConfig.TierUpBannerSubTitle : "てきがつよくなった!";
            ShowBannerAllServer(tierTitle, tierSub, 1);
        }

        ActiveSurvivalWave?.SpawnBossesForWave(_currentWaveNumber);
        BroadcastSyncState();
    }

    public void NotifyBossSpawnedServer(bool isMainBoss, GameObject spawnedBoss = null)
    {
        if (!_isGameActive || _hasTriggeredAllDeadEnd || !IsServerAuthority) return;
        string title = isMainBoss
            ? (_waveConfig != null ? _waveConfig.BossBannerTitle : "ボス しゅつげん!")
            : (_waveConfig != null ? _waveConfig.MiddleBossBannerTitle : "ちゅうボス しゅつげん!");
        string sub = $"WAVE {_currentWaveNumber:00}";
        ShowBannerAllServer(title, sub, 2);

        if (spawnedBoss != null && !_activeTrackedBosses.Contains(spawnedBoss))
        {
            _activeTrackedBosses.Add(spawnedBoss);
        }

        if (!_isPlayingBossBgm)
        {
            _isPlayingBossBgm = true;
            SwitchBgmAllServer(_bossBgmIndex);
        }
    }

    /// <summary>
    /// 最終ウェーブの覚醒・最終ボスが出現した際に呼ばれる（サーバーのみ）。
    /// </summary>
    public void NotifyFinalBossSpawnedServer(GameObject finalBoss)
    {
        if (!_isGameActive || _hasTriggeredAllDeadEnd || !IsServerAuthority) return;

        _hasSpawnedFinalBoss = true;
        _activeFinalBoss = finalBoss;

        string title = _waveConfig != null ? _waveConfig.FinalBossBannerTitle : "さいしゅうボス こうりん!";
        string sub = _waveConfig != null ? _waveConfig.FinalBossBannerSubTitle : "たおせば サバイバルクリア!";
        ShowBannerAllServer(title, sub, 2);

        if (finalBoss != null && !_activeTrackedBosses.Contains(finalBoss))
        {
            _activeTrackedBosses.Add(finalBoss);
        }

        if (!_isPlayingFinalBossBgm)
        {
            _isPlayingBossBgm = true;
            _isPlayingFinalBossBgm = true;
            SwitchBgmAllServer(_finalBossBgmIndex);
        }
    }

    private void UpdateBossBgmReturnOnServer()
    {
        // 最終ボスが撃破されたらサバイバルクリアを発動する
        if (_hasSpawnedFinalBoss && !_hasTriggeredAllDeadEnd)
        {
            bool finalBossDefeated = _activeFinalBoss == null;
            if (!finalBossDefeated && _activeFinalBoss.TryGetComponent<EnemyTakeDamage>(out var fbTakeDamage) && fbTakeDamage.IsDead)
            {
                finalBossDefeated = true;
            }

            if (finalBossDefeated)
            {
                TriggerSurvivalClearServer();
                return;
            }
        }

        if (!_isPlayingBossBgm) return;

        for (int i = _activeTrackedBosses.Count - 1; i >= 0; i--)
        {
            if (_activeTrackedBosses[i] == null)
            {
                _activeTrackedBosses.RemoveAt(i);
            }
        }

        if (_activeTrackedBosses.Count == 0)
        {
            _isPlayingBossBgm = false;
            _isPlayingFinalBossBgm = false;
            SwitchBgmAllServer(_normalBgmIndex);
        }
    }

    private void SwitchBgmAllServer(int bgmIndex)
    {
        SwitchBgmLocal(bgmIndex);
        BroadcastSwitchBgm(bgmIndex);
    }

    private void SwitchBgmLocal(int bgmIndex)
    {
        EnsureBgmControlCached();
        _bgmControl?.PlayBgmIfDifferent(bgmIndex);
    }

    private void StopBgmLocal()
    {
        EnsureBgmControlCached();
        _bgmControl?.BGM_Stop();
    }

    private void EnsureBgmControlCached()
    {
        if (_bgmControl != null) return;
        var bgmObj = GameObject.FindGameObjectWithTag("BGMManager");
        if (bgmObj != null)
        {
            _bgmControl = bgmObj.GetComponent<BGMControl_Ver2>();
        }
        if (_bgmControl == null)
        {
            _bgmControl = FindAnyObjectByType<BGMControl_Ver2>();
        }
    }

    private void PlaySurvivalSeAllServer(SurvivalSeKind kind)
    {
        PlaySurvivalSeLocal(kind);
        BroadcastPlaySurvivalSe(kind);
    }

    /// <summary>
    /// ローカルプレイヤーが必殺技を発動した際に InputPlayerShot から呼ばれる。
    /// </summary>
    public void NotifyLocalUltimateUsed()
    {
        if (!_isGameActive || _hasTriggeredAllDeadEnd) return;
        var nm = NetworkManager.Singleton;
        if (IsServerAuthority)
        {
            ulong localClientId = nm != null && nm.IsListening ? nm.LocalClientId : 0UL;
            NotifyLiveActionAllServer(SurvivalLiveActionKind.Ultimate, localClientId);
            return;
        }

        if (nm == null || !nm.IsClient || nm.CustomMessagingManager == null) return;
        using var writer = new FastBufferWriter(4, Unity.Collections.Allocator.Temp);
        writer.WriteValueSafe((byte)1);
        nm.CustomMessagingManager.SendNamedMessage(ReportUltimateMsg, NetworkManager.ServerClientId, writer, NetworkDelivery.ReliableSequenced);
    }

    private void NotifyLiveActionAllServer(SurvivalLiveActionKind kind, ulong subjectClientId, int param = 0)
    {
        if (!_isGameActive || _hasTriggeredAllDeadEnd || !IsServerAuthority) return;
        _liveActionFeedUI?.EnqueueAction(kind, subjectClientId, param);
        BroadcastLiveAction(kind, subjectClientId, param);
    }

    private void PlaySurvivalSeLocal(SurvivalSeKind kind)
    {
        if (kind == SurvivalSeKind.LevelUp)
        {
            if (Time.unscaledTime - _lastLevelUpSeTime < 0.1f) return;
            _lastLevelUpSeTime = Time.unscaledTime;
        }

        AudioClip clip = kind switch
        {
            SurvivalSeKind.Knockdown => _knockdownSe,
            SurvivalSeKind.Death => _deathSe,
            SurvivalSeKind.AllDead => _allDeadSe,
            SurvivalSeKind.LevelUp => _levelUpSe,
            _ => null,
        };
        if (clip == null) return;

        if (s_cachedSeManager == null)
        {
            GameObject seObj = GameObject.FindWithTag("SEManager");
            if (seObj != null) seObj.TryGetComponent(out s_cachedSeManager);
            if (s_cachedSeManager == null) s_cachedSeManager = FindAnyObjectByType<SEManager>();
        }

        if (s_cachedSeManager != null)
        {
            s_cachedSeManager.PlayCustomSE(clip, _survivalSeVolume);
        }
    }

    private void ShowBannerAllServer(string title, string subTitle, int styleType)
    {
        _waveHudUI?.ShowCenterBanner(title, subTitle, styleType);
        BroadcastBanner(title, subTitle, styleType);
    }

    public void SpawnExpSoulServer(Vector3 position, EnemyType enemyType)
    {
        if (!_isGameActive || _hasTriggeredAllDeadEnd || !IsServerAuthority) return;
        Vector3 safePosition = _arenaLocator.ResolveNearestSafeFloorPoint(position, SurvivalPlayerAgent.ActiveAgents);
        int expValue = _experienceSystem.GetExpForEnemy(enemyType);

        // ボス・中ボス撃破時はモンスト風に経験値ソウルを放射状へ大量ドロップし、大ボスは宝箱も出現させる
        if (enemyType == EnemyType.Boss)
        {
            const int bossSoulBurstCount = 14;
            int expPerSoul = Mathf.Max(2, Mathf.CeilToInt((float)expValue / bossSoulBurstCount));
            ScatterBonusExpSoulsServer(safePosition, bossSoulBurstCount, expPerSoul);

            // 最終ボス撃破（クリア直前）以外は撃破位置にボーナス宝箱と回復オーブをドロップ
            bool isFinalBossClear = _hasSpawnedFinalBoss &&
                (_activeFinalBoss == null ||
                 (_activeFinalBoss.TryGetComponent<EnemyTakeDamage>(out var fbDmg) && fbDmg.IsDead));
            if (!isFinalBossClear)
            {
                _eventDirector.TrySpawnBossDropChestServer(safePosition, _eventCatalog, _eventContext);
                Vector3 orbOffset = new Vector3(1.2f, -0.6f, 0f);
                Vector3 orbPos = _arenaLocator.ResolveNearestSafeFloorPoint(safePosition + orbOffset, SurvivalPlayerAgent.ActiveAgents);
                TrySpawnHealOrbFromServer(orbPos, EnemyType.Boss);
            }
            return;
        }

        if (enemyType == EnemyType.Middle)
        {
            const int midBossSoulBurstCount = 6;
            int expPerSoul = Mathf.Max(1, Mathf.CeilToInt((float)expValue / midBossSoulBurstCount));
            ScatterBonusExpSoulsServer(safePosition, midBossSoulBurstCount, expPerSoul);
            return;
        }

        int soulId = _expSoulSystem.SpawnServer(
            safePosition,
            expValue,
            _expSoulLifetimeSeconds,
            _expSoulSprite,
            out int removedOldestId);
        if (removedOldestId > 0)
        {
            BroadcastExpSoulCollect(removedOldestId, ulong.MaxValue);
        }
        // soulId == 0 は既存ソウルへの近距離マージ（または上限合体）のため通信不要
        if (soulId > 0)
        {
            BroadcastExpSoulSpawn(soulId, safePosition, expValue);
        }
    }

    private void HandleExpSoulCollectedServer(ulong collectorClientId, int soulId, int expValue)
    {
        PlaySoulPickupFeedbackLocal(collectorClientId);
        BroadcastExpSoulCollect(soulId, collectorClientId);

        // 拾ったプレイヤー本人の経験値だけを加算し、レベルアップ選択もその本人にのみ表示する
        var state = EnsurePlayerState(collectorClientId);
        state.Stats.SoulsCollected++;
        state.AddExperience(expValue, ScaledBaseExpToNextLevel, ScaledExpIncreasePerLevel, newLevel =>
        {
            HandlePlayerLevelUpReachedServer(collectorClientId, newLevel);
        });

        var soulEv = new SurvivalSoulCollectEvent(collectorClientId, soulId, expValue);
        _combatEventBus.PublishSoulCollectedServer(in soulEv, _upgradeCatalog, BuildUpgradeContextForPlayerServer);

        // 複数ソウル同時回収時の ReliableSequenced 連打を防ぐため、ダーティフラグで定期バッチ送信へ集約する
        _playerStatesDirty = true;
        OnPlayerStatesChanged?.Invoke();
    }

    private void HandleExpSoulExpiredServer(int soulId)
    {
        BroadcastExpSoulCollect(soulId, ulong.MaxValue);
    }

    private void GrantPendingUpgradeToClient(ulong clientId)
    {
        if (!_pendingUpgradeGrants.TryGetValue(clientId, out int count))
        {
            count = 0;
        }
        _pendingUpgradeGrants[clientId] = count + 1;
    }

    private void HandlePlayerLevelUpReachedServer(ulong clientId, int newLevel)
    {
        GrantPendingUpgradeToClient(clientId);
        NotifyLiveActionAllServer(SurvivalLiveActionKind.LevelUp, clientId, newLevel);
        var nm = NetworkManager.Singleton;
        bool isHostLocal = nm == null || !nm.IsListening || (nm.IsHost && clientId == nm.LocalClientId);
        if (isHostLocal)
        {
            EnqueueLevelUpChoiceLocally(newLevel);
        }
        else
        {
            SendLevelUpToClient(clientId, newLevel);
        }
    }

    private void PlaySoulPickupFeedbackLocal(ulong collectorClientId)
    {
        if (collectorClientId == ulong.MaxValue) return;
        var agent = SurvivalPlayerAgent.FindByClientId(collectorClientId);
        if (agent == null) return;

        var anim = agent.GetComponentInChildren<PlayerAnimation>(true);
        anim?.SoulGet();

        var se = agent.GetComponent<PlayerSEControlScript>();
        se?.PlayGetSoulSE();

        if (agent.IsLocalPlayer)
        {
            var countUI = agent.GetComponentInChildren<SoulCountUI>(true);
            countUI?.SoulPlus();
        }
    }

    public void AddExperienceServer(EnemyType enemyType)
    {
        if (!_isGameActive || _hasTriggeredAllDeadEnd || !IsServerAuthority) return;

        bool leveledUp = _experienceSystem.AddExperience(enemyType, HandleLevelUpReachedServer);
        if (leveledUp)
        {
            BroadcastSyncState();
            BroadcastPlayerStates();
        }
    }

    private void HandleLevelUpReachedServer(int newLevel)
    {
        var nm = NetworkManager.Singleton;
        if (nm != null && nm.IsListening && nm.ConnectedClientsIds != null)
        {
            var ids = nm.ConnectedClientsIds;
            for (int i = 0; i < ids.Count; i++)
            {
                GrantPendingUpgradeToClient(ids[i]);
            }
        }
        HealAndReviveOnLevelUpServer();
        EnqueueLevelUpChoiceLocally(newLevel);
        BroadcastLevelUp(newLevel);
    }

    private void HealAndReviveOnLevelUpServer()
    {
        var agents = SurvivalPlayerAgent.ActiveAgents;
        for (int i = 0; i < agents.Count; i++)
        {
            var agent = agents[i];
            if (agent == null) continue;
            var state = EnsurePlayerState(agent.OwnerClientId);

            if (state.IsIncapacitated)
            {
                state.Revive(0.5f, _bleedoutSeconds);
                agent.ApplyState(state);
                agent.OnRevivedEffect(2.0f);
                BroadcastPlayerRevived(agent.OwnerClientId);
                OnPlayerHealthChanged?.Invoke(agent.OwnerClientId, state.CurrentHp, state.MaxHp);
            }
            else if (_levelUpHealAmount > 0 && state.Heal(_levelUpHealAmount))
            {
                OnPlayerHealthChanged?.Invoke(agent.OwnerClientId, state.CurrentHp, state.MaxHp);
            }
        }
        OnPlayerStatesChanged?.Invoke();
    }

    private void EnqueueLevelUpChoiceLocally(int levelReached, SurvivalUpgradeRarity minRarity = SurvivalUpgradeRarity.Common, bool bossChestOnly = false)
    {
        PlaySurvivalSeLocal(SurvivalSeKind.LevelUp);
        _pendingLevelUpChoices.Enqueue(new PendingUpgradePrompt(levelReached, minRarity, bossChestOnly));
        TryShowNextPendingUpgradeChoice();
    }

    private void TryShowNextPendingUpgradeChoice()
    {
        if (_upgradePanelUI == null || _upgradePanelUI.IsShowing) return;
        if (_pendingLevelUpChoices.Count == 0) return;

        PendingUpgradePrompt prompt = _pendingLevelUpChoices.Dequeue();
        var localAgent = SurvivalPlayerAgent.FindLocalAgent();
        var localState = localAgent != null ? GetPlayerState(localAgent.OwnerClientId) : null;
        IReadOnlyDictionary<int, int> stacksToUse = localState != null && localState.OwnedUpgradeStacks.Count > 0
            ? localState.OwnedUpgradeStacks
            : _localUpgradeStacks;

        _upgradePanelUI.ShowChoices(
            prompt.DisplayLevel,
            _pendingLevelUpChoices.Count + 1,
            _upgradeCatalog,
            stacksToUse,
            HandleLocalUpgradeSelected,
            localState,
            prompt.MinRarity,
            prompt.BossChestOnly);
    }

    /// <summary>
    /// ローカルプレイヤーがリロールトークンを1消費して現在の強化選択肢を再抽選したい場合にUIから呼ぶAPI。
    /// </summary>
    public bool RequestLocalUpgradeReroll(int currentDisplayLevel, SurvivalUpgradeRarity minRarity = SurvivalUpgradeRarity.Common)
    {
        var localAgent = SurvivalPlayerAgent.FindLocalAgent();
        if (localAgent == null) return false;

        var localState = EnsurePlayerState(localAgent.OwnerClientId);
        if (!localState.TryConsumeRerollToken()) return false;

        if (IsServerAuthority)
        {
            BroadcastPlayerStates();
            OnPlayerStatesChanged?.Invoke();
        }
        else
        {
            SendRequestRerollToServer();
        }

        if (_upgradePanelUI != null)
        {
            _upgradePanelUI.Hide();
            _upgradePanelUI.ShowChoices(
                currentDisplayLevel,
                _pendingLevelUpChoices.Count + 1,
                _upgradeCatalog,
                localState.OwnedUpgradeStacks.Count > 0 ? localState.OwnedUpgradeStacks : _localUpgradeStacks,
                HandleLocalUpgradeSelected,
                localState,
                minRarity);
        }
        return true;
    }

    private void HandleLocalUpgradeSelected(int upgradeIndex)
    {
        if (_localUpgradeStacks.TryGetValue(upgradeIndex, out int count))
        {
            _localUpgradeStacks[upgradeIndex] = count + 1;
        }
        else
        {
            _localUpgradeStacks[upgradeIndex] = 1;
        }

        if (IsServerAuthority)
        {
            var localAgent = SurvivalPlayerAgent.FindLocalAgent();
            ulong clientId = localAgent != null ? localAgent.OwnerClientId : 0UL;
            ApplyPlayerUpgradeIndexServer(clientId, upgradeIndex);
        }
        else
        {
            var localAgent = SurvivalPlayerAgent.FindLocalAgent();
            if (localAgent != null)
            {
                var localState = GetPlayerState(localAgent.OwnerClientId);
                localState?.RecordUpgradeStack(upgradeIndex);
            }
            SendRequestUpgradeToServer(upgradeIndex);
        }

        TryShowNextPendingUpgradeChoice();
    }

    public void TrySpawnHealOrbFromServer(Vector3 position, EnemyType enemyType)
    {
        if (!_isGameActive || _hasTriggeredAllDeadEnd || !IsServerAuthority) return;
        if (_healOrbSystem.TrySpawnServer(position, enemyType, _normalEnemyOrbChance, out int orbId))
        {
            BroadcastOrbSpawn(orbId, position);
        }
    }
    #endregion

    #region エージェント同期・全滅判定・HUD更新
    private void ApplyAgentStateLocal(ulong clientId, SurvivalPlayerState state)
    {
        var agent = SurvivalPlayerAgent.FindByClientId(clientId);
        agent?.ApplyState(state);
    }

    private void ApplyAllAgentStatesLocal()
    {
        var agents = SurvivalPlayerAgent.ActiveAgents;
        for (int i = 0; i < agents.Count; i++)
        {
            var agent = agents[i];
            if (agent == null) continue;
            if (_playerStates.TryGetValue(agent.OwnerClientId, out var state))
            {
                agent.ApplyState(state);
            }
        }
    }

    private void RefreshWaveHudLocal()
    {
        if (_waveHudUI == null) return;
        _waveHudUI.RefreshState(
            _currentWaveNumber,
            _bestWaveNumber,
            CurrentTierLevel,
            _popRemainingSeconds,
            _popIntervalSeconds,
            _isSpawnerPaused,
            _isWaitingForClearAll,
            _aliveEnemyCount,
            GetEnemyHpMultiplier(),
            GetEnemyDamageMultiplier(),
            CurrentLevel,
            CurrentExp,
            ExpToNextLevel);
    }

    private void UpdateBestWaveIfHigher(int wave)
    {
        if (wave > _bestWaveNumber)
        {
            _bestWaveNumber = wave;
            PlayerPrefs.SetInt(BestWavePrefsKey, _bestWaveNumber);
            PlayerPrefs.Save();
        }
    }

    private void HandleActiveAgentsChanged()
    {
        var agents = SurvivalPlayerAgent.ActiveAgents;
        for (int i = 0; i < agents.Count; i++)
        {
            var agent = agents[i];
            if (agent == null) continue;
            var state = EnsurePlayerState(agent.OwnerClientId);
            agent.ApplyState(state);
        }

        if (IsServerAuthority)
        {
            BroadcastPlayerStates();
            EvaluateAllPlayersDeadOnServer();
        }
    }

    private void EvaluateAllPlayersDeadOnServer()
    {
        if (!_isGameActive || _hasTriggeredAllDeadEnd) return;
        if (!_enablePlayerHealth || !_endOnAllPlayersDead || !IsServerAuthority) return;

        var agents = SurvivalPlayerAgent.ActiveAgents;
        int validCount = 0;
        int standingCount = 0;

        for (int i = 0; i < agents.Count; i++)
        {
            var agent = agents[i];
            if (agent == null) continue;
            validCount++;

            var state = EnsurePlayerState(agent.OwnerClientId);
            if (!state.IsIncapacitated)
            {
                standingCount++;
            }
        }

        if (validCount > 0 && standingCount == 0)
        {
            _hasTriggeredAllDeadEnd = true;
            Debug.Log("[SurvivalModeManager] 全プレイヤーが行動不能になりました。サバイバルモードを終了します。");
            OnAllPlayersDead?.Invoke(this);

            int previousBest = PlayerPrefs.GetInt(BestWavePrefsKey, 1);
            bool isNewRecord = _currentWaveNumber > previousBest || (_currentWaveNumber == _bestWaveNumber && _currentWaveNumber > 1);
            UpdateBestWaveIfHigher(_currentWaveNumber);

            BroadcastPlayerStates();
            ShowResultLocal(_currentWaveNumber, _bestWaveNumber, isNewRecord);
            BroadcastShowResult(_currentWaveNumber, _bestWaveNumber, isNewRecord);

            if (_endCoroutine != null)
            {
                StopCoroutine(_endCoroutine);
            }
            _endCoroutine = StartCoroutine(FinishAfterDelayRoutine());
        }
    }

    private void TriggerSurvivalClearServer()
    {
        if (_hasTriggeredAllDeadEnd || !IsServerAuthority) return;
        _hasTriggeredAllDeadEnd = true;
        Debug.Log("[SurvivalModeManager] 最終ボスを撃破しました！サバイバルモードクリア！");

        _eventDirector.ResetServer(_eventCatalog, _eventContext);
        ActiveSurvivalWave?.PauseSpawnersForIntermission();

        int previousBest = PlayerPrefs.GetInt(BestWavePrefsKey, 1);
        bool isNewRecord = _currentWaveNumber > previousBest || (_currentWaveNumber == _bestWaveNumber && _currentWaveNumber > 1);
        UpdateBestWaveIfHigher(_currentWaveNumber);

        ShowBannerAllServer("SURVIVAL CLEAR!", "さいしゅうボス げきは!", 1);
        BroadcastPlayerStates();
        ShowResultLocal(_currentWaveNumber, _bestWaveNumber, isNewRecord, isClear: true);
        BroadcastShowResult(_currentWaveNumber, _bestWaveNumber, isNewRecord, isClear: true);

        if (_endCoroutine != null)
        {
            StopCoroutine(_endCoroutine);
        }
        _endCoroutine = StartCoroutine(FinishAfterDelayRoutine());
    }

    private void ShowResultLocal(int reachedWave, int bestWave, bool isNewRecord, bool isClear = false)
    {
        _pendingUpgradeGrants.Clear();
        _lastShotReportTimeByClient.Clear();
        _lastOverHeatReportTimeByClient.Clear();
        _lastUltimateReportTimeByClient.Clear();
        _pendingLevelUpChoices.Clear();
        _liveActionFeedUI?.ClearAll();
        _upgradePanelUI?.Hide();
        if (ScoreData._scoreData != null)
        {
            ScoreData._scoreData.SetSurvivalWaveRecord(reachedWave, bestWave);
        }
        float elapsedSeconds = _matchStartUnscaledTime > 0f
            ? Mathf.Max(0f, Time.unscaledTime - _matchStartUnscaledTime)
            : 0f;
        SurvivalResultSnapshot.CaptureFromCurrentMatch(
            reachedWave,
            bestWave,
            isNewRecord,
            isClear,
            elapsedSeconds);
        if (!isClear)
        {
            StopBgmLocal();
            PlaySurvivalSeLocal(SurvivalSeKind.AllDead);
        }
        _resultOverlayUI?.ShowResult(reachedWave, bestWave, isNewRecord, isClear);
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
    #endregion

    #region ネットワークメッセージ同期
    private void RegisterNetworkMessages()
    {
        if (_messagingRegistered) return;
        var nm = NetworkManager.Singleton;
        if (nm == null || nm.CustomMessagingManager == null) return;

        nm.CustomMessagingManager.RegisterNamedMessageHandler(SyncStateMsg, OnSyncStateReceived);
        nm.CustomMessagingManager.RegisterNamedMessageHandler(SyncPlayersMsg, OnSyncPlayersReceived);
        nm.CustomMessagingManager.RegisterNamedMessageHandler(PlayerRevivedMsg, OnPlayerRevivedReceived);
        nm.CustomMessagingManager.RegisterNamedMessageHandler(ReportHitMsg, OnReportHitReceived);
        nm.CustomMessagingManager.RegisterNamedMessageHandler(RequestUpgradeMsg, OnRequestUpgradeReceived);
        nm.CustomMessagingManager.RegisterNamedMessageHandler(LevelUpMsg, OnLevelUpReceived);
        nm.CustomMessagingManager.RegisterNamedMessageHandler(OrbSpawnMsg, OnOrbSpawnReceived);
        nm.CustomMessagingManager.RegisterNamedMessageHandler(OrbCollectMsg, OnOrbCollectReceived);
        nm.CustomMessagingManager.RegisterNamedMessageHandler(ExpSoulSpawnMsg, OnExpSoulSpawnReceived);
        nm.CustomMessagingManager.RegisterNamedMessageHandler(ExpSoulCollectMsg, OnExpSoulCollectReceived);
        nm.CustomMessagingManager.RegisterNamedMessageHandler(BannerMsg, OnBannerReceived);
        nm.CustomMessagingManager.RegisterNamedMessageHandler(SwitchBgmMsg, OnSwitchBgmReceived);
        nm.CustomMessagingManager.RegisterNamedMessageHandler(PlaySurvivalSeMsg, OnPlaySurvivalSeReceived);
        nm.CustomMessagingManager.RegisterNamedMessageHandler(LiveActionMsg, OnLiveActionReceived);
        nm.CustomMessagingManager.RegisterNamedMessageHandler(ReportUltimateMsg, OnReportUltimateReceived);
        nm.CustomMessagingManager.RegisterNamedMessageHandler(ShowResultMsg, OnShowResultReceived);
        nm.CustomMessagingManager.RegisterNamedMessageHandler(WorldEventMsg, OnWorldEventReceived);
        nm.CustomMessagingManager.RegisterNamedMessageHandler(BonusUpgradeMsg, OnBonusUpgradeReceived);
        nm.CustomMessagingManager.RegisterNamedMessageHandler(RequestRerollMsg, OnRequestRerollReceived);
        nm.CustomMessagingManager.RegisterNamedMessageHandler(SkillVfxMsg, OnSkillVfxReceived);
        nm.CustomMessagingManager.RegisterNamedMessageHandler(SkillCooldownMsg, OnSkillCooldownReceived);
        nm.CustomMessagingManager.RegisterNamedMessageHandler(ReportShotMsg, OnReportShotReceived);
        nm.CustomMessagingManager.RegisterNamedMessageHandler(ReportOverHeatMsg, OnReportOverHeatReceived);
        nm.CustomMessagingManager.RegisterNamedMessageHandler(HeatVentCoolDownMsg, OnHeatVentCoolDownReceived);
        nm.OnClientDisconnectCallback -= HandleClientDisconnectedServer;
        nm.OnClientDisconnectCallback += HandleClientDisconnectedServer;
        _messagingRegistered = true;
    }

    private void HandleClientDisconnectedServer(ulong clientId)
    {
        if (!IsServerAuthority) return;
        _pendingUpgradeGrants.Remove(clientId);
        _lastShotReportTimeByClient.Remove(clientId);
        _lastOverHeatReportTimeByClient.Remove(clientId);
        _lastUltimateReportTimeByClient.Remove(clientId);
        if (_playerStates.Remove(clientId))
        {
            _playerStatesDirty = true;
        }
    }

    private void UnregisterNetworkMessages()
    {
        if (!_messagingRegistered) return;
        _messagingRegistered = false;
        var nm = NetworkManager.Singleton;
        if (nm != null)
        {
            nm.OnClientDisconnectCallback -= HandleClientDisconnectedServer;
        }
        if (nm == null || nm.CustomMessagingManager == null) return;

        nm.CustomMessagingManager.UnregisterNamedMessageHandler(SyncStateMsg);
        nm.CustomMessagingManager.UnregisterNamedMessageHandler(SyncPlayersMsg);
        nm.CustomMessagingManager.UnregisterNamedMessageHandler(PlayerRevivedMsg);
        nm.CustomMessagingManager.UnregisterNamedMessageHandler(ReportHitMsg);
        nm.CustomMessagingManager.UnregisterNamedMessageHandler(RequestUpgradeMsg);
        nm.CustomMessagingManager.UnregisterNamedMessageHandler(LevelUpMsg);
        nm.CustomMessagingManager.UnregisterNamedMessageHandler(OrbSpawnMsg);
        nm.CustomMessagingManager.UnregisterNamedMessageHandler(OrbCollectMsg);
        nm.CustomMessagingManager.UnregisterNamedMessageHandler(ExpSoulSpawnMsg);
        nm.CustomMessagingManager.UnregisterNamedMessageHandler(ExpSoulCollectMsg);
        nm.CustomMessagingManager.UnregisterNamedMessageHandler(BannerMsg);
        nm.CustomMessagingManager.UnregisterNamedMessageHandler(SwitchBgmMsg);
        nm.CustomMessagingManager.UnregisterNamedMessageHandler(PlaySurvivalSeMsg);
        nm.CustomMessagingManager.UnregisterNamedMessageHandler(LiveActionMsg);
        nm.CustomMessagingManager.UnregisterNamedMessageHandler(ReportUltimateMsg);
        nm.CustomMessagingManager.UnregisterNamedMessageHandler(ShowResultMsg);
        nm.CustomMessagingManager.UnregisterNamedMessageHandler(WorldEventMsg);
        nm.CustomMessagingManager.UnregisterNamedMessageHandler(BonusUpgradeMsg);
        nm.CustomMessagingManager.UnregisterNamedMessageHandler(RequestRerollMsg);
        nm.CustomMessagingManager.UnregisterNamedMessageHandler(SkillVfxMsg);
        nm.CustomMessagingManager.UnregisterNamedMessageHandler(SkillCooldownMsg);
        nm.CustomMessagingManager.UnregisterNamedMessageHandler(ReportShotMsg);
        nm.CustomMessagingManager.UnregisterNamedMessageHandler(ReportOverHeatMsg);
        nm.CustomMessagingManager.UnregisterNamedMessageHandler(HeatVentCoolDownMsg);
    }

    private void BroadcastSyncState()
    {
        _lastSyncSendTime = Time.unscaledTime;
        var nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsServer || nm.CustomMessagingManager == null) return;

        using var writer = new FastBufferWriter(56, Unity.Collections.Allocator.Temp);
        writer.WriteValueSafe(_currentWaveNumber);
        writer.WriteValueSafe(_popRemainingSeconds);
        writer.WriteValueSafe(_popIntervalSeconds);
        writer.WriteValueSafe(_isSpawnerPaused);
        writer.WriteValueSafe(_isWaitingForStartBanner);
        writer.WriteValueSafe(_isWaitingForClearAll);
        writer.WriteValueSafe(_aliveEnemyCount);
        writer.WriteValueSafe(CurrentLevel);
        writer.WriteValueSafe(CurrentExp);
        writer.WriteValueSafe(ExpToNextLevel);
        SendToNonHostClients(nm, SyncStateMsg, writer);
    }

    private void OnSyncStateReceived(ulong senderId, FastBufferReader reader)
    {
        var nm = NetworkManager.Singleton;
        if (nm != null && nm.IsServer) return;
        if (senderId != NetworkManager.ServerClientId) return;
        if (!reader.TryBeginRead(sizeof(int) * 5 + sizeof(float) * 2 + sizeof(bool) * 3)) return;

        reader.ReadValueSafe(out int wave);
        reader.ReadValueSafe(out float remaining);
        reader.ReadValueSafe(out float interval);
        reader.ReadValueSafe(out bool isSpawnerPaused);
        reader.ReadValueSafe(out bool isWaitingForStartBanner);
        reader.ReadValueSafe(out bool isWaitingForClearAll);
        reader.ReadValueSafe(out int aliveEnemyCount);
        reader.ReadValueSafe(out int level);
        reader.ReadValueSafe(out int exp);
        reader.ReadValueSafe(out int expNext);

        _currentWaveNumber = wave;
        _popRemainingSeconds = remaining;
        _popIntervalSeconds = interval;
        _isSpawnerPaused = isSpawnerPaused;
        _isWaitingForStartBanner = isWaitingForStartBanner;
        _isWaitingForClearAll = isWaitingForClearAll;
        _aliveEnemyCount = aliveEnemyCount;
        _experienceSystem.ApplySyncedSnapshot(level, exp, expNext);
        UpdateBestWaveIfHigher(_currentWaveNumber);
        RefreshWaveHudLocal();
    }

    private const int MaxSyncPlayersNonFragmentedBytes = 1000;
    private readonly List<SurvivalPlayerState> _playerSyncBatchScratch = new List<SurvivalPlayerState>(8);

    private void BroadcastPlayerStates()
    {
        _playerStatesDirty = false;
        _lastPlayerSyncSendTime = Time.unscaledTime;
        var nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsServer || nm.CustomMessagingManager == null) return;
        if (_playerStates.Count == 0) return;

        // NGO の ReliableSequenced は非フラグメント上限(約1,280B)を超えると OverflowException を投げるため、
        // 8人プレイ＋多数の強化所持時でも上限を超えないようチャンク分割して送信する。
        _playerSyncBatchScratch.Clear();
        int batchEstimatedBytes = 16;

        foreach (var kv in _playerStates)
        {
            var state = kv.Value;
            if (state == null) continue;

            int entryBytes = state.EstimateSerializedBytes();
            if (_playerSyncBatchScratch.Count > 0 && batchEstimatedBytes + entryBytes > MaxSyncPlayersNonFragmentedBytes)
            {
                SendPlayerStatesBatch(nm, _playerSyncBatchScratch, batchEstimatedBytes);
                _playerSyncBatchScratch.Clear();
                batchEstimatedBytes = 16;
            }

            _playerSyncBatchScratch.Add(state);
            batchEstimatedBytes += entryBytes;
        }

        if (_playerSyncBatchScratch.Count > 0)
        {
            SendPlayerStatesBatch(nm, _playerSyncBatchScratch, batchEstimatedBytes);
            _playerSyncBatchScratch.Clear();
        }
    }

    private static void SendPlayerStatesBatch(
        NetworkManager nm,
        List<SurvivalPlayerState> batch,
        int estimatedCapacity)
    {
        int count = batch.Count;
        if (count <= 0) return;

        int capacity = Mathf.Max(32, estimatedCapacity + 32);
        using var writer = new FastBufferWriter(capacity, Unity.Collections.Allocator.Temp, Mathf.Max(capacity * 2, 4096));
        writer.WriteValueSafe(count);
        for (int i = 0; i < count; i++)
        {
            batch[i].WriteTo(writer);
        }

        // 万が一 1 人分だけでも非フラグメント上限を超える場合はフラグメント配信へフォールバックする
        NetworkDelivery delivery = writer.Length > MaxSyncPlayersNonFragmentedBytes
            ? NetworkDelivery.ReliableFragmentedSequenced
            : NetworkDelivery.ReliableSequenced;

        try
        {
            SendToNonHostClients(nm, SyncPlayersMsg, writer, delivery);
        }
        catch (Exception ex)
        {
            Debug.LogError($"[SurvivalMode] SyncPlayersMsg 送信に失敗しました (count={count}, bytes={writer.Length}, delivery={delivery}): {ex}");
        }
    }

    private void OnSyncPlayersReceived(ulong senderId, FastBufferReader reader)
    {
        var nm = NetworkManager.Singleton;
        if (nm != null && nm.IsServer) return;
        if (senderId != NetworkManager.ServerClientId) return;
        if (!reader.TryBeginRead(sizeof(int))) return;

        reader.ReadValueSafe(out int count);
        if (count < 0 || count > 64) return;
        for (int i = 0; i < count; i++)
        {
            if (!reader.TryBeginRead(sizeof(ulong))) break;
            reader.ReadValueSafe(out ulong clientId);
            var state = EnsurePlayerState(clientId);
            int prevHp = state.CurrentHp;
            int prevMax = state.MaxHp;
            try
            {
                state.ReadFrom(reader);
            }
            catch (Exception)
            {
                break;
            }
            ApplyAgentStateLocal(clientId, state);

            if (state.CurrentHp != prevHp || state.MaxHp != prevMax)
            {
                OnPlayerHealthChanged?.Invoke(clientId, state.CurrentHp, state.MaxHp);
            }
        }
        OnPlayerStatesChanged?.Invoke();
    }

    private void BroadcastPlayerRevived(ulong clientId)
    {
        var nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsServer || nm.CustomMessagingManager == null) return;

        using var writer = new FastBufferWriter(16, Unity.Collections.Allocator.Temp);
        writer.WriteValueSafe(clientId);
        SendToNonHostClients(nm, PlayerRevivedMsg, writer);
    }

    private void OnPlayerRevivedReceived(ulong senderId, FastBufferReader reader)
    {
        var nm = NetworkManager.Singleton;
        if (nm != null && nm.IsServer) return;
        if (senderId != NetworkManager.ServerClientId) return;
        if (!reader.TryBeginRead(sizeof(ulong))) return;

        reader.ReadValueSafe(out ulong clientId);
        var agent = SurvivalPlayerAgent.FindByClientId(clientId);
        agent?.OnRevivedEffect(2.0f);
    }

    private void SendReportHitToServer(int damageAmount)
    {
        var nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsClient || nm.CustomMessagingManager == null) return;

        using var writer = new FastBufferWriter(16, Unity.Collections.Allocator.Temp);
        writer.WriteValueSafe(damageAmount);
        nm.CustomMessagingManager.SendNamedMessage(ReportHitMsg, NetworkManager.ServerClientId, writer, NetworkDelivery.ReliableSequenced);
    }

    private void OnReportHitReceived(ulong senderId, FastBufferReader reader)
    {
        if (!IsServerAuthority || !_isGameActive || _hasTriggeredAllDeadEnd) return;
        if (IsPlayerIncapacitated(senderId)) return;
        if (!reader.TryBeginRead(sizeof(int))) return;
        reader.ReadValueSafe(out int damageAmount);
        ApplyPlayerDamageServer(senderId, Mathf.Clamp(damageAmount, 1, 500));
    }

    private void SendRequestUpgradeToServer(int upgradeIndex)
    {
        var nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsClient || nm.CustomMessagingManager == null) return;

        using var writer = new FastBufferWriter(16, Unity.Collections.Allocator.Temp);
        writer.WriteValueSafe(upgradeIndex);
        nm.CustomMessagingManager.SendNamedMessage(RequestUpgradeMsg, NetworkManager.ServerClientId, writer, NetworkDelivery.ReliableSequenced);
    }

    private void OnRequestUpgradeReceived(ulong senderId, FastBufferReader reader)
    {
        if (!IsServerAuthority || !_isGameActive || _hasTriggeredAllDeadEnd) return;
        if (!reader.TryBeginRead(sizeof(int))) return;
        reader.ReadValueSafe(out int upgradeIndex);

        if (!_pendingUpgradeGrants.TryGetValue(senderId, out int pending) || pending <= 0)
        {
            Debug.LogWarning($"[SurvivalMode] 保留中の強化権が無いプレイヤー(ClientId={senderId})からの強化要求を拒否しました。");
            return;
        }
        _pendingUpgradeGrants[senderId] = pending - 1;
        ApplyPlayerUpgradeIndexServer(senderId, upgradeIndex);
    }

    private void SendLevelUpToClient(ulong targetClientId, int level)
    {
        var nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsServer || nm.CustomMessagingManager == null) return;

        using var writer = new FastBufferWriter(16, Unity.Collections.Allocator.Temp);
        writer.WriteValueSafe(level);
        nm.CustomMessagingManager.SendNamedMessage(LevelUpMsg, targetClientId, writer, NetworkDelivery.ReliableSequenced);
    }

    private void BroadcastLevelUp(int level)
    {
        var nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsServer || nm.CustomMessagingManager == null) return;

        using var writer = new FastBufferWriter(16, Unity.Collections.Allocator.Temp);
        writer.WriteValueSafe(level);
        SendToNonHostClients(nm, LevelUpMsg, writer);
    }

    private void OnLevelUpReceived(ulong senderId, FastBufferReader reader)
    {
        var nm = NetworkManager.Singleton;
        if (nm != null && nm.IsServer) return;
        if (senderId != NetworkManager.ServerClientId) return;
        if (!reader.TryBeginRead(sizeof(int))) return;

        reader.ReadValueSafe(out int level);
        EnqueueLevelUpChoiceLocally(level);
    }

    private void BroadcastOrbSpawn(int orbId, Vector3 pos)
    {
        var nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsServer || nm.CustomMessagingManager == null) return;

        using var writer = new FastBufferWriter(32, Unity.Collections.Allocator.Temp);
        writer.WriteValueSafe(orbId);
        writer.WriteValueSafe(pos);
        SendToNonHostClients(nm, OrbSpawnMsg, writer);
    }

    private void OnOrbSpawnReceived(ulong senderId, FastBufferReader reader)
    {
        var nm = NetworkManager.Singleton;
        if (nm != null && nm.IsServer) return;
        if (senderId != NetworkManager.ServerClientId) return;
        if (!reader.TryBeginRead(sizeof(int) + sizeof(float) * 3)) return;

        reader.ReadValueSafe(out int orbId);
        reader.ReadValueSafe(out Vector3 pos);
        _healOrbSystem.SpawnLocalView(orbId, pos);
    }

    private void BroadcastOrbCollect(int orbId)
    {
        var nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsServer || nm.CustomMessagingManager == null) return;

        using var writer = new FastBufferWriter(16, Unity.Collections.Allocator.Temp);
        writer.WriteValueSafe(orbId);
        SendToNonHostClients(nm, OrbCollectMsg, writer);
    }

    private void OnOrbCollectReceived(ulong senderId, FastBufferReader reader)
    {
        var nm = NetworkManager.Singleton;
        if (nm != null && nm.IsServer) return;
        if (senderId != NetworkManager.ServerClientId) return;
        if (!reader.TryBeginRead(sizeof(int))) return;

        reader.ReadValueSafe(out int orbId);
        _healOrbSystem.RemoveLocalView(orbId);
    }

    private void BroadcastExpSoulSpawn(int soulId, Vector3 pos, int expValue)
    {
        var nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsServer || nm.CustomMessagingManager == null) return;

        _pendingSoulSpawns.Add(new PendingSoulSpawnMsg
        {
            SoulId = soulId,
            Pos = pos,
            ExpValue = expValue
        });
    }

    private static short QuantizeCoord(float v)
    {
        return (short)Mathf.Clamp(Mathf.RoundToInt(v * 100f), short.MinValue, short.MaxValue);
    }

    private static byte EncodeShortClientId(ulong clientId)
    {
        if (clientId == ulong.MaxValue || clientId >= byte.MaxValue) return byte.MaxValue;
        return (byte)clientId;
    }

    private static ulong DecodeShortClientId(byte shortId)
    {
        return shortId == byte.MaxValue ? ulong.MaxValue : shortId;
    }

    private static float GetPlayerStateSyncInterval()
    {
        if (!IsWebSocketTransport()) return 0.08f;
        var nm = NetworkManager.Singleton;
        int remoteCount = 0;
        if (nm != null && nm.ConnectedClientsIds != null)
        {
            bool isHost = nm.IsHost;
            foreach (ulong id in nm.ConnectedClientsIds)
            {
                if (isHost && id == nm.LocalClientId) continue;
                remoteCount++;
            }
        }
        // 5〜8人プレイ時は全員ステータスReliable送信の帯域を抑えるため 4Hz へ緩和
        return remoteCount >= 4 ? 0.25f : 0.15f;
    }

    private void OnExpSoulSpawnReceived(ulong senderId, FastBufferReader reader)
    {
        var nm = NetworkManager.Singleton;
        if (nm != null && nm.IsServer) return;
        if (!reader.TryBeginRead(sizeof(ushort))) return;

        reader.ReadValueSafe(out ushort count);
        for (int i = 0; i < count; i++)
        {
            // 圧縮形式: int SoulId(4) + short Qx(2) + short Qy(2) + ushort Exp(2) = 10B
            if (!reader.TryBeginRead(10)) break;
            reader.ReadValueSafe(out int soulId);
            reader.ReadValueSafe(out short qx);
            reader.ReadValueSafe(out short qy);
            reader.ReadValueSafe(out ushort expValue);
            Vector3 pos = new Vector3(qx * 0.01f, qy * 0.01f, 0f);
            _expSoulSystem.SpawnLocalView(
                soulId,
                pos,
                expValue,
                _expSoulLifetimeSeconds,
                _expSoulSprite);
        }
    }

    private void BroadcastExpSoulCollect(int soulId, ulong collectorClientId)
    {
        var nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsServer || nm.CustomMessagingManager == null) return;

        _pendingSoulCollects.Add(new PendingSoulCollectMsg
        {
            SoulId = soulId,
            CollectorClientId = collectorClientId
        });
    }

    private float _nextExpSoulFlushTime = 0f;
    private float _nextSkillVfxFlushTime = 0f;

    private static bool IsWebSocketTransport()
    {
        var nm = NetworkManager.Singleton;
        return nm != null &&
               nm.NetworkConfig?.NetworkTransport is Unity.Netcode.Transports.UTP.UnityTransport utp &&
               utp.UseWebSockets;
    }

    private void FlushPendingExpSoulMessages()
    {
        if (_pendingSoulCollects.Count == 0 && _pendingSoulSpawns.Count == 0) return;

        if (IsWebSocketTransport())
        {
            float now = Time.unscaledTime;
            if (now < _nextExpSoulFlushTime) return;
            _nextExpSoulFlushTime = now + 0.08f;
        }

        var nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsServer || nm.CustomMessagingManager == null)
        {
            _pendingSoulCollects.Clear();
            _pendingSoulSpawns.Clear();
            return;
        }

        // 先に回収・消滅を反映してから新規スポーンを送る（圧縮形式：回収 5B/件、スポーン 10B/件）
        if (_pendingSoulCollects.Count > 0)
        {
            int offset = 0;
            while (offset < _pendingSoulCollects.Count)
            {
                int chunk = Mathf.Min(MaxSoulsPerBatchPacket, _pendingSoulCollects.Count - offset);
                int cap = 4 + chunk * 13;
                using var writer = new FastBufferWriter(cap, Unity.Collections.Allocator.Temp, Mathf.Max(cap, 1024));
                writer.WriteValueSafe((ushort)chunk);
                for (int i = 0; i < chunk; i++)
                {
                    var item = _pendingSoulCollects[offset + i];
                    writer.WriteValueSafe(item.SoulId);
                    ulong encodedCollector = item.CollectorClientId == ulong.MaxValue ? 0UL : (item.CollectorClientId + 1UL);
                    BytePacker.WriteValueBitPacked(writer, encodedCollector);
                }
                SendToNonHostClients(nm, ExpSoulCollectMsg, writer);
                offset += chunk;
            }
            _pendingSoulCollects.Clear();
        }

        if (_pendingSoulSpawns.Count > 0)
        {
            int offset = 0;
            while (offset < _pendingSoulSpawns.Count)
            {
                int chunk = Mathf.Min(MaxSoulsPerBatchPacket, _pendingSoulSpawns.Count - offset);
                using var writer = new FastBufferWriter(4 + chunk * 10, Unity.Collections.Allocator.Temp);
                writer.WriteValueSafe((ushort)chunk);
                for (int i = 0; i < chunk; i++)
                {
                    var item = _pendingSoulSpawns[offset + i];
                    writer.WriteValueSafe(item.SoulId);
                    writer.WriteValueSafe(QuantizeCoord(item.Pos.x));
                    writer.WriteValueSafe(QuantizeCoord(item.Pos.y));
                    writer.WriteValueSafe((ushort)Mathf.Clamp(item.ExpValue, 1, ushort.MaxValue));
                }
                SendToNonHostClients(nm, ExpSoulSpawnMsg, writer);
                offset += chunk;
            }
            _pendingSoulSpawns.Clear();
        }
    }

    private void OnExpSoulCollectReceived(ulong senderId, FastBufferReader reader)
    {
        var nm = NetworkManager.Singleton;
        if (nm != null && nm.IsServer) return;
        if (senderId != NetworkManager.ServerClientId) return;
        if (!reader.TryBeginRead(sizeof(ushort))) return;

        reader.ReadValueSafe(out ushort count);
        ulong lastCollectorForFeedback = ulong.MaxValue;
        for (int i = 0; i < count; i++)
        {
            if (!reader.TryBeginRead(sizeof(int) + 1)) break;
            reader.ReadValueSafe(out int soulId);
            ulong encodedCollector;
            try
            {
                ByteUnpacker.ReadValueBitPacked(reader, out encodedCollector);
            }
            catch (Exception)
            {
                break;
            }
            ulong collectorClientId = encodedCollector == 0UL ? ulong.MaxValue : (encodedCollector - 1UL);
            if (collectorClientId != ulong.MaxValue)
            {
                _expSoulSystem.StartLocalAbsorbAnimation(
                    soulId,
                    collectorClientId,
                    _expSoulMagnetSpeed,
                    _expSoulPickupRadius);
                lastCollectorForFeedback = collectorClientId;
            }
            else
            {
                _expSoulSystem.RemoveLocalView(soulId);
            }
        }

        if (lastCollectorForFeedback != ulong.MaxValue)
        {
            PlaySoulPickupFeedbackLocal(lastCollectorForFeedback);
        }
    }

    private void BroadcastBanner(string title, string subTitle, int styleType)
    {
        var nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsServer || nm.CustomMessagingManager == null) return;

        using var writer = new FastBufferWriter(256, Unity.Collections.Allocator.Temp, 2048);
        writer.WriteValueSafe(title ?? string.Empty);
        writer.WriteValueSafe(subTitle ?? string.Empty);
        writer.WriteValueSafe(styleType);
        SendToNonHostClients(nm, BannerMsg, writer);
    }

    private void OnBannerReceived(ulong senderId, FastBufferReader reader)
    {
        var nm = NetworkManager.Singleton;
        if (nm != null && nm.IsServer) return;
        if (senderId != NetworkManager.ServerClientId) return;

        try
        {
            reader.ReadValueSafe(out string title);
            reader.ReadValueSafe(out string subTitle);
            if (!reader.TryBeginRead(sizeof(int))) return;
            reader.ReadValueSafe(out int styleType);
            _waveHudUI?.ShowCenterBanner(title, subTitle, styleType);
        }
        catch (Exception)
        {
            // 不正パケットは無視
        }
    }

    private void BroadcastSwitchBgm(int bgmIndex)
    {
        var nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsServer || nm.CustomMessagingManager == null) return;

        using var writer = new FastBufferWriter(16, Unity.Collections.Allocator.Temp);
        writer.WriteValueSafe(bgmIndex);
        SendToNonHostClients(nm, SwitchBgmMsg, writer);
    }

    private void OnSwitchBgmReceived(ulong senderId, FastBufferReader reader)
    {
        var nm = NetworkManager.Singleton;
        if (nm != null && nm.IsServer) return;
        if (senderId != NetworkManager.ServerClientId) return;
        if (!reader.TryBeginRead(sizeof(int))) return;

        reader.ReadValueSafe(out int bgmIndex);
        SwitchBgmLocal(bgmIndex);
    }

    private void BroadcastPlaySurvivalSe(SurvivalSeKind kind)
    {
        var nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsServer || nm.CustomMessagingManager == null) return;

        using var writer = new FastBufferWriter(8, Unity.Collections.Allocator.Temp);
        writer.WriteValueSafe((byte)kind);
        SendToNonHostClients(nm, PlaySurvivalSeMsg, writer);
    }

    private void OnPlaySurvivalSeReceived(ulong senderId, FastBufferReader reader)
    {
        var nm = NetworkManager.Singleton;
        if (nm != null && nm.IsServer) return;
        if (senderId != NetworkManager.ServerClientId) return;
        if (!reader.TryBeginRead(sizeof(byte))) return;

        reader.ReadValueSafe(out byte rawKind);
        if (Enum.IsDefined(typeof(SurvivalSeKind), rawKind))
        {
            PlaySurvivalSeLocal((SurvivalSeKind)rawKind);
        }
    }

    private void BroadcastLiveAction(SurvivalLiveActionKind kind, ulong subjectClientId, int param)
    {
        var nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsServer || nm.CustomMessagingManager == null) return;

        using var writer = new FastBufferWriter(24, Unity.Collections.Allocator.Temp);
        writer.WriteValueSafe((byte)kind);
        writer.WriteValueSafe(subjectClientId);
        writer.WriteValueSafe(param);
        SendToNonHostClients(nm, LiveActionMsg, writer);
    }

    private void OnLiveActionReceived(ulong senderId, FastBufferReader reader)
    {
        var nm = NetworkManager.Singleton;
        if (nm != null && nm.IsServer) return;
        if (senderId != NetworkManager.ServerClientId) return;
        if (!reader.TryBeginRead(sizeof(byte) + sizeof(ulong) + sizeof(int))) return;

        reader.ReadValueSafe(out byte rawKind);
        reader.ReadValueSafe(out ulong subjectClientId);
        reader.ReadValueSafe(out int param);
        if (Enum.IsDefined(typeof(SurvivalLiveActionKind), rawKind))
        {
            _liveActionFeedUI?.EnqueueAction((SurvivalLiveActionKind)rawKind, subjectClientId, param);
        }
    }

    private void OnReportUltimateReceived(ulong senderId, FastBufferReader reader)
    {
        if (!IsServerAuthority || !_isGameActive || _hasTriggeredAllDeadEnd) return;
        float now = Time.unscaledTime;
        if (_lastUltimateReportTimeByClient.TryGetValue(senderId, out float lastTime) && now - lastTime < 1.5f)
        {
            return;
        }
        _lastUltimateReportTimeByClient[senderId] = now;
        NotifyLiveActionAllServer(SurvivalLiveActionKind.Ultimate, senderId);
    }

    private void BroadcastShowResult(int reachedWave, int bestWave, bool isNewRecord, bool isClear = false)
    {
        var nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsServer || nm.CustomMessagingManager == null) return;

        using var writer = new FastBufferWriter(36, Unity.Collections.Allocator.Temp);
        writer.WriteValueSafe(reachedWave);
        writer.WriteValueSafe(bestWave);
        writer.WriteValueSafe(isNewRecord);
        writer.WriteValueSafe(isClear);
        SendToNonHostClients(nm, ShowResultMsg, writer);
    }

    private void OnShowResultReceived(ulong senderId, FastBufferReader reader)
    {
        var nm = NetworkManager.Singleton;
        if (nm != null && nm.IsServer) return;
        if (senderId != NetworkManager.ServerClientId) return;
        if (!reader.TryBeginRead(sizeof(int) * 2 + sizeof(bool))) return;

        reader.ReadValueSafe(out int reachedWave);
        reader.ReadValueSafe(out int bestWave);
        reader.ReadValueSafe(out bool isNewRecord);
        bool isClear = false;
        if (reader.TryBeginRead(sizeof(bool)))
        {
            reader.ReadValueSafe(out isClear);
        }
        _hasTriggeredAllDeadEnd = true;
        ShowResultLocal(reachedWave, bestWave, isNewRecord, isClear);
    }

    private static readonly List<ulong> s_nonHostClientIdsScratch = new List<ulong>(8);
    private static readonly ContactFilter2D s_overlapNoFilter = ContactFilter2D.noFilter;

    private static void SendToNonHostClients(
        NetworkManager nm,
        string msgName,
        FastBufferWriter writer,
        NetworkDelivery delivery = NetworkDelivery.ReliableSequenced)
    {
        var clientIds = nm.ConnectedClientsIds;
        bool isHost = nm.IsHost;
        ulong localId = nm.LocalClientId;
        s_nonHostClientIdsScratch.Clear();
        for (int i = 0; i < clientIds.Count; i++)
        {
            ulong clientId = clientIds[i];
            if (isHost && clientId == localId) continue;
            s_nonHostClientIdsScratch.Add(clientId);
        }

        if (s_nonHostClientIdsScratch.Count > 0)
        {
            nm.CustomMessagingManager.SendNamedMessage(msgName, s_nonHostClientIdsScratch, writer, delivery);
        }
    }

    private void GrantBonusExpToPlayerServer(ulong clientId, int expAmount)
    {
        if (!IsServerAuthority || !_isGameActive || _hasTriggeredAllDeadEnd || expAmount <= 0) return;
        var state = EnsurePlayerState(clientId);
        state.AddExperience(expAmount, ScaledBaseExpToNextLevel, ScaledExpIncreasePerLevel, newLevel =>
        {
            HandlePlayerLevelUpReachedServer(clientId, newLevel);
        });
        BroadcastPlayerStates();
        OnPlayerStatesChanged?.Invoke();
    }

    private void ScatterBonusExpSoulsServer(Vector3 center, int soulCount, int expPerSoul)
    {
        if (!IsServerAuthority || !_isGameActive || _hasTriggeredAllDeadEnd || soulCount <= 0) return;
        int safeExp = Mathf.Max(1, expPerSoul);
        int clampedCount = Mathf.Clamp(soulCount, 1, 24);

        for (int i = 0; i < clampedCount; i++)
        {
            float angle = (Mathf.PI * 2f * i) / clampedCount + UnityEngine.Random.Range(-0.25f, 0.25f);
            float radius = UnityEngine.Random.Range(0.6f, 2.4f);
            Vector3 dropPos = new Vector3(
                center.x + Mathf.Cos(angle) * radius,
                center.y + Mathf.Sin(angle) * radius,
                center.z);

            int soulId = _expSoulSystem.SpawnServer(
                dropPos,
                safeExp,
                _expSoulLifetimeSeconds,
                _expSoulSprite,
                out int removedOldestId,
                allowProximityMerge: false);
            if (removedOldestId > 0)
            {
                BroadcastExpSoulCollect(removedOldestId, ulong.MaxValue);
            }
            if (soulId > 0)
            {
                BroadcastExpSoulSpawn(soulId, dropPos, safeExp);
            }
        }
    }

    private void GrantBonusUpgradeChoiceToPlayerServer(ulong clientId, SurvivalUpgradeRarity minRarity, bool bossChestOnly = false)
    {
        if (!IsServerAuthority || !_isGameActive || _hasTriggeredAllDeadEnd) return;
        var state = EnsurePlayerState(clientId);
        state.Stats.EventsWon++;
        BroadcastPlayerStates();
        OnPlayerStatesChanged?.Invoke();

        SendBonusUpgradeToPlayerServer(clientId, state.Level, minRarity, bossChestOnly);
    }

    private void GrantTeamBonusUpgradeChoiceServer(SurvivalUpgradeRarity minRarity, bool includeIncapacitated)
    {
        if (!IsServerAuthority || !_isGameActive || _hasTriggeredAllDeadEnd) return;
        var agents = SurvivalPlayerAgent.ActiveAgents;
        for (int i = 0; i < agents.Count; i++)
        {
            var agent = agents[i];
            if (agent == null) continue;
            var state = EnsurePlayerState(agent.OwnerClientId);
            if (!includeIncapacitated && state.IsIncapacitated) continue;

            state.Stats.EventsWon++;
            SendBonusUpgradeToPlayerServer(agent.OwnerClientId, state.Level, minRarity);
        }
        BroadcastPlayerStates();
        OnPlayerStatesChanged?.Invoke();
    }

    private void SendBonusUpgradeToPlayerServer(ulong targetClientId, int displayLevel, SurvivalUpgradeRarity minRarity, bool bossChestOnly = false)
    {
        GrantPendingUpgradeToClient(targetClientId);
        var nm = NetworkManager.Singleton;
        bool isHostLocal = nm == null || !nm.IsListening || (nm.IsHost && targetClientId == nm.LocalClientId);
        if (isHostLocal)
        {
            EnqueueLevelUpChoiceLocally(displayLevel, minRarity, bossChestOnly);
            return;
        }

        if (nm.CustomMessagingManager == null) return;
        using var writer = new FastBufferWriter(16, Unity.Collections.Allocator.Temp);
        writer.WriteValueSafe(displayLevel);
        writer.WriteValueSafe((byte)minRarity);
        writer.WriteValueSafe(bossChestOnly);
        nm.CustomMessagingManager.SendNamedMessage(BonusUpgradeMsg, targetClientId, writer, NetworkDelivery.ReliableSequenced);
    }

    private void OnBonusUpgradeReceived(ulong senderId, FastBufferReader reader)
    {
        var nm = NetworkManager.Singleton;
        if (nm != null && nm.IsServer) return;
        if (senderId != NetworkManager.ServerClientId) return;
        if (!reader.TryBeginRead(sizeof(int) + sizeof(byte))) return;

        reader.ReadValueSafe(out int displayLevel);
        reader.ReadValueSafe(out byte rarityByte);
        bool bossChestOnly = false;
        if (reader.TryBeginRead(sizeof(bool)))
        {
            reader.ReadValueSafe(out bossChestOnly);
        }
        EnqueueLevelUpChoiceLocally(displayLevel, (SurvivalUpgradeRarity)rarityByte, bossChestOnly);
    }

    private void SendRequestRerollToServer()
    {
        var nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsClient || nm.CustomMessagingManager == null) return;

        using var writer = new FastBufferWriter(8, Unity.Collections.Allocator.Temp);
        writer.WriteValueSafe((byte)1);
        nm.CustomMessagingManager.SendNamedMessage(RequestRerollMsg, NetworkManager.ServerClientId, writer, NetworkDelivery.ReliableSequenced);
    }

    private void OnRequestRerollReceived(ulong senderId, FastBufferReader reader)
    {
        if (!IsServerAuthority) return;
        var state = EnsurePlayerState(senderId);
        if (state.TryConsumeRerollToken())
        {
            BroadcastPlayerStates();
            OnPlayerStatesChanged?.Invoke();
        }
    }

    private void HealAllPlayersFromEventServer(int healAmount, bool reviveIncapacitated)
    {
        if (!IsServerAuthority || !_enablePlayerHealth) return;
        var agents = SurvivalPlayerAgent.ActiveAgents;
        for (int i = 0; i < agents.Count; i++)
        {
            var agent = agents[i];
            if (agent == null) continue;
            var state = EnsurePlayerState(agent.OwnerClientId);

            if (state.IsIncapacitated && reviveIncapacitated)
            {
                state.Revive(0.5f, _bleedoutSeconds);
                agent.ApplyState(state);
                agent.OnRevivedEffect(2.0f);
                BroadcastPlayerRevived(agent.OwnerClientId);
                OnPlayerHealthChanged?.Invoke(agent.OwnerClientId, state.CurrentHp, state.MaxHp);
            }
            else if (healAmount > 0 && state.Heal(healAmount))
            {
                OnPlayerHealthChanged?.Invoke(agent.OwnerClientId, state.CurrentHp, state.MaxHp);
            }
        }
        BroadcastPlayerStates();
        OnPlayerStatesChanged?.Invoke();
    }

    private void PublishWorldEventSnapshotServer(SurvivalWorldEventSnapshot snapshot)
    {
        _eventDirector.ApplySnapshotLocal(in snapshot, _eventCatalog);
        OnWorldEventSnapshotUpdated?.Invoke(snapshot);

        var nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsServer || nm.CustomMessagingManager == null) return;

        using var writer = new FastBufferWriter(64, Unity.Collections.Allocator.Temp);
        snapshot.WriteTo(writer);
        SendToNonHostClients(nm, WorldEventMsg, writer);
    }

    private void OnWorldEventReceived(ulong senderId, FastBufferReader reader)
    {
        var nm = NetworkManager.Singleton;
        if (nm != null && nm.IsServer) return;
        if (senderId != NetworkManager.ServerClientId) return;

        try
        {
            SurvivalWorldEventSnapshot snapshot = SurvivalWorldEventSnapshot.ReadFrom(reader);
            _eventDirector.ApplySnapshotLocal(in snapshot, _eventCatalog);
            OnWorldEventSnapshotUpdated?.Invoke(snapshot);
        }
        catch (Exception)
        {
            // 不正パケットは無視
        }
    }

    private readonly Stack<List<Collider2D>> _overlapListPool = new Stack<List<Collider2D>>(4);
    private readonly Stack<HashSet<GameObject>> _hitObjectSetPool = new Stack<HashSet<GameObject>>(4);
    private readonly Stack<List<Vector3>> _targetPosListPool = new Stack<List<Vector3>>(2);

    private List<Collider2D> RentOverlapList()
    {
        var list = _overlapListPool.Count > 0 ? _overlapListPool.Pop() : new List<Collider2D>(32);
        list.Clear();
        return list;
    }

    private void ReturnOverlapList(List<Collider2D> list)
    {
        list.Clear();
        _overlapListPool.Push(list);
    }

    private HashSet<GameObject> RentHitObjectSet()
    {
        var set = _hitObjectSetPool.Count > 0 ? _hitObjectSetPool.Pop() : new HashSet<GameObject>();
        set.Clear();
        return set;
    }

    private void ReturnHitObjectSet(HashSet<GameObject> set)
    {
        set.Clear();
        _hitObjectSetPool.Push(set);
    }

    private List<Vector3> RentTargetPosList()
    {
        var list = _targetPosListPool.Count > 0 ? _targetPosListPool.Pop() : new List<Vector3>(10);
        list.Clear();
        return list;
    }

    private void ReturnTargetPosList(List<Vector3> list)
    {
        list.Clear();
        _targetPosListPool.Push(list);
    }

    /// <summary>
    /// 死体爆破などのスキル範囲爆発をサーバー権威で実行し、全クライアントへ爆風VFXを同期する。
    /// </summary>
    public void TriggerSkillExplosionServer(
        Vector3 position,
        float radius,
        float rawDamage,
        ulong attackerClientId,
        GameObject ignoreObject = null)
    {
        TriggerRadialShockwaveServer(
            position,
            radius,
            rawDamage,
            1.3f,
            attackerClientId,
            SkillVfxKind.Explosion,
            ignoreObject);
    }

    public void TriggerRadialShockwaveServer(
        Vector3 position,
        float radius,
        float rawDamage,
        float knockbackCharge,
        ulong attackerClientId,
        SkillVfxKind vfxKind,
        GameObject ignoreObject = null,
        float extraParam = 0f)
    {
        if (!IsServerAuthority || !_isGameActive || _hasTriggeredAllDeadEnd) return;
        float safeRadius = Mathf.Max(0.5f, radius);

        PlaySkillVfxLocal(vfxKind, position, position, safeRadius, attackerClientId, extraParam);
        BroadcastSkillVfx(vfxKind, position, position, safeRadius, attackerClientId, extraParam);

        // HeatVent の OverHeat 冷却はゲームプレイ状態変更のため Reliable で対象クライアントへ確実に通知する
        if (vfxKind == SkillVfxKind.HeatVent && extraParam > 0f)
        {
            SendHeatVentCoolDownServer(attackerClientId, extraParam);
        }

        var hits = RentOverlapList();
        var hitSet = RentHitObjectSet();
        try
        {
            int hitCount = Physics2D.OverlapCircle(position, safeRadius, s_overlapNoFilter, hits);

            for (int i = 0; i < hitCount; i++)
            {
                Collider2D col = hits[i];
                if (col == null) continue;

                GameObject targetGo = LightweightEnemyHandle.ResolveRootObject(col);
                if (targetGo == null || targetGo == ignoreObject) continue;
                if (targetGo.CompareTag("Player")) continue;
                if (!hitSet.Add(targetGo)) continue;

                EnemyTakeDamage takeDamage = targetGo.GetComponent<EnemyTakeDamage>();
                if (takeDamage == null || takeDamage.IsDead) continue;

                if (knockbackCharge > 0f && targetGo.TryGetComponent<EnemyKnockBack>(out var knockBack))
                {
                    knockBack.SetDirectionAndForce((Vector2)position, knockbackCharge, false, false);
                }
                takeDamage.ApplySurvivalSkillDamageServer(rawDamage, attackerClientId);
            }
        }
        finally
        {
            ReturnOverlapList(hits);
            ReturnHitObjectSet(hitSet);
        }
    }

    public void TriggerThunderStrikesServer(
        Vector3 anchorPos,
        int strikeCount,
        float impactRadius,
        float rawDamage,
        ulong attackerClientId,
        SkillVfxKind vfxKind = SkillVfxKind.ThunderStrike,
        float searchRadius = 7.5f,
        bool fillRemainingInRing = false)
    {
        if (!IsServerAuthority || !_isGameActive || _hasTriggeredAllDeadEnd) return;
        int safeCount = Mathf.Clamp(strikeCount, 1, 10);
        float safeRadius = Mathf.Max(0.8f, impactRadius);

        var targets = RentTargetPosList();
        var hits = RentOverlapList();
        var seen = RentHitObjectSet();
        try
        {
            targets.Add(anchorPos);
            if (safeCount > 1)
            {
                int nearbyCount = Physics2D.OverlapCircle(anchorPos, Mathf.Max(4f, searchRadius), s_overlapNoFilter, hits);
                for (int i = 0; i < nearbyCount && targets.Count < safeCount; i++)
                {
                    var col = hits[i];
                    if (col == null) continue;
                    GameObject go = LightweightEnemyHandle.ResolveRootObject(col);
                    if (go == null || go.CompareTag("Player") || !seen.Add(go)) continue;
                    var dmg = go.GetComponent<EnemyTakeDamage>();
                    if (dmg == null || dmg.IsDead) continue;
                    if (Vector2.Distance(go.transform.position, anchorPos) < 1.2f) continue;
                    targets.Add(go.transform.position);
                }

                if (fillRemainingInRing && targets.Count < safeCount)
                {
                    int remaining = safeCount - targets.Count;
                    float ringRadius = Mathf.Max(2.6f, safeRadius * 1.35f);
                    float baseAngle = UnityEngine.Random.Range(0f, Mathf.PI * 2f);
                    for (int r = 0; r < remaining; r++)
                    {
                        float ang = baseAngle + (Mathf.PI * 2f * r / remaining);
                        Vector3 pos = anchorPos + new Vector3(Mathf.Cos(ang) * ringRadius, Mathf.Sin(ang) * ringRadius, 0f);
                        targets.Add(pos);
                    }
                }
            }

            for (int s = 0; s < targets.Count; s++)
            {
                Vector3 strikePos = targets[s];
                PlaySkillVfxLocal(vfxKind, strikePos, strikePos, safeRadius, attackerClientId, 0f);
                BroadcastSkillVfx(vfxKind, strikePos, strikePos, safeRadius, attackerClientId, 0f);

                hits.Clear();
                int hitCount = Physics2D.OverlapCircle(strikePos, safeRadius, s_overlapNoFilter, hits);
                seen.Clear();
                for (int i = 0; i < hitCount; i++)
                {
                    var col = hits[i];
                    if (col == null) continue;
                    GameObject go = LightweightEnemyHandle.ResolveRootObject(col);
                    if (go == null || go.CompareTag("Player") || !seen.Add(go)) continue;
                    var dmg = go.GetComponent<EnemyTakeDamage>();
                    if (dmg == null || dmg.IsDead) continue;
                    dmg.ApplySurvivalSkillDamageServer(rawDamage, attackerClientId);
                }
            }
        }
        finally
        {
            ReturnTargetPosList(targets);
            ReturnOverlapList(hits);
            ReturnHitObjectSet(seen);
        }
    }

    public void TriggerChainSparkServer(
        Vector3 originPos,
        int chainCount,
        float chainRange,
        float rawDamage,
        ulong attackerClientId,
        bool chainAllInRange = false,
        SkillVfxKind vfxKind = SkillVfxKind.ChainSpark,
        float slowSpeedMultiplier = 1f,
        float slowDurationSeconds = 0f)
    {
        if (!IsServerAuthority || !_isGameActive || _hasTriggeredAllDeadEnd) return;
        int safeChains = chainAllInRange ? 24 : Mathf.Clamp(chainCount, 1, 8);
        float safeRange = Mathf.Max(1.5f, chainRange);
        bool applySlow = slowDurationSeconds > 0f && slowSpeedMultiplier < 0.999f;

        var visited = RentHitObjectSet();
        var nearby = RentOverlapList();
        try
        {
            Vector3 currentPos = originPos;

            for (int step = 0; step < safeChains; step++)
            {
                nearby.Clear();
                int nearbyCount = Physics2D.OverlapCircle(currentPos, safeRange, s_overlapNoFilter, nearby);
                GameObject bestTarget = null;
                float bestDistSqr = float.MaxValue;

                for (int i = 0; i < nearbyCount; i++)
                {
                    var col = nearby[i];
                    if (col == null) continue;
                    GameObject go = LightweightEnemyHandle.ResolveRootObject(col);
                    if (go == null || go.CompareTag("Player") || visited.Contains(go)) continue;
                    var dmg = go.GetComponent<EnemyTakeDamage>();
                    if (dmg == null || dmg.IsDead) continue;

                    float dSqr = ((Vector2)go.transform.position - (Vector2)currentPos).sqrMagnitude;
                    if (step == 0 && dSqr < 0.04f)
                    {
                        visited.Add(go);
                        if (applySlow && go.TryGetComponent<EnemyMove>(out var originMove))
                        {
                            originMove.ApplySlowServer(slowSpeedMultiplier, slowDurationSeconds);
                        }
                        continue;
                    }
                    if (dSqr < bestDistSqr)
                    {
                        bestDistSqr = dSqr;
                        bestTarget = go;
                    }
                }

                if (bestTarget == null) break;

                visited.Add(bestTarget);
                Vector3 nextPos = bestTarget.transform.position;
                PlaySkillVfxLocal(vfxKind, currentPos, nextPos, 0.5f, attackerClientId, 0f);
                BroadcastSkillVfx(vfxKind, currentPos, nextPos, 0.5f, attackerClientId, 0f);

                if (applySlow && bestTarget.TryGetComponent<EnemyMove>(out var targetMove))
                {
                    targetMove.ApplySlowServer(slowSpeedMultiplier, slowDurationSeconds);
                }

                if (bestTarget.TryGetComponent<EnemyTakeDamage>(out var takeDamage) && !takeDamage.IsDead)
                {
                    takeDamage.ApplySurvivalSkillDamageServer(rawDamage, attackerClientId);
                }
                currentPos = nextPos;
            }
        }
        finally
        {
            ReturnHitObjectSet(visited);
            ReturnOverlapList(nearby);
        }
    }

    /// <summary>
    /// 回復弾スキル: 射撃の扇形範囲内にいる味方プレイヤー（自分以外）へ弾を当てるとHPを少し回復する。
    /// </summary>
    public void TriggerHealingShotServer(
        ulong shooterClientId,
        Vector3 origin,
        Vector2 direction,
        float chargeRatio01,
        int healAmount,
        string skillId,
        float cooldownSeconds)
    {
        if (!IsServerAuthority || !_isGameActive || _hasTriggeredAllDeadEnd) return;
        if (healAmount <= 0) return;

        var shooterState = GetPlayerState(shooterClientId);
        if (shooterState == null) return;

        Vector2 dir = direction.sqrMagnitude > 0.0001f ? direction.normalized : Vector2.right;
        float rangeMul = Mathf.Clamp(shooterState.Upgrades.ShotRangeMultiplier, 0.4f, 2.5f);
        float spreadMul = Mathf.Clamp(shooterState.Upgrades.ShotSpreadMultiplier, 0.25f, 3.0f);
        float effectiveRange = Mathf.Lerp(7f, 15f, Mathf.Clamp01(chargeRatio01)) * rangeMul;
        float halfAngleDeg = Mathf.Clamp(Mathf.Lerp(90f, 25f, Mathf.Clamp01(chargeRatio01)) * spreadMul, 12f, 165f) * 0.5f;

        var agents = SurvivalPlayerAgent.ActiveAgents;
        bool healedAny = false;
        bool consumedCd = false;

        for (int i = 0; i < agents.Count; i++)
        {
            var allyAgent = agents[i];
            if (allyAgent == null || allyAgent.OwnerClientId == shooterClientId) continue;

            var allyState = GetPlayerState(allyAgent.OwnerClientId);
            if (allyState == null || allyState.IsIncapacitated || allyState.CurrentHp >= allyState.MaxHp) continue;

            Vector2 toAlly = (Vector2)allyAgent.transform.position - (Vector2)origin;
            float dist = toAlly.magnitude;
            if (dist > effectiveRange + 0.8f) continue;

            if (dist > 0.35f)
            {
                float angle = Vector2.Angle(dir, toAlly / dist);
                if (angle > halfAngleDeg + 8f) continue;
            }

            if (!consumedCd)
            {
                if (!shooterState.TryConsumeSkillCooldown(skillId, cooldownSeconds))
                {
                    return;
                }
                consumedCd = true;
            }

            if (allyState.Heal(healAmount))
            {
                healedAny = true;
                allyAgent.ApplyState(allyState);
                NotifyPlayerHealthChangedServer(allyState.ClientId);
                PlaySkillVfxLocal(SkillVfxKind.HealPulse, allyAgent.transform.position, allyAgent.transform.position, 1.35f, shooterClientId, 0f);
                BroadcastSkillVfx(SkillVfxKind.HealPulse, allyAgent.transform.position, allyAgent.transform.position, 1.35f, shooterClientId, 0f);
            }
        }

        if (healedAny)
        {
            BroadcastPlayerStates();
            OnPlayerStatesChanged?.Invoke();
        }
    }

    /// <summary>
    /// 炎属性スキル: 命中地点周辺の敵を炎上させ、継続ダメージ（やけど）を付与する。
    /// </summary>
    public void TriggerFlameShotServer(
        Vector3 hitPos,
        float radius,
        float durationSeconds,
        float damagePerTick,
        float tickInterval,
        ulong attackerClientId)
    {
        if (!IsServerAuthority || !_isGameActive || _hasTriggeredAllDeadEnd) return;
        float safeRadius = Mathf.Max(1.0f, radius);

        PlaySkillVfxLocal(SkillVfxKind.FlameBurn, hitPos, hitPos, safeRadius, attackerClientId, durationSeconds);
        BroadcastSkillVfx(SkillVfxKind.FlameBurn, hitPos, hitPos, safeRadius, attackerClientId, durationSeconds);

        var hits = RentOverlapList();
        var seen = RentHitObjectSet();
        try
        {
            int count = Physics2D.OverlapCircle(hitPos, safeRadius, s_overlapNoFilter, hits);
            for (int i = 0; i < count; i++)
            {
                var col = hits[i];
                if (col == null) continue;
                GameObject go = LightweightEnemyHandle.ResolveRootObject(col);
                if (go == null || go.CompareTag("Player") || !seen.Add(go)) continue;
                if (!go.TryGetComponent<EnemyTakeDamage>(out var dmg) || dmg.IsDead) continue;

                var status = SurvivalEnemyStatusEffect.EnsureAttached(go);
                status?.ApplyBurnServer(durationSeconds, damagePerTick, tickInterval, attackerClientId);
            }
        }
        finally
        {
            ReturnOverlapList(hits);
            ReturnHitObjectSet(seen);
        }
    }

    /// <summary>
    /// 氷属性スキル: 命中地点周辺の敵を凍らせ、移動速度低下＋追加氷ダメージを付与する。
    /// </summary>
    public void TriggerFrostShotServer(
        Vector3 hitPos,
        float radius,
        float durationSeconds,
        float slowSpeedMultiplier,
        float impactDamage,
        ulong attackerClientId)
    {
        if (!IsServerAuthority || !_isGameActive || _hasTriggeredAllDeadEnd) return;
        float safeRadius = Mathf.Max(1.0f, radius);

        PlaySkillVfxLocal(SkillVfxKind.FrostChill, hitPos, hitPos, safeRadius, attackerClientId, durationSeconds);
        BroadcastSkillVfx(SkillVfxKind.FrostChill, hitPos, hitPos, safeRadius, attackerClientId, durationSeconds);

        var hits = RentOverlapList();
        var seen = RentHitObjectSet();
        try
        {
            int count = Physics2D.OverlapCircle(hitPos, safeRadius, s_overlapNoFilter, hits);
            for (int i = 0; i < count; i++)
            {
                var col = hits[i];
                if (col == null) continue;
                GameObject go = LightweightEnemyHandle.ResolveRootObject(col);
                if (go == null || go.CompareTag("Player") || !seen.Add(go)) continue;
                if (!go.TryGetComponent<EnemyTakeDamage>(out var dmg) || dmg.IsDead) continue;

                var status = SurvivalEnemyStatusEffect.EnsureAttached(go);
                status?.ApplyFrostServer(durationSeconds, slowSpeedMultiplier);
                if (impactDamage > 0f)
                {
                    dmg.ApplySurvivalSkillDamageServer(impactDamage, attackerClientId);
                }
            }
        }
        finally
        {
            ReturnOverlapList(hits);
            ReturnHitObjectSet(seen);
        }
    }

    public void PlayEnemyStatusTickVfxServer(SkillVfxKind vfxKind, Vector3 pos, float radius, ulong attackerClientId)
    {
        if (!IsServerAuthority || !_isGameActive) return;
        PlaySkillVfxLocal(vfxKind, pos, pos, radius, attackerClientId, 0f);
        BroadcastSkillVfx(vfxKind, pos, pos, radius, attackerClientId, 0f);
    }

    private void OnReportShotReceived(ulong senderId, FastBufferReader reader)
    {
        if (!IsServerAuthority || !_isGameActive || _hasTriggeredAllDeadEnd) return;
        if (IsPlayerIncapacitated(senderId)) return;
        if (!reader.TryBeginRead(sizeof(float) * 9 + sizeof(bool) * 3)) return;

        float now = Time.unscaledTime;
        if (_lastShotReportTimeByClient.TryGetValue(senderId, out float lastShot) && now - lastShot < 0.05f)
        {
            return;
        }
        _lastShotReportTimeByClient[senderId] = now;

        reader.ReadValueSafe(out Vector3 origin);
        reader.ReadValueSafe(out Vector2 direction);
        reader.ReadValueSafe(out float chargeRatio01);
        reader.ReadValueSafe(out bool isFullCharge);
        reader.ReadValueSafe(out bool isNoCharge);
        reader.ReadValueSafe(out bool hasHitEnemy);
        reader.ReadValueSafe(out Vector3 firstHitPosition);

        var agent = SurvivalPlayerAgent.FindByClientId(senderId);
        if (agent != null)
        {
            origin = agent.transform.position;
        }
        chargeRatio01 = Mathf.Clamp01(chargeRatio01);
        if (hasHitEnemy)
        {
            Vector3 diff = firstHitPosition - origin;
            if (diff.sqrMagnitude > 25f * 25f)
            {
                firstHitPosition = origin + diff.normalized * 25f;
            }
        }

        NotifyPlayerShotFiredServer(
            senderId,
            origin,
            direction,
            chargeRatio01,
            isFullCharge,
            isNoCharge,
            hasHitEnemy,
            firstHitPosition);
    }

    private void OnReportOverHeatReceived(ulong senderId, FastBufferReader reader)
    {
        if (!IsServerAuthority || !_isGameActive || _hasTriggeredAllDeadEnd) return;
        if (IsPlayerIncapacitated(senderId)) return;
        if (!reader.TryBeginRead(sizeof(float) * 3)) return;

        float now = Time.unscaledTime;
        if (_lastOverHeatReportTimeByClient.TryGetValue(senderId, out float lastOh) && now - lastOh < 1.0f)
        {
            return;
        }
        _lastOverHeatReportTimeByClient[senderId] = now;

        reader.ReadValueSafe(out Vector3 position);
        var agent = SurvivalPlayerAgent.FindByClientId(senderId);
        if (agent != null)
        {
            position = agent.transform.position;
        }

        var ev = new SurvivalOverHeatEvent(senderId, position);
        _combatEventBus.PublishOverHeatServer(in ev, _upgradeCatalog, BuildUpgradeContextForPlayerServer);
    }

    private void SendHeatVentCoolDownServer(ulong targetClientId, float ratio)
    {
        if (ratio <= 0f) return;
        var nm = NetworkManager.Singleton;
        bool isHostLocal = nm == null || !nm.IsListening || (nm.IsHost && targetClientId == nm.LocalClientId);
        if (isHostLocal)
        {
            ApplyHeatVentCoolDownLocal(targetClientId, ratio);
            return;
        }

        if (nm.CustomMessagingManager == null) return;
        using var writer = new FastBufferWriter(16, Unity.Collections.Allocator.Temp);
        writer.WriteValueSafe(ratio);
        nm.CustomMessagingManager.SendNamedMessage(HeatVentCoolDownMsg, targetClientId, writer, NetworkDelivery.Reliable);
    }

    private void OnHeatVentCoolDownReceived(ulong senderId, FastBufferReader reader)
    {
        var nm = NetworkManager.Singleton;
        if (nm != null && nm.IsServer) return;
        if (senderId != NetworkManager.ServerClientId) return;
        if (!reader.TryBeginRead(sizeof(float))) return;

        reader.ReadValueSafe(out float ratio);
        if (nm != null)
        {
            ApplyHeatVentCoolDownLocal(nm.LocalClientId, Mathf.Clamp01(ratio));
        }
    }

    private static void ApplyHeatVentCoolDownLocal(ulong clientId, float ratio)
    {
        var agent = SurvivalPlayerAgent.FindByClientId(clientId);
        if (agent != null && agent.IsLocalPlayer)
        {
            var overHeat = agent.GetComponentInChildren<OverHeat>(true);
            overHeat?.CoolDownByRatio(ratio);
        }
    }

    private void BroadcastSkillVfx(SkillVfxKind kind, Vector3 posA, Vector3 posB, float radius, ulong subjectClientId, float extraParam)
    {
        var nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsServer || nm.CustomMessagingManager == null) return;

        // 連鎖爆発・チェインスパーク等の大量同時発動時にWSS/Relayバーストを防ぐため、1フレーム最大件数に制限して1パケットへ集約する
        if (_pendingSkillVfx.Count >= MaxSkillVfxPerBatchFrame) return;

        _pendingSkillVfx.Add(new PendingSkillVfxMsg
        {
            Kind = (byte)kind,
            PosA = posA,
            PosB = posB,
            Radius = radius,
            SubjectClientId = subjectClientId,
            ExtraParam = extraParam
        });
    }

    private void FlushPendingSkillVfxMessages()
    {
        int count = _pendingSkillVfx.Count;
        if (count == 0) return;

        if (IsWebSocketTransport())
        {
            float now = Time.unscaledTime;
            if (now < _nextSkillVfxFlushTime) return;
            _nextSkillVfxFlushTime = now + 0.066f;
        }

        var nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsServer || nm.CustomMessagingManager == null)
        {
            _pendingSkillVfx.Clear();
            return;
        }

        int cap = 4 + count * 21;
        using var writer = new FastBufferWriter(cap, Unity.Collections.Allocator.Temp, Mathf.Max(cap, 512));
        writer.WriteValueSafe((ushort)count);
        for (int i = 0; i < count; i++)
        {
            var vfx = _pendingSkillVfx[i];
            writer.WriteValueSafe(vfx.Kind);
            writer.WriteValueSafe(QuantizeCoord(vfx.PosA.x));
            writer.WriteValueSafe(QuantizeCoord(vfx.PosA.y));
            writer.WriteValueSafe(QuantizeCoord(vfx.PosB.x));
            writer.WriteValueSafe(QuantizeCoord(vfx.PosB.y));
            writer.WriteValueSafe((byte)Mathf.Clamp(Mathf.RoundToInt(vfx.Radius * 10f), 0, byte.MaxValue));
            ulong encodedSubject = vfx.SubjectClientId == ulong.MaxValue ? 0UL : (vfx.SubjectClientId + 1UL);
            BytePacker.WriteValueBitPacked(writer, encodedSubject);
            writer.WriteValueSafe((short)Mathf.Clamp(Mathf.RoundToInt(vfx.ExtraParam * 100f), short.MinValue, short.MaxValue));
        }
        _pendingSkillVfx.Clear();

        // VFX演出はReliableパイプラインを圧迫しないようUnreliableで1パケット送信する
        SendToNonHostClients(nm, SkillVfxMsg, writer, NetworkDelivery.Unreliable);
    }

    private void OnSkillVfxReceived(ulong senderId, FastBufferReader reader)
    {
        var nm = NetworkManager.Singleton;
        if (nm != null && nm.IsServer) return;
        if (senderId != NetworkManager.ServerClientId) return;
        if (!reader.TryBeginRead(sizeof(ushort))) return;

        reader.ReadValueSafe(out ushort count);
        for (int i = 0; i < count; i++)
        {
            if (!reader.TryBeginRead(10)) break;
            reader.ReadValueSafe(out byte kindByte);
            reader.ReadValueSafe(out short qAx);
            reader.ReadValueSafe(out short qAy);
            reader.ReadValueSafe(out short qBx);
            reader.ReadValueSafe(out short qBy);
            reader.ReadValueSafe(out byte radiusQ);
            if (!reader.TryBeginRead(1)) break;
            ulong encodedSubject;
            try
            {
                ByteUnpacker.ReadValueBitPacked(reader, out encodedSubject);
            }
            catch (Exception)
            {
                break;
            }
            if (!reader.TryBeginRead(sizeof(short))) break;
            reader.ReadValueSafe(out short extraQ);
            Vector3 posA = new Vector3(qAx * 0.01f, qAy * 0.01f, 0f);
            Vector3 posB = new Vector3(qBx * 0.01f, qBy * 0.01f, 0f);
            ulong subjectClientId = encodedSubject == 0UL ? ulong.MaxValue : (encodedSubject - 1UL);
            PlaySkillVfxLocal((SkillVfxKind)kindByte, posA, posB, radiusQ * 0.1f, subjectClientId, extraQ * 0.01f);
        }
    }

    private void HandleSkillCooldownTriggeredServer(ulong clientId, string skillId, float cooldownSeconds)
    {
        if (!IsServerAuthority || string.IsNullOrEmpty(skillId) || cooldownSeconds <= 0f) return;

        var nm = NetworkManager.Singleton;
        bool isHostLocal = nm == null || !nm.IsListening || (nm.IsHost && clientId == nm.LocalClientId);
        if (isHostLocal)
        {
            GetPlayerState(clientId)?.RecordLocalSkillCooldown(skillId, cooldownSeconds);
            return;
        }

        if (nm == null || !nm.IsListening || nm.CustomMessagingManager == null) return;
        using var writer = new FastBufferWriter(128, Unity.Collections.Allocator.Temp, 512);
        writer.WriteValueSafe(skillId);
        writer.WriteValueSafe(cooldownSeconds);
        nm.CustomMessagingManager.SendNamedMessage(SkillCooldownMsg, clientId, writer, NetworkDelivery.Reliable);
    }

    private void OnSkillCooldownReceived(ulong senderId, FastBufferReader reader)
    {
        var nm = NetworkManager.Singleton;
        if (nm != null && nm.IsServer) return;
        if (senderId != NetworkManager.ServerClientId) return;

        try
        {
            reader.ReadValueSafe(out string skillId);
            if (!reader.TryBeginRead(sizeof(float))) return;
            reader.ReadValueSafe(out float cooldownSeconds);
            GetLocalPlayerState()?.RecordLocalSkillCooldown(skillId, cooldownSeconds);
        }
        catch (Exception)
        {
            // 不正パケットは無視
        }
    }

    private void PlaySkillVfxLocal(SkillVfxKind kind, Vector3 posA, Vector3 posB, float radius, ulong subjectClientId, float extraParam)
    {
        switch (kind)
        {
            case SkillVfxKind.Explosion:
                SurvivalExplosionRingVfx.Spawn(posA, radius);
                PlayBombEffectAndSeLocal(posA, 0.65f);
                break;

            case SkillVfxKind.ThunderStrike:
                SurvivalLightningVfx.SpawnThunderPillar(posA, radius);
                PlayBombEffectAndSeLocal(posA, 0.55f);
                break;

            case SkillVfxKind.VioletThunderStrike:
                SurvivalLightningVfx.SpawnVioletThunderPillar(posA, radius);
                PlayBombEffectAndSeLocal(posA, 0.65f);
                break;

            case SkillVfxKind.ChainSpark:
                SurvivalLightningVfx.SpawnChainSpark(posA, posB);
                break;

            case SkillVfxKind.GoldenChainSpark:
                SurvivalLightningVfx.SpawnGoldenChainSpark(posA, posB);
                break;

            case SkillVfxKind.BackBlast:
                SurvivalExplosionRingVfx.Spawn(posA, radius, new Color(0.28f, 0.85f, 1.0f, 0.92f));
                PlayBombEffectAndSeLocal(posA, 0.50f);
                break;

            case SkillVfxKind.CrimsonNova:
                SurvivalLightningVfx.SpawnCrimsonNovaBurst(posA, radius);
                PlayBombEffectAndSeLocal(posA, 0.72f);
                break;

            case SkillVfxKind.ZeroShockwave:
                SurvivalExplosionRingVfx.Spawn(posA, radius, new Color(0.75f, 0.97f, 1.0f, 0.96f));
                SurvivalExplosionRingVfx.Spawn(posA, radius * 0.72f, new Color(0.95f, 0.99f, 1.0f, 0.95f));
                PlayBombEffectAndSeLocal(posA, 0.65f);
                break;

            case SkillVfxKind.HeatVent:
                SurvivalExplosionRingVfx.Spawn(posA, radius, new Color(1.0f, 0.30f, 0.16f, 0.95f));
                PlayBombEffectAndSeLocal(posA, 0.72f);
                break;

            case SkillVfxKind.HealPulse:
                SurvivalExplosionRingVfx.Spawn(posA, radius, new Color(0.32f, 0.96f, 0.56f, 0.90f));
                break;

            case SkillVfxKind.FlameBurn:
                SurvivalExplosionRingVfx.Spawn(posA, radius, new Color(1.0f, 0.38f, 0.10f, 0.72f));
                if (extraParam > 0.1f)
                {
                    ApplyBurnVisualToEnemiesInRadiusLocal(posA, radius, extraParam);
                }
                break;

            case SkillVfxKind.FrostChill:
                SurvivalExplosionRingVfx.Spawn(posA, radius, new Color(0.42f, 0.88f, 1.0f, 0.72f));
                if (extraParam > 0.1f)
                {
                    ApplyFrostVisualToEnemiesInRadiusLocal(posA, radius, extraParam);
                }
                break;
        }
    }

    private void ApplyBurnVisualToEnemiesInRadiusLocal(Vector3 center, float radius, float durationSeconds)
    {
        float safeRadius = Mathf.Max(1.0f, radius);
        var hits = RentOverlapList();
        var seen = RentHitObjectSet();
        try
        {
            int count = Physics2D.OverlapCircle(center, safeRadius, s_overlapNoFilter, hits);
            for (int i = 0; i < count; i++)
            {
                var col = hits[i];
                if (col == null) continue;
                GameObject go = LightweightEnemyHandle.ResolveRootObject(col);
                if (go == null || go.CompareTag("Player") || !seen.Add(go)) continue;
                if (!go.TryGetComponent<EnemyTakeDamage>(out var dmg) || dmg.IsDead) continue;

                SurvivalEnemyStatusEffect.EnsureAttached(go)?.PlayBurnVisualLocal(durationSeconds);
            }
        }
        finally
        {
            ReturnOverlapList(hits);
            ReturnHitObjectSet(seen);
        }
    }

    private void ApplyFrostVisualToEnemiesInRadiusLocal(Vector3 center, float radius, float durationSeconds)
    {
        float safeRadius = Mathf.Max(1.0f, radius);
        var hits = RentOverlapList();
        var seen = RentHitObjectSet();
        try
        {
            int count = Physics2D.OverlapCircle(center, safeRadius, s_overlapNoFilter, hits);
            for (int i = 0; i < count; i++)
            {
                var col = hits[i];
                if (col == null) continue;
                GameObject go = LightweightEnemyHandle.ResolveRootObject(col);
                if (go == null || go.CompareTag("Player") || !seen.Add(go)) continue;
                if (!go.TryGetComponent<EnemyTakeDamage>(out var dmg) || dmg.IsDead) continue;

                SurvivalEnemyStatusEffect.EnsureAttached(go)?.PlayFrostVisualLocal(durationSeconds);
            }
        }
        finally
        {
            ReturnOverlapList(hits);
            ReturnHitObjectSet(seen);
        }
    }

    private static void PlayBombEffectAndSeLocal(Vector3 position, float seVolumeScale)
    {
        if (s_cachedBombEffect == null)
        {
            GameObject effectObj = GameObject.FindWithTag("EffectManager");
            if (effectObj != null) effectObj.TryGetComponent(out s_cachedBombEffect);
        }
        if (s_cachedBombEffect != null)
        {
            s_cachedBombEffect.BombEffect(position);
        }

        if (s_cachedSeManager == null)
        {
            GameObject seObj = GameObject.FindWithTag("SEManager");
            if (seObj != null) seObj.TryGetComponent(out s_cachedSeManager);
        }
        if (s_cachedSeManager != null)
        {
            s_cachedSeManager.PlayBombSound(seVolumeScale);
        }
    }
    #endregion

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

    #region デバッグ用API (Editor / Development Build)
    public void DebugSetGodModeServer(bool enabled)
    {
        if (!IsServerAuthority) return;
        _debugGodMode = enabled;
        if (_debugGodMode)
        {
            DebugFullHealAllPlayersServer();
        }
    }

    public void DebugSetWaveServer(int targetWave, bool spawnBossIfScheduled = true)
    {
        if (!IsServerAuthority || !_isGameActive || _hasTriggeredAllDeadEnd) return;

        int safeWave = Mathf.Max(1, targetWave);
        if (safeWave < FinalBossWaveNumber && _activeFinalBoss == null)
        {
            _hasSpawnedFinalBoss = false;
        }
        _currentWaveNumber = safeWave;
        _hasInitialWavePopped = true;
        UpdateBestWaveIfHigher(_currentWaveNumber);

        var spawner = ZombiModeSummonEnemy.Primary;
        if (spawner != null)
        {
            spawner.ApplySurvivalWaveConfigIfPresent();
            _popRemainingSeconds = spawner.PopRemainingSeconds;
            _popIntervalSeconds = spawner.PopIntervalSeconds;
            _isSpawnerPaused = spawner.IsSpawnStopped;
            _isWaitingForClearAll = spawner.IsWaitingForClearAll;
            _aliveEnemyCount = ZombiModeSummonEnemy.AliveSpawnedCount;
        }

        if (spawnBossIfScheduled)
        {
            ActiveSurvivalWave?.SpawnBossesForWave(_currentWaveNumber);
        }

        BroadcastSyncState();
    }

    public void DebugSetPlayerLevelServer(ulong clientId, int targetLevel, bool openUpgradePrompt = false)
    {
        if (!IsServerAuthority || !_isGameActive || _hasTriggeredAllDeadEnd) return;
        if (!_playerStates.TryGetValue(clientId, out var state)) return;

        int safeLevel = Mathf.Max(1, targetLevel);
        state.Level = safeLevel;
        state.Exp = 0;
        state.ExpToNextLevel = Mathf.Max(5, ScaledBaseExpToNextLevel + (safeLevel - 1) * ScaledExpIncreasePerLevel);

        BroadcastPlayerStates();
        OnPlayerStatesChanged?.Invoke();

        if (openUpgradePrompt)
        {
            SendBonusUpgradeToPlayerServer(clientId, state.Level, SurvivalUpgradeRarity.Common);
        }
    }

    public void DebugAddUpgradeStackServer(ulong clientId, int catalogIndex, int addCount = 1)
    {
        if (!IsServerAuthority || !_isGameActive || _hasTriggeredAllDeadEnd) return;
        if (_upgradeCatalog == null || addCount <= 0) return;
        if (!_playerStates.TryGetValue(clientId, out var state)) return;

        var effect = _upgradeCatalog.FindByIndex(catalogIndex);
        if (effect == null) return;

        var ctx = BuildUpgradeContextForPlayerServer(clientId);
        if (!ctx.HasValue) return;

        int current = state.GetUpgradeStack(catalogIndex);
        int maxAllowed = effect.MaxStacks > 0 ? Mathf.Max(0, effect.MaxStacks - current) : addCount;
        int toApply = Mathf.Min(addCount, maxAllowed);
        if (toApply <= 0) return;

        for (int i = 0; i < toApply; i++)
        {
            effect.Apply(ctx.Value);
            state.RecordUpgradeStack(catalogIndex, 1);
        }

        ApplyAllAgentStatesLocal();
        BroadcastPlayerStates();
        OnPlayerStatesChanged?.Invoke();
    }

    public void DebugRemoveUpgradeStackServer(ulong clientId, int catalogIndex, int removeCount = 1)
    {
        if (!IsServerAuthority || !_isGameActive || _hasTriggeredAllDeadEnd) return;
        if (_upgradeCatalog == null || removeCount <= 0) return;
        if (!_playerStates.TryGetValue(clientId, out var state)) return;

        int current = state.GetUpgradeStack(catalogIndex);
        if (current <= 0) return;

        int next = Mathf.Max(0, current - removeCount);
        state.SetUpgradeStack(catalogIndex, next);
        RebuildPlayerUpgradesFromOwnedStacksServer(clientId, state);
    }

    public void DebugClearAllUpgradesServer(ulong clientId)
    {
        if (!IsServerAuthority || !_isGameActive || _hasTriggeredAllDeadEnd) return;
        if (!_playerStates.TryGetValue(clientId, out var state)) return;

        state.ResetUpgradesForRebuild(MaxPlayerHealth, clearOwnedMap: true);
        ApplyAllAgentStatesLocal();
        BroadcastPlayerStates();
        OnPlayerStatesChanged?.Invoke();
    }

    public void DebugGrantBonusUpgradeChoiceServer(ulong clientId, SurvivalUpgradeRarity minRarity = SurvivalUpgradeRarity.Common)
    {
        if (!IsServerAuthority || !_isGameActive || _hasTriggeredAllDeadEnd) return;
        if (!_playerStates.TryGetValue(clientId, out var state)) return;
        SendBonusUpgradeToPlayerServer(clientId, state.Level, minRarity);
    }

    public bool DebugTriggerWorldEventServer(int catalogIndex)
    {
        if (!IsServerAuthority || !_isGameActive || _hasTriggeredAllDeadEnd) return false;
        if (_eventCatalog == null || _eventContext == null) return false;
        return _eventDirector.TryTriggerSpecificEventServer(catalogIndex, _eventCatalog, _eventContext);
    }

    private const int DebugStressWaveEventId = -9999;

    /// <summary>
    /// 通信負荷テスト用：終盤ウェーブ相当の敵テーブルから指定体数をフレーム分散キュー経由で一斉出現させる（サーバー専用）。
    /// </summary>
    public int DebugSpawnNetworkStressWaveServer(int enemyCount, bool useHighTierTable = true)
    {
        if (!IsServerAuthority || !_isGameActive || _hasTriggeredAllDeadEnd || enemyCount <= 0) return 0;

        int clampedCount = Mathf.Clamp(enemyCount, 1, 100);
        IReadOnlyList<SurvivalEnemySpawnEntry> table = null;
        if (useHighTierTable && _waveConfig != null)
        {
            table = _waveConfig.EvaluateForPopCount(30).EnemyTable;
        }
        if (table == null || table.Count == 0)
        {
            table = CurrentResolvedTier.EnemyTable;
        }

        Vector3 center = Vector3.zero;
        var spawner = ZombiModeSummonEnemy.Primary;
        if (spawner != null)
        {
            center = spawner.transform.position;
        }
        else if (SurvivalPlayerAgent.ActiveAgents.Count > 0 && SurvivalPlayerAgent.ActiveAgents[0] != null)
        {
            center = SurvivalPlayerAgent.ActiveAgents[0].transform.position;
        }

        int cap = Mathf.Max(120, _enemySpawnerService.AliveEventEnemyCount + clampedCount);
        int spawned = _enemySpawnerService.SpawnBurstAroundServer(
            center,
            clampedCount,
            4.5f,
            13.5f,
            DebugStressWaveEventId,
            cap,
            ArenaLocator,
            table,
            customHpScale: 1f);

        Debug.Log($"[SurvivalDebug] 通信負荷テスト波を要求しました: 要求={clampedCount}体, 予約/生成={spawned}体 (BatchPosSync={EnemyNetworkTransform.UseBatchPositionSync})");
        return spawned;
    }

    /// <summary>
    /// 通信負荷テスト用ウェーブで出現させた敵（および待機キュー）だけを安全にデスポーンする。
    /// </summary>
    public int DebugClearNetworkStressWaveServer()
    {
        if (!IsServerAuthority) return 0;
        return _enemySpawnerService.DespawnEnemiesByEventIdServer(DebugStressWaveEventId);
    }

    public void DebugKillAllEnemiesServer()
    {
        if (!IsServerAuthority || !_isGameActive || _hasTriggeredAllDeadEnd) return;
        ulong localId = NetworkManager.Singleton != null ? NetworkManager.Singleton.LocalClientId : 0;
        var enemies = FindObjectsByType<EnemyTakeDamage>(FindObjectsSortMode.None);
        for (int i = 0; i < enemies.Length; i++)
        {
            var e = enemies[i];
            if (e == null || e.IsDead) continue;
            e.ApplySurvivalSkillDamageServer(999999f, localId);
        }
    }

    public void DebugFullHealAllPlayersServer()
    {
        if (!IsServerAuthority || !_isGameActive || _hasTriggeredAllDeadEnd) return;
        HealAllPlayersFromEventServer(999, reviveIncapacitated: true);
    }

    private void RebuildPlayerUpgradesFromOwnedStacksServer(ulong clientId, SurvivalPlayerState state)
    {
        if (_upgradeCatalog == null || state == null) return;

        var snapshot = new List<KeyValuePair<int, int>>(state.OwnedUpgradeStacks);
        state.ResetUpgradesForRebuild(MaxPlayerHealth, clearOwnedMap: false);

        var ctx = BuildUpgradeContextForPlayerServer(clientId);
        if (ctx.HasValue)
        {
            for (int i = 0; i < snapshot.Count; i++)
            {
                var effect = _upgradeCatalog.FindByIndex(snapshot[i].Key);
                if (effect == null) continue;
                for (int s = 0; s < snapshot[i].Value; s++)
                {
                    effect.Apply(ctx.Value);
                }
            }
        }

        ApplyAllAgentStatesLocal();
        BroadcastPlayerStates();
        OnPlayerStatesChanged?.Invoke();
    }
    #endregion
}
