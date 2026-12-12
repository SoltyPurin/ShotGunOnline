using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.Playables;

/// <summary>
/// インゲームの進行状態（ロード待機・開始ムービー・プレイ中）を管理する。
/// 各ゲームモードの固有構成は、各モード専用シーン（MP_GameScene / MP_SurvivalMode 等）側で管理する。
/// </summary>
public class MP_GameManager : MonoBehaviour, IGameStateProvider
{
    public static MP_GameManager Instance { get; private set; }

    public enum GameState
    {
        WaitingForPlayers, // 全員のロード待機中
        OpeningMovie,      // 開始ムービー再生中
        Playing,           // ゲームプレイ中
        GameOver,          // ゲームオーバー
        GameClear          // ゲームクリア
    }

    [Header("ゲーム状態")]
    [SerializeField] private GameState _currentState = GameState.WaitingForPlayers;
    public GameState CurrentState => _currentState;

    [Header("UI 参照")]
    [Tooltip("ゲームプレイ中のHUD Canvas")]
    [SerializeField] private GameObject _hudCanvas;
    [Tooltip("開始前のNow Loading画面Canvas")]
    [SerializeField] private GameObject _starterCanvas;
    public GameObject StarterCanvas => _uiStateBinder != null ? _uiStateBinder.StarterCanvas : _starterCanvas;

    [Header("進行 参照")]
    [SerializeField] private WaveManager _waveManager;
    [Tooltip("サバイバルモードシーン（MP_SurvivalMode）の場合のみ設定するサバイバル進行管理")]
    [SerializeField] private SurvivalModeManager _survivalModeManager;

    [Header("開始ムービー")]
    [Tooltip("ゲーム開始時の単一PlayableDirector。OnGameStartで再生し、全プレイヤーの演出を同期します")]
    [SerializeField] private PlayableDirector[] _startDirectors;

    [Header("プレイヤー生成")]
    [Tooltip("マルチプレイ用のPlayerプレハブ（NetWork Player Variantなど）")]
    [SerializeField] private GameObject _playerPrefab;

    private InGameUIStateBinder _uiStateBinder;
    private OpeningCutsceneController _cutsceneController;
    private NetworkPlayerSpawner _playerSpawner;
    private LocalPlayerStateLocker _localPlayerLocker;
    private Coroutine _cutsceneCoroutine;

    public IReadOnlyList<NetworkObject> Players
    {
        get
        {
            EnsureSubsystemsInitialized();
            return _playerSpawner.Players;
        }
    }

    public event Action<GameState, GameState> StateChanged;

    private void Awake()
    {
        Application.runInBackground = true;

        if (Instance == null)
        {
            Instance = this;
        }
        else
        {
            Destroy(gameObject);
            return;
        }

        DisableLegacyGameStarter();
        EnsureSubsystemsInitialized();
    }

    private void OnEnable()
    {
        if (Instance != this) return;
        MP_GameSyncManager.GlobalPhaseChanged -= HandleSyncPhaseChanged;
        MP_GameSyncManager.GlobalPhaseChanged += HandleSyncPhaseChanged;
    }

    private void OnDisable()
    {
        MP_GameSyncManager.GlobalPhaseChanged -= HandleSyncPhaseChanged;
    }

    private void OnDestroy()
    {
        MP_GameSyncManager.GlobalPhaseChanged -= HandleSyncPhaseChanged;
        if (_cutsceneCoroutine != null)
        {
            StopCoroutine(_cutsceneCoroutine);
            _cutsceneCoroutine = null;
        }

        _cutsceneController?.ReleasePlayers();
        _localPlayerLocker?.Dispose();

        if (Instance == this)
        {
            Instance = null;
        }
    }

    private void HandleSyncPhaseChanged(MP_GameSyncManager.GamePhase phase)
    {
        if (phase == MP_GameSyncManager.GamePhase.Waiting)
        {
            OnWaitingForPlayers();
        }
        else if (phase == MP_GameSyncManager.GamePhase.Playing)
        {
            OnGameStart();
        }
    }

    private void EnsureSubsystemsInitialized()
    {
        if (_playerSpawner != null) return;

        _uiStateBinder = new InGameUIStateBinder(_starterCanvas, _hudCanvas);
        _cutsceneController = new OpeningCutsceneController(_startDirectors);
        _playerSpawner = new NetworkPlayerSpawner(_playerPrefab);
        _localPlayerLocker = new LocalPlayerStateLocker();
    }

    private void DisableLegacyGameStarter()
    {
        var oldStarter = FindAnyObjectByType<GameStarter>();
        if (oldStarter != null && oldStarter.gameObject != this.gameObject)
        {
            Debug.LogWarning("[MP_GameManager] 既存の GameStarter が検出されたため無効化しました（競合防止）。");
            oldStarter.enabled = false;
            Destroy(oldStarter);
        }
    }

    private void Start()
    {
        EnsureSubsystemsInitialized();

        _uiStateBinder.ResolveFallbackCanvases();
        _starterCanvas = _uiStateBinder.StarterCanvas;
        _uiStateBinder.ApplyStateToUI(_currentState);

        if (_currentState == GameState.WaitingForPlayers)
        {
            _cutsceneController.EvaluateInitialState();
        }

        if (_waveManager == null)
        {
            _waveManager = FindAnyObjectByType<WaveManager>();
        }
        if (_survivalModeManager == null)
        {
            _survivalModeManager = FindAnyObjectByType<SurvivalModeManager>();
        }

        // 通常モードシーンではサバイバルフラグを確実にリセット
        if (_survivalModeManager == null && ScoreData._scoreData != null)
        {
            ScoreData._scoreData.SetZombiMode(false);
        }

        if (MP_GameSyncManager.Instance != null && MP_GameSyncManager.Instance.IsSpawned)
        {
            HandleSyncPhaseChanged(MP_GameSyncManager.Instance.CurrentPhase.Value);
        }
    }

    private void Update()
    {
        bool isBeforeGamePlay = _currentState == GameState.WaitingForPlayers || _currentState == GameState.OpeningMovie;
        if (isBeforeGamePlay)
        {
            _localPlayerLocker.TryFindAndLockLocalPlayer();
        }
    }

    public void OnGameStart()
    {
        EnsureSubsystemsInitialized();

        if (_currentState != GameState.WaitingForPlayers)
        {
            Debug.Log($"[MP_GameManager] OnGameStart が呼ばれましたが、既に {_currentState} 状態のためスキップします。");
            return;
        }

        SetState(GameState.OpeningMovie);
        Debug.Log("[MP_GameManager] シーン読み込み完了。開始ムービーを再生します");

        if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsServer)
        {
            SpawnAllPlayers();
        }

        _localPlayerLocker.TryFindAndLockLocalPlayer(forceImmediateSearch: true);
        _cutsceneController.PreparePlayers(NetworkManager.Singleton, MP_OpeningSyncManager.Instance);

        if (_cutsceneCoroutine != null)
        {
            StopCoroutine(_cutsceneCoroutine);
        }
        _cutsceneCoroutine = StartCoroutine(_cutsceneController.PlaySequenceRoutine(StartGamePlay));
    }

    private void StartGamePlay()
    {
        _cutsceneCoroutine = null;
        _cutsceneController.ReleasePlayers();
        SetState(GameState.Playing);
        Debug.Log("[MP_GameManager] ムービー終了。ゲーム開始！");

        _localPlayerLocker.FindAndUnlockLocalPlayer();

        if (_survivalModeManager == null)
        {
            _survivalModeManager = FindAnyObjectByType<SurvivalModeManager>();
        }

        var nm = NetworkManager.Singleton;
        bool isClientOrOffline = nm == null || !nm.IsListening || nm.IsClient;
        if (isClientOrOffline)
        {
            if (_survivalModeManager != null)
            {
                _survivalModeManager.OnGameplayStartClient();
            }
            else if (ScoreData._scoreData != null)
            {
                ScoreData._scoreData.SetZombiMode(false);
            }
        }

        if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsServer)
        {
            SpawnAllPlayers();

            if (_survivalModeManager != null)
            {
                _survivalModeManager.OnGameplayStartServer();
            }

            if (_waveManager != null)
            {
                _waveManager.StartWave(0);
            }
            else
            {
                Debug.LogWarning("[MP_GameManager] WaveManager が見つかりません。");
            }
        }
    }

    public void OnWaitingForPlayers()
    {
        SetState(GameState.WaitingForPlayers);
    }

    private void SetState(GameState newState)
    {
        if (_currentState == newState)
            return;

        var previousState = _currentState;
        _currentState = newState;
        StateChanged?.Invoke(previousState, newState);
        _uiStateBinder?.ApplyStateToUI(newState);
    }

    public void RegisterPlayer(NetworkObject player)
    {
        EnsureSubsystemsInitialized();
        _playerSpawner.RegisterPlayer(player);
    }

    public void UnregisterPlayer(NetworkObject player)
    {
        EnsureSubsystemsInitialized();
        _playerSpawner.UnregisterPlayer(player);
    }

    public void SpawnAllPlayers()
    {
        EnsureSubsystemsInitialized();
        _playerSpawner.SpawnAllPlayers(NetworkManager.Singleton, StageSpawnPoints.Instance);
    }
}
