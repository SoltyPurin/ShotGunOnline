using Cysharp.Threading.Tasks;
using System;
using Unity.Services.Multiplayer;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/// <summary>
/// ロビー画面の画面状態遷移とルームセッション操作を統括する。
/// </summary>
public class LobbyUIManager : MonoBehaviour
{
    [SerializeField] private LobbyDiscoverUI _discoverUI;
    [SerializeField] private CreateRoomDialogUI _createRoomDialogUI;
    [SerializeField] private ConfirmDialogUI _confirmDialogUI;
    [SerializeField] private LobbyRoomUI _roomUI;
    [SerializeField] private LobbySurvivalSkillListUI _survivalSkillListUI;

    [Header("ローディング表示用オブジェクト")]
    [SerializeField] private LoadingOverlayController _loadingOverlay;

    [Header("起動時トランジション設定（シーン上の TransitionBlacks / FadeOut を参照）")]
    [SerializeField] private RectTransform _startupTransitionBlacksRoot;
    [SerializeField] private Image _startupFadeImage;
    [SerializeField] private float _startupFadeInDuration = 0.65f;
    [SerializeField] private float _startupBandStaggerSeconds = 0.08f;

    [Header("集会所メニュー開閉設定")]
    [Tooltip("シーン開始時にロビーUIを開いた状態にするか（false の場合は集会所ステージから開始）")]
    [SerializeField] private bool _startWithMenuOpen;
    [Tooltip("ハンバーガーメニュー（設定時はOption/Tab/Escでこちらを開き、そこから各機能へ遷移）")]
    [SerializeField] private LobbyHamburgerMenuUI _hamburgerMenuUI;
    [Tooltip("メニュー非表示時に画面右上へ表示する簡易パーティHUD")]
    [SerializeField] private LobbyPartyHudUI _partyHudUI;
    [Tooltip("画面左上のメニュー開閉ボタン（未設定時は自動生成）")]
    [SerializeField] private Button _menuToggleButton;
    [SerializeField] private Text _menuToggleButtonText;
    [SerializeField] private GameObject _menuToggleHamburgerIcon;
    [SerializeField] private GameObject _menuToggleCloseIcon;
    [SerializeField] private string _titleSceneName = "Title";
    [Tooltip("ホストが準備完了キー(R / △)を長押ししてゲーム開始するまでの秒数")]
    [SerializeField] private float _hostQuickStartHoldDuration = 1.0f;

    [Header("プレイヤー名変更設定")]
    [Tooltip("プレイヤー名変更ボタン（ハンバーガーメニュー未設定時のみ自動生成）")]
    [SerializeField] private Button _playerNameButton;
    [SerializeField] private Text _playerNameButtonText;
    [SerializeField] private LobbyVirtualKeyboardUI _virtualKeyboardPrefab;
    [SerializeField] private LobbyTextInputDialogUI _textInputDialogPrefab;

    private const string DirectEndpointPrefKey = "ShotGunOnline_DirectEndpoint";
    private DirectConnectionProtocolMode _lastDirectProtocolMode = DirectConnectionProtocolMode.Auto;

    private ILobbySessionService _sessionService;
    private IDirectConnectionService _directConnectionService;
    private MultiplayerSessionManager _sessionManager;
    private LobbyHudPresenter _hudPresenter;

    private LobbyUIState _currentState;
    private bool _isMenuOpen;
    private bool _isHamburgerOpen;
    private bool _hasRefreshedOnce;
    private bool _isBusyOperation;
    private bool _isUpdatingReady;
    private bool _isUpdatingGameMode;
    private bool _isUpdatingFriendlyFire;
    private bool _isEditingPlayerName;
    private bool _isStartingGame;
    private bool _isStartupWaiting;
    private float _hostQuickStartHoldElapsed;
    private RectTransform[] _startupTransitionBands;

    public bool IsMenuOpen => _isMenuOpen || _isHamburgerOpen;

    /// <summary>
    /// 外部から ILobbySessionService を注入する
    /// </summary>
    public void InjectSessionService(ILobbySessionService sessionService)
    {
        if (_sessionService != null)
        {
            _sessionService.OnSessionChanged -= UpdateRoomUI;
        }
        _sessionService = sessionService;
        if (isActiveAndEnabled && _sessionService != null)
        {
            _sessionService.OnSessionChanged += UpdateRoomUI;
        }
    }

    /// <summary>
    /// 外部から IDirectConnectionService を注入する
    /// </summary>
    public void InjectDirectConnectionService(IDirectConnectionService directConnectionService)
    {
        _directConnectionService = directConnectionService;
    }

    private void Awake()
    {
        CacheStartupTransitionBands();
        if (!DedicatedServerBootstrap.IsDedicatedServerMode)
        {
            SetStartupCurtainClosed();
        }
    }

    private void Start()
    {
        _sessionManager = MultiplayerSessionManager.Instance;
        _sessionService ??= _sessionManager;
        _directConnectionService ??= _sessionManager;

        if (_discoverUI != null)
        {
            _discoverUI.OnRefreshRequested += HandleRefreshRoomListRequested;
            _discoverUI.OnCreateRoomRequested += HandleOpenCreateRoomDialogRequested;
            _discoverUI.OnDirectConnectRequested += HandleDirectConnectRequested;
            _discoverUI.OnBackRequested += HandleMenuBackRequested;
            _discoverUI.OnJoinRoomRequested += HandleJoinRoomRequested;
        }

        if (_roomUI != null)
        {
            _roomUI.OnLeaveRequested += HandleLeaveRoomRequested;
            _roomUI.OnReadyToggleRequested += HandleToggleReadyRequested;
            _roomUI.OnStartGameRequested += StartGame;
            _roomUI.OnGameModeChangeRequested += HandleGameModeChangeRequested;
            _roomUI.OnFriendlyFireChangeRequested += HandleFriendlyFireChangeRequested;
        }

        if (_sessionService != null)
        {
            _sessionService.OnSessionChanged -= UpdateRoomUI;
            _sessionService.OnSessionChanged += UpdateRoomUI;
        }
        if (_sessionManager != null)
        {
            _sessionManager.OnGameStarting += ShowGameStarting;
        }

        LobbyViewBase.OnActiveViewStackChanged += RefreshHudVisuals;
        PlayerProfileStore.OnProfileChanged += HandlePlayerProfileChanged;
        PlayerSkinSync.OnLocalPlayerSkinChanged += HandleLocalPlayerSkinChanged;
        DirectLobbyReadySync.OnReadyStateChanged += HandleDirectReadyStateChanged;

        if (_createRoomDialogUI != null) _createRoomDialogUI.gameObject.SetActive(false);
        if (_confirmDialogUI != null) _confirmDialogUI.gameObject.SetActive(false);

        ResolveAndBindHamburgerMenu();

        if (_partyHudUI == null)
        {
            _partyHudUI = FindAnyObjectByType<LobbyPartyHudUI>(FindObjectsInactive.Include);
        }

        _hudPresenter = new LobbyHudPresenter(
            transform,
            _roomUI != null ? _roomUI.transform : null,
            _hamburgerMenuUI,
            _partyHudUI,
            _menuToggleButton,
            _menuToggleButtonText,
            _menuToggleHamburgerIcon,
            _menuToggleCloseIcon,
            _playerNameButton,
            _playerNameButtonText,
            ToggleMenuVisibility,
            OpenPlayerNameKeyboard);
        _hudPresenter.Initialize();

        _menuToggleButton = _hudPresenter.MenuToggleButton;
        _playerNameButton = _hudPresenter.PlayerNameButton;

        _isMenuOpen = _startWithMenuOpen;
        _isHamburgerOpen = false;
        if (!DedicatedServerBootstrap.IsDedicatedServerMode)
        {
            PlayStartupTransitionAndWaitNetworkAsync().Forget();
        }
        else
        {
            SetStartupCurtainOpened();
            ApplyInitialReadyLobbyState(immediate: true);
        }
    }

    private bool ShouldWaitForInitialNetworkReady()
    {
        if (DedicatedServerBootstrap.IsDedicatedServerMode) return false;
        if (DirectLobbyReadySync.IsDirectReadyActive) return false;

        var msm = _sessionManager != null ? _sessionManager : MultiplayerSessionManager.Instance;
        if (msm != null && (msm.IsInitialNetworkReady || msm.IsDirectConnectionMode || msm.CurrentSession != null))
        {
            return false;
        }
        return true;
    }

    private void ApplyInitialReadyLobbyState(bool immediate)
    {
        var activeSession = _sessionService != null
            ? _sessionService.CurrentSession
            : MultiplayerSessionManager.Instance?.CurrentSession;

        if (DirectLobbyReadySync.IsDirectReadyActive ||
            (_directConnectionService != null && _directConnectionService.IsDirectConnectionMode) ||
            activeSession != null)
        {
            TransitionTo(LobbyUIState.InRoom, immediate: immediate);
            UpdateRoomUI();

            // リザルト画面等から既存のルームへ戻った際、前回試合の Ready 状態を自動で解除する
            if (activeSession != null &&
                !activeSession.IsHost &&
                activeSession.CurrentPlayer != null &&
                SessionPlayerPropertyHelper.IsPlayerReady(activeSession.CurrentPlayer))
            {
                ResetLocalReadyOnLobbyReturnAsync().Forget();
            }
        }
        else
        {
            TransitionTo(LobbyUIState.Discover, immediate: immediate);
        }
    }

    private async UniTaskVoid ResetLocalReadyOnLobbyReturnAsync()
    {
        var service = _sessionService != null ? _sessionService : MultiplayerSessionManager.Instance;
        if (service == null || service.CurrentSession == null) return;

        await service.SetReadyStatusAsync(false);
        if (this == null) return;
        UpdateRoomUI();
    }

    private async UniTaskVoid PlayStartupTransitionAndWaitNetworkAsync()
    {
        _isStartupWaiting = true;

        if (_sessionManager == null)
        {
            _sessionManager = MultiplayerSessionManager.Instance;
            _sessionService ??= _sessionManager;
            _directConnectionService ??= _sessionManager;
        }

        bool needsNetworkWait = ShouldWaitForInitialNetworkReady() && _sessionManager != null;
        if (needsNetworkWait)
        {
            // トランジション前からローディング画面を表示しておき、黒い波が引いた後ろから見えるようにする
            TransitionTo(LobbyUIState.Connecting, immediate: true);
            _loadingOverlay?.SetLoadingState(true, "ネットワーク初期化中...", immediate: true);
        }
        else
        {
            ApplyInitialReadyLobbyState(immediate: true);
        }

        // 黒い波をローディング画面よりさらに手前（最前面）に閉じた状態で配置
        SetStartupCurtainClosed();

        var ct = this.GetCancellationTokenOnDestroy();
        try
        {
            var curtainTask = PlayStartupCurtainOpenAsync(ct);

            if (needsNetworkWait)
            {
                var networkWaitTask = WaitForInitialNetworkAndHideLoadingAsync(ct);
                await UniTask.WhenAll(curtainTask, networkWaitTask);
            }
            else
            {
                await curtainTask;
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            if (this != null)
            {
                _isStartupWaiting = false;
                SyncMovementInputBlock();
                RefreshHudVisuals();
            }
        }
    }

    private async UniTask WaitForInitialNetworkAndHideLoadingAsync(System.Threading.CancellationToken ct)
    {
        if (_sessionManager != null)
        {
            await _sessionManager.WaitForInitialNetworkReadyAsync(maxWaitSeconds: 7.0f, cancellationToken: ct);
        }
        await UniTask.SwitchToMainThread();
        if (this == null || ct.IsCancellationRequested) return;

        ApplyInitialReadyLobbyState(immediate: false);
    }

    private void CacheStartupTransitionBands()
    {
        if (_startupTransitionBlacksRoot == null)
        {
            var rootCanvas = GetComponentInParent<Canvas>()?.rootCanvas;
            if (rootCanvas != null)
            {
                var found = rootCanvas.transform.Find("TransitionBlacks");
                if (found is RectTransform foundRt)
                {
                    _startupTransitionBlacksRoot = foundRt;
                }
            }
            if (_startupTransitionBlacksRoot == null)
            {
                var go = GameObject.Find("TransitionBlacks");
                if (go != null && go.transform is RectTransform foundRt)
                {
                    _startupTransitionBlacksRoot = foundRt;
                }
            }
        }

        if (_startupTransitionBlacksRoot == null)
        {
            _startupTransitionBands = null;
            return;
        }

        int count = _startupTransitionBlacksRoot.childCount;
        var list = new System.Collections.Generic.List<RectTransform>(count);
        for (int i = 0; i < count; i++)
        {
            if (_startupTransitionBlacksRoot.GetChild(i) is RectTransform rt)
            {
                // タイトル流用の Animator が位置を上書きしないよう無効化
                if (rt.TryGetComponent<Animator>(out var anim))
                {
                    anim.enabled = false;
                }
                list.Add(rt);
            }
        }

        // 上から下（anchoredPosition.y 降順）に並べて、タイトル画面と同じ順で開くようにする
        list.Sort((a, b) => b.anchoredPosition.y.CompareTo(a.anchoredPosition.y));
        _startupTransitionBands = list.ToArray();
    }

    private void SetStartupCurtainClosed()
    {
        if (_startupTransitionBands != null && _startupTransitionBands.Length > 0 && _startupTransitionBlacksRoot != null)
        {
            if (!_startupTransitionBlacksRoot.gameObject.activeSelf)
            {
                _startupTransitionBlacksRoot.gameObject.SetActive(true);
            }
            _startupTransitionBlacksRoot.SetAsLastSibling();

            for (int i = 0; i < _startupTransitionBands.Length; i++)
            {
                var band = _startupTransitionBands[i];
                if (band == null) continue;
                Vector2 pos = band.anchoredPosition;
                pos.x = 0f;
                band.anchoredPosition = pos;
                if (band.TryGetComponent<Image>(out var img))
                {
                    img.raycastTarget = true;
                }
            }
            SetStartupFadeAlpha(0f, blockRaycasts: false);
            return;
        }

        SetStartupFadeAlpha(1f, blockRaycasts: true);
    }

    private void SetStartupCurtainOpened()
    {
        if (_startupTransitionBands != null && _startupTransitionBands.Length > 0 && _startupTransitionBlacksRoot != null)
        {
            for (int i = 0; i < _startupTransitionBands.Length; i++)
            {
                var band = _startupTransitionBands[i];
                if (band == null) continue;
                Vector2 pos = band.anchoredPosition;
                pos.x = -2500f;
                band.anchoredPosition = pos;
                if (band.TryGetComponent<Image>(out var img))
                {
                    img.raycastTarget = false;
                }
            }
            _startupTransitionBlacksRoot.gameObject.SetActive(false);
        }

        SetStartupFadeAlpha(0f, blockRaycasts: false);
    }

    private async UniTask PlayStartupCurtainOpenAsync(System.Threading.CancellationToken ct)
    {
        if (_startupTransitionBands != null && _startupTransitionBands.Length > 0 && _startupTransitionBlacksRoot != null)
        {
            // シーンロード直後の巨大 deltaTime スパイクで演出が一瞬で終了するのを防ぐため 1 フレーム待機
            bool canceledBeforeStart = await UniTask.Yield(PlayerLoopTiming.Update, ct).SuppressCancellationThrow();
            if (canceledBeforeStart || this == null || _startupTransitionBlacksRoot == null) return;

            const float exitOffsetX = -2500f;
            float bandDuration = Mathf.Max(0.1f, _startupFadeInDuration);
            float stagger = Mathf.Max(0f, _startupBandStaggerSeconds);
            float totalDuration = bandDuration + stagger * (_startupTransitionBands.Length - 1);
            float elapsed = 0f;

            while (elapsed < totalDuration)
            {
                if (this == null || _startupTransitionBlacksRoot == null || ct.IsCancellationRequested) return;
                elapsed += Mathf.Min(Time.unscaledDeltaTime, 0.05f);

                for (int i = 0; i < _startupTransitionBands.Length; i++)
                {
                    var band = _startupTransitionBands[i];
                    if (band == null) continue;
                    float localT = Mathf.Clamp01((elapsed - stagger * i) / bandDuration);
                    // 右から左（0 -> -2500）へ波が引いていくイージング（EaseOutQuart）
                    float inv = 1f - localT;
                    float eased = 1f - inv * inv * inv * inv;
                    Vector2 pos = band.anchoredPosition;
                    pos.x = Mathf.Lerp(0f, exitOffsetX, eased);
                    band.anchoredPosition = pos;
                }

                bool canceled = await UniTask.Yield(PlayerLoopTiming.Update, ct).SuppressCancellationThrow();
                if (canceled) return;
            }

            SetStartupCurtainOpened();
            return;
        }

        await FadeInFromStartupCurtainAsync(ct);
    }

    private void SetStartupFadeAlpha(float alpha, bool blockRaycasts)
    {
        if (_startupFadeImage == null) return;
        if (alpha > 0f)
        {
            if (!_startupFadeImage.gameObject.activeSelf)
            {
                _startupFadeImage.gameObject.SetActive(true);
            }
            _startupFadeImage.transform.SetAsLastSibling();
        }
        Color c = _startupFadeImage.color;
        c.a = Mathf.Clamp01(alpha);
        _startupFadeImage.color = c;
        _startupFadeImage.raycastTarget = blockRaycasts;
    }

    private async UniTask FadeInFromStartupCurtainAsync(System.Threading.CancellationToken ct)
    {
        if (_startupFadeImage == null) return;

        float duration = Mathf.Max(0.05f, _startupFadeInDuration);
        float elapsed = 0f;
        float startAlpha = _startupFadeImage.color.a;

        while (elapsed < duration)
        {
            if (this == null || _startupFadeImage == null || ct.IsCancellationRequested) return;
            elapsed += Time.unscaledDeltaTime;
            float t = Mathf.Clamp01(elapsed / duration);
            // SmoothStep で自然にフェードイン
            float eased = t * t * (3f - 2f * t);
            SetStartupFadeAlpha(Mathf.Lerp(startAlpha, 0f, eased), blockRaycasts: true);
            bool canceled = await UniTask.Yield(PlayerLoopTiming.Update, ct).SuppressCancellationThrow();
            if (canceled) return;
        }

        SetStartupFadeAlpha(0f, blockRaycasts: false);
    }

    private void OnDestroy()
    {
        LobbyMovement.IsInputBlocked = false;
        _hudPresenter?.Dispose();

        if (_hamburgerMenuUI != null)
        {
            _hamburgerMenuUI.OnMatchingMenuRequested -= OpenMatchingMenuFromHamburger;
            _hamburgerMenuUI.OnEditNameRequested -= OpenPlayerNameKeyboard;
            _hamburgerMenuUI.OnSurvivalSkillListRequested -= OpenSurvivalSkillListFromHamburger;
            _hamburgerMenuUI.OnReturnToTitleRequested -= RequestReturnToTitle;
            _hamburgerMenuUI.OnCloseRequested -= CloseHamburgerMenu;
        }

        if (_discoverUI != null)
        {
            _discoverUI.OnRefreshRequested -= HandleRefreshRoomListRequested;
            _discoverUI.OnCreateRoomRequested -= HandleOpenCreateRoomDialogRequested;
            _discoverUI.OnDirectConnectRequested -= HandleDirectConnectRequested;
            _discoverUI.OnBackRequested -= HandleMenuBackRequested;
            _discoverUI.OnJoinRoomRequested -= HandleJoinRoomRequested;
        }

        if (_roomUI != null)
        {
            _roomUI.OnLeaveRequested -= HandleLeaveRoomRequested;
            _roomUI.OnReadyToggleRequested -= HandleToggleReadyRequested;
            _roomUI.OnStartGameRequested -= StartGame;
            _roomUI.OnGameModeChangeRequested -= HandleGameModeChangeRequested;
            _roomUI.OnFriendlyFireChangeRequested -= HandleFriendlyFireChangeRequested;
        }

        if (_sessionService != null)
        {
            _sessionService.OnSessionChanged -= UpdateRoomUI;
        }
        if (_sessionManager != null)
        {
            _sessionManager.OnGameStarting -= ShowGameStarting;
        }

        LobbyViewBase.OnActiveViewStackChanged -= RefreshHudVisuals;
        PlayerProfileStore.OnProfileChanged -= HandlePlayerProfileChanged;
        PlayerSkinSync.OnLocalPlayerSkinChanged -= HandleLocalPlayerSkinChanged;
        DirectLobbyReadySync.OnReadyStateChanged -= HandleDirectReadyStateChanged;
    }

    private void Update()
    {
        if (LobbyUIInputHelper.WasMenuTogglePressedThisFrame())
        {
            if (CanToggleMenu())
            {
                ToggleMenuVisibility();
                return;
            }
            Debug.LogWarning($"[LobbyUIManager] メニュー開閉がブロックされました: state={_currentState}");
        }

        HandleQuickReadyToggleInput();
        HandleControllerMenuInput();
    }

    private void HandleQuickReadyToggleInput()
    {
        if (!CanToggleMenu() || _isMenuOpen || _isHamburgerOpen || LobbyViewBase.IsModalOpen)
        {
            ResetHostQuickStartHold();
            return;
        }

        // Dedicated Server 直接接続時の待機中は、同じクイック準備完了キーでサーバーへ Ready トグルを送信
        if (DirectLobbyReadySync.IsDirectReadyActive)
        {
            ResetHostQuickStartHold();
            if (_isBusyOperation || _isStartingGame) return;
            if (!LobbyUIInputHelper.WasQuickReadyTogglePressedThisFrame()) return;

            UISound.Play(DirectLobbyReadySync.IsLocalReady ? UISoundType.Cancel : UISoundType.Enter);
            DirectLobbyReadySync.ToggleLocalReadyClient();
            return;
        }

        if (_currentState != LobbyUIState.InRoom)
        {
            ResetHostQuickStartHold();
            return;
        }

        var session = _sessionService?.CurrentSession;
        if (session == null || session.CurrentPlayer == null)
        {
            ResetHostQuickStartHold();
            return;
        }
        // Relay公開専用サーバーでは DirectLobbyReadySync 側で Ready を管理するため、非稼働時は UGS 側へ送信しない
        if (SessionPlayerPropertyHelper.IsDedicatedServerSession(session))
        {
            ResetHostQuickStartHold();
            return;
        }

        // ホスト時は準備完了キー（R / △）長押しでゲーム開始
        if (session.IsHost)
        {
            if (_isBusyOperation || _isStartingGame || !SessionPlayerPropertyHelper.CanHostStartGame(session))
            {
                ResetHostQuickStartHold();
                return;
            }

            if (LobbyUIInputHelper.IsQuickReadyToggleHeld())
            {
                float holdDuration = Mathf.Max(0.15f, _hostQuickStartHoldDuration);
                _hostQuickStartHoldElapsed += Time.unscaledDeltaTime;
                float progress = Mathf.Clamp01(_hostQuickStartHoldElapsed / holdDuration);
                _partyHudUI?.SetHostStartHoldProgress(progress);

                if (_hostQuickStartHoldElapsed >= holdDuration)
                {
                    ResetHostQuickStartHold();
                    UISound.Play(UISoundType.Enter);
                    StartGame();
                }
            }
            else
            {
                ResetHostQuickStartHold();
            }
            return;
        }

        ResetHostQuickStartHold();
        if (_isUpdatingReady || _isBusyOperation || _isStartingGame) return;

        if (!LobbyUIInputHelper.WasQuickReadyTogglePressedThisFrame()) return;

        bool currentReady = SessionPlayerPropertyHelper.IsPlayerReady(session.CurrentPlayer);
        UISound.Play(currentReady ? UISoundType.Cancel : UISoundType.Enter);
        HandleToggleReadyRequested();
    }

    private void ResetHostQuickStartHold()
    {
        if (_hostQuickStartHoldElapsed > 0f)
        {
            _hostQuickStartHoldElapsed = 0f;
            _partyHudUI?.SetHostStartHoldProgress(0f);
        }
    }

    private void HandleControllerMenuInput()
    {
        if (!CanToggleMenu()) return;

        if (_isHamburgerOpen)
        {
            var pad = Gamepad.current;
            if (pad != null && pad.buttonEast.wasPressedThisFrame)
            {
                SetHamburgerMenuOpen(false);
                return;
            }

            if (EventSystem.current != null && !LobbyUIInputHelper.IsCurrentSelectionValid() && LobbyUIInputHelper.WasNavigationInputPressedThisFrame())
            {
                _hamburgerMenuUI?.FocusDefaultButton();
            }
            return;
        }

        if (!_isMenuOpen) return;

        var gamepad = Gamepad.current;
        if (gamepad != null)
        {
            if (gamepad.buttonEast.wasPressedThisFrame)
            {
                HandleMenuBackRequested();
                return;
            }

            if (gamepad.buttonWest.wasPressedThisFrame && _currentState == LobbyUIState.Discover)
            {
                UISound.Play(UISoundType.Enter);
                HandleOpenCreateRoomDialogRequested();
                return;
            }

            if (gamepad.buttonNorth.wasPressedThisFrame)
            {
                if (_currentState == LobbyUIState.Discover)
                {
                    UISound.Play(UISoundType.Enter);
                    HandleRefreshRoomListRequested();
                    return;
                }
                var currentSession = _sessionService?.CurrentSession;
                bool canToggleSessionReady = currentSession != null &&
                                             !currentSession.IsHost &&
                                             !SessionPlayerPropertyHelper.IsDedicatedServerSession(currentSession);
                if (_currentState == LobbyUIState.InRoom &&
                    (canToggleSessionReady || DirectLobbyReadySync.IsDirectReadyActive))
                {
                    UISound.Play(UISoundType.Enter);
                    HandleToggleReadyRequested();
                    return;
                }
            }
        }

        if (EventSystem.current != null && !LobbyUIInputHelper.IsCurrentSelectionValid() && LobbyUIInputHelper.WasNavigationInputPressedThisFrame())
        {
            FocusCurrentViewDefaultElement();
        }
    }

    #region メニュー・画面状態制御

    public void ToggleMenuVisibility()
    {
        if (!CanToggleMenu()) return;

        if (_hamburgerMenuUI != null)
        {
            if (_isMenuOpen)
            {
                SetMenuOpen(false);
            }
            else
            {
                SetHamburgerMenuOpen(!_isHamburgerOpen);
            }
            return;
        }

        SetMenuOpen(!_isMenuOpen);
    }

    public void SetHamburgerMenuOpen(bool isOpen)
    {
        if (_hamburgerMenuUI == null || !CanToggleMenu() || _isHamburgerOpen == isOpen) return;

        _isHamburgerOpen = isOpen;
        if (_isHamburgerOpen)
        {
            _isMenuOpen = false;
        }

        UISound.Play(_isHamburgerOpen ? UISoundType.Enter : UISoundType.Cancel);
        ApplyVisibility(immediate: false);

        if (!_isHamburgerOpen && !_isMenuOpen && EventSystem.current != null)
        {
            EventSystem.current.SetSelectedGameObject(null);
        }
    }

    private void CloseHamburgerMenu() => SetHamburgerMenuOpen(false);

    private void OpenMatchingMenuFromHamburger()
    {
        if (!CanToggleMenu()) return;

        _isHamburgerOpen = false;
        _isMenuOpen = true;
        UISound.Play(UISoundType.Enter);
        ApplyVisibility(immediate: false);

        TriggerInitialRoomRefreshIfNeeded();
        FocusCurrentViewDefaultElementDelayed().Forget();
    }

    private void ReturnToHamburgerFromMatchingMenu()
    {
        if (_hamburgerMenuUI == null || !CanToggleMenu()) return;

        _isMenuOpen = false;
        _isHamburgerOpen = true;
        UISound.Play(UISoundType.Cancel);
        ApplyVisibility(immediate: false);
    }

    private void HandleMenuBackRequested()
    {
        if (!CanToggleMenu()) return;
        if (_hamburgerMenuUI != null)
        {
            ReturnToHamburgerFromMatchingMenu();
        }
        else
        {
            SetMenuOpen(false);
        }
    }

    public void SetMenuOpen(bool isOpen)
    {
        if (!CanToggleMenu() || _isMenuOpen == isOpen) return;

        _isMenuOpen = isOpen;
        UISound.Play(_isMenuOpen ? UISoundType.Enter : UISoundType.Cancel);
        ApplyVisibility(immediate: false);

        if (_isMenuOpen)
        {
            TriggerInitialRoomRefreshIfNeeded();
            FocusCurrentViewDefaultElementDelayed().Forget();
        }
        else if (EventSystem.current != null)
        {
            EventSystem.current.SetSelectedGameObject(null);
        }
    }

    private void TriggerInitialRoomRefreshIfNeeded()
    {
        if (_currentState == LobbyUIState.Discover && !_hasRefreshedOnce)
        {
            _hasRefreshedOnce = true;
            HandleRefreshRoomListRequested();
        }
    }

    private void TransitionTo(LobbyUIState state, bool immediate = false)
    {
        _currentState = state;
        ApplyVisibility(immediate);

        if (_isMenuOpen && state != LobbyUIState.Connecting)
        {
            FocusCurrentViewDefaultElementDelayed().Forget();
        }
    }

    private void ApplyVisibility(bool immediate = false)
    {
        bool isConnecting = _currentState == LobbyUIState.Connecting;
        bool discoverTarget = !isConnecting && _isMenuOpen && _currentState == LobbyUIState.Discover;
        bool roomTarget = !isConnecting && _isMenuOpen && _currentState == LobbyUIState.InRoom;
        bool hamburgerTarget = !isConnecting && _isHamburgerOpen && !_isMenuOpen;

        if (immediate)
        {
            _discoverUI?.SetVisible(discoverTarget);
            _roomUI?.SetVisibleInstant(roomTarget);
            _hamburgerMenuUI?.SetOpen(hamburgerTarget, immediate: true);
        }
        else
        {
            UpdateViewVisibilityAnimated(_discoverUI, discoverTarget);
            UpdateViewVisibilityAnimated(_roomUI, roomTarget);
            if (_hamburgerMenuUI != null && _hamburgerMenuUI.IsOpen != hamburgerTarget)
            {
                _hamburgerMenuUI.SetOpen(hamburgerTarget, immediate: false);
            }
        }

        if (_loadingOverlay != null)
        {
            _loadingOverlay.SetLoadingState(isConnecting, isConnecting ? "通信中..." : null, immediate);
        }

        SyncMovementInputBlock();
        RefreshHudVisuals();
    }

    private void SyncMovementInputBlock()
    {
        LobbyMovement.IsInputBlocked =
            _isStartupWaiting ||
            _currentState == LobbyUIState.Connecting ||
            _isBusyOperation ||
            _isMenuOpen ||
            _isHamburgerOpen ||
            _isEditingPlayerName;
    }

    private void UpdateViewVisibilityAnimated(LobbyViewBase view, bool targetVisible)
    {
        if (view == null) return;

        if (targetVisible)
        {
            if (!view.IsVisible || !view.gameObject.activeInHierarchy)
            {
                view.ShowAsync().Forget();
            }
        }
        else if (view.IsVisible || view.gameObject.activeSelf)
        {
            view.HideAsync().Forget();
        }
    }

    private bool CanToggleMenu()
    {
        if (_isStartupWaiting || _currentState == LobbyUIState.Connecting || _isEditingPlayerName || _isBusyOperation) return false;
        if (_loadingOverlay != null && (_loadingOverlay.IsVisible || _loadingOverlay.gameObject.activeInHierarchy)) return false;
        if (_createRoomDialogUI != null && _createRoomDialogUI.gameObject.activeInHierarchy) return false;
        if (_confirmDialogUI != null && _confirmDialogUI.gameObject.activeInHierarchy) return false;
        if (_survivalSkillListUI != null && _survivalSkillListUI.gameObject.activeInHierarchy) return false;
        if (LobbyViewBase.IsModalOpen) return false;
        return true;
    }

    private bool CanStartLobbyOperation()
    {
        return !_isBusyOperation && !_isStartingGame && _currentState != LobbyUIState.Connecting;
    }

    private bool CanOpenPlayerNameEditor()
    {
        return !_isEditingPlayerName && CanStartLobbyOperation() && !LobbyViewBase.IsModalOpen && CanToggleMenu();
    }

    private void ResolveAndBindHamburgerMenu()
    {
        if (_hamburgerMenuUI == null)
        {
            _hamburgerMenuUI = GetComponentInChildren<LobbyHamburgerMenuUI>(true);
        }
        if (_hamburgerMenuUI == null)
        {
            _hamburgerMenuUI = FindAnyObjectByType<LobbyHamburgerMenuUI>(FindObjectsInactive.Include);
        }

        if (_hamburgerMenuUI == null) return;

        _hamburgerMenuUI.OnMatchingMenuRequested -= OpenMatchingMenuFromHamburger;
        _hamburgerMenuUI.OnMatchingMenuRequested += OpenMatchingMenuFromHamburger;
        _hamburgerMenuUI.OnEditNameRequested -= OpenPlayerNameKeyboard;
        _hamburgerMenuUI.OnEditNameRequested += OpenPlayerNameKeyboard;
        _hamburgerMenuUI.OnSurvivalSkillListRequested -= OpenSurvivalSkillListFromHamburger;
        _hamburgerMenuUI.OnSurvivalSkillListRequested += OpenSurvivalSkillListFromHamburger;
        _hamburgerMenuUI.OnReturnToTitleRequested -= RequestReturnToTitle;
        _hamburgerMenuUI.OnReturnToTitleRequested += RequestReturnToTitle;
        _hamburgerMenuUI.OnCloseRequested -= CloseHamburgerMenu;
        _hamburgerMenuUI.OnCloseRequested += CloseHamburgerMenu;
    }

    private void OpenSurvivalSkillListFromHamburger()
    {
        if (!CanToggleMenu()) return;

        if (_survivalSkillListUI == null)
        {
            _survivalSkillListUI = FindAnyObjectByType<LobbySurvivalSkillListUI>(FindObjectsInactive.Include);
        }
        _survivalSkillListUI?.Open();
    }

    private void RefreshHudVisuals()
    {
        bool isOnline = _sessionManager != null && _sessionManager.IsInitialized;
        _hudPresenter?.RefreshHudVisuals(
            _currentState,
            _isMenuOpen,
            _isHamburgerOpen,
            _isEditingPlayerName,
            isOnline,
            _sessionService?.CurrentSession);
    }

    private void HandlePlayerProfileChanged(PlayerProfile profile) => RefreshHudVisuals();
    private void HandleLocalPlayerSkinChanged(int skinId) => RefreshHudVisuals();

    private async UniTaskVoid FocusCurrentViewDefaultElementDelayed()
    {
        await UniTask.Yield(PlayerLoopTiming.Update);
        if (this == null || !_isMenuOpen) return;

        float elapsed = 0f;
        while (elapsed < 0.5f)
        {
            if (this == null || !_isMenuOpen || !CanToggleMenu()) return;

            LobbyViewBase activeView = _currentState == LobbyUIState.Discover
                ? (LobbyViewBase)_discoverUI
                : (_currentState == LobbyUIState.InRoom ? _roomUI : null);

            if (activeView != null && activeView.IsTopActiveView)
            {
                if (!activeView.TryGetComponent<CanvasGroup>(out var cg) || cg.interactable)
                {
                    break;
                }
            }

            elapsed += Time.unscaledDeltaTime;
            await UniTask.Yield(PlayerLoopTiming.Update);
        }

        if (this == null || !_isMenuOpen) return;
        FocusCurrentViewDefaultElement();
    }

    private void FocusCurrentViewDefaultElement()
    {
        if (!_isMenuOpen || !CanToggleMenu()) return;

        if (_currentState == LobbyUIState.Discover)
        {
            _discoverUI?.FocusDefaultElement();
        }
        else if (_currentState == LobbyUIState.InRoom)
        {
            _roomUI?.FocusDefaultElement();
        }
    }

    #endregion

    #region プレイヤー名編集・タイトル帰還ユースケース

    public void OpenPlayerNameKeyboard()
    {
        if (!CanOpenPlayerNameEditor()) return;
        OpenPlayerNameKeyboardAsync().Forget();
    }

    private async UniTaskVoid OpenPlayerNameKeyboardAsync()
    {
        if (!CanOpenPlayerNameEditor()) return;

        _isEditingPlayerName = true;
        SyncMovementInputBlock();
        RefreshHudVisuals();

        try
        {
            Canvas parentCanvas = GetComponentInParent<Canvas>();
            LobbyVirtualKeyboardUI vkPrefab = _virtualKeyboardPrefab != null
                ? _virtualKeyboardPrefab
                : (_createRoomDialogUI != null ? _createRoomDialogUI.VirtualKeyboardPrefab : null);

            var (confirmed, inputText) = await LobbyTextInputPrompt.OpenAsync(
                parentCanvas,
                initialText: PlayerProfileStore.PlayerName,
                title: "プレイヤー名を入力",
                maxLength: PlayerProfile.MaxPlayerNameLength,
                virtualKeyboardPrefab: vkPrefab,
                textInputDialogPrefab: _textInputDialogPrefab,
                showPresetsOnVirtualKeyboard: false);

            if (this == null) return;

            if (confirmed)
            {
                PlayerProfileStore.SetPlayerName(inputText);
            }
        }
        catch (OperationCanceledException)
        {
            // ダイアログ破棄等によるキャンセル時は静かに終了
        }
        finally
        {
            _isEditingPlayerName = false;
            if (this != null)
            {
                SyncMovementInputBlock();
                RefreshHudVisuals();
                if (_isHamburgerOpen)
                {
                    _hamburgerMenuUI?.FocusEditNameButton();
                }
                else if (_isMenuOpen)
                {
                    FocusCurrentViewDefaultElementDelayed().Forget();
                }
            }
        }
    }

    private void RequestReturnToTitle()
    {
        if (!CanStartLobbyOperation()) return;
        RunBusyOperationAsync(ReturnToTitleCoreAsync).Forget();
    }

    private async UniTask ReturnToTitleCoreAsync()
    {
        if (_confirmDialogUI != null)
        {
            bool confirmed = await _confirmDialogUI.ShowAsync("タイトル画面に戻りますか？");
            if (this == null) return;

            if (!confirmed)
            {
                if (_isHamburgerOpen)
                {
                    _hamburgerMenuUI?.FocusDefaultButton();
                }
                return;
            }
        }

        _isHamburgerOpen = false;
        _isMenuOpen = false;
        TransitionTo(LobbyUIState.Connecting, immediate: true);

        if (_sessionManager != null)
        {
            await _sessionManager.DisconnectAndCleanupAsync();
            if (this == null) return;
        }

        SceneManager.LoadScene(string.IsNullOrEmpty(_titleSceneName) ? "Title" : _titleSceneName);
    }

    #endregion

    #region セッション操作ユースケース

    private async UniTaskVoid RunBusyOperationAsync(Func<UniTask> operation)
    {
        if (!CanStartLobbyOperation()) return;

        _isBusyOperation = true;
        SyncMovementInputBlock();
        try
        {
            await operation();
        }
        catch (OperationCanceledException)
        {
            // UI破棄・キャンセル時は静かに終了
        }
        finally
        {
            _isBusyOperation = false;
            if (this != null)
            {
                SyncMovementInputBlock();
            }
        }
    }

    private void HandleRefreshRoomListRequested() => RunBusyOperationAsync(RefreshRoomListCoreAsync).Forget();
    private void HandleOpenCreateRoomDialogRequested() => RunBusyOperationAsync(OpenCreateRoomDialogCoreAsync).Forget();
    private void HandleJoinRoomRequested(ISessionInfo sessionInfo)
    {
        if (sessionInfo == null) return;
        RunBusyOperationAsync(() => JoinRoomCoreAsync(sessionInfo)).Forget();
    }

    private void HandleDirectConnectRequested()
    {
        if (!CanStartLobbyOperation()) return;
        OpenDirectConnectDialogAsync().Forget();
    }

    private async UniTaskVoid OpenDirectConnectDialogAsync()
    {
        if (_directConnectionService == null)
        {
            _directConnectionService = _sessionManager != null ? _sessionManager : MultiplayerSessionManager.Instance;
        }
        if (_directConnectionService == null) return;

        string savedEndpoint = PlayerPrefs.GetString(DirectEndpointPrefKey, $"{DirectConnectionHandler.DefaultConnectAddress}:{DirectConnectionHandler.DefaultPort}");
        // 過去に ws:// や udp:// 付きで保存されていた場合は IP:Port のみ取り出す（プロトコルは保存しない）
        if (DirectConnectionHandler.TryParseEndpoint(savedEndpoint, out string savedAddr, out ushort savedPort))
        {
            savedEndpoint = $"{savedAddr}:{savedPort}";
        }

        try
        {
            Canvas parentCanvas = GetComponentInParent<Canvas>();
            LobbyVirtualKeyboardUI vkPrefab = _virtualKeyboardPrefab != null
                ? _virtualKeyboardPrefab
                : (_createRoomDialogUI != null ? _createRoomDialogUI.VirtualKeyboardPrefab : null);

            var (confirmed, inputText, selectedProtocolMode) = await LobbyTextInputPrompt.OpenDirectConnectAsync(
                parentCanvas,
                initialText: savedEndpoint,
                title: "接続先 IP:Port を入力",
                maxLength: 64,
                virtualKeyboardPrefab: vkPrefab,
                textInputDialogPrefab: _textInputDialogPrefab,
                initialProtocolMode: _lastDirectProtocolMode);

            if (this == null || !confirmed) return;

            if (!DirectConnectionHandler.TryParseEndpoint(inputText, out string address, out ushort port, out bool useWebSockets, out bool isProtocolExplicit))
            {
                if (_confirmDialogUI != null)
                {
                    await _confirmDialogUI.ShowAsync("IPアドレスの形式が正しくありません。\n例: 127.0.0.1:7777 / ws://127.0.0.1:7777", showNoButton: false, yesButtonText: "OK");
                }
                return;
            }

            DirectConnectionProtocolMode effectiveMode = isProtocolExplicit
                ? (useWebSockets ? DirectConnectionProtocolMode.Tcp : DirectConnectionProtocolMode.Udp)
                : selectedProtocolMode;

            // IP:Port のみ保存（プロトコルは保存しない）
            PlayerPrefs.SetString(DirectEndpointPrefKey, $"{address}:{port}");
            PlayerPrefs.Save();
            _lastDirectProtocolMode = effectiveMode;

            RunBusyOperationAsync(() => DirectConnectCoreAsync(address, port, effectiveMode)).Forget();
        }
        catch (OperationCanceledException)
        {
            // ダイアログ破棄等によるキャンセル時は静かに終了
        }
    }

    private async UniTask DirectConnectCoreAsync(string address, ushort port, DirectConnectionProtocolMode protocolMode)
    {
        if (_directConnectionService == null) return;

        string initialProtoLabel = protocolMode == DirectConnectionProtocolMode.Tcp ? "WS/TCP" : "UDP";
        TransitionTo(LobbyUIState.Connecting, immediate: true);
        _loadingOverlay?.SetLoadingState(true, $"直接接続中 ({initialProtoLabel})...\n{address}:{port}", immediate: true);
        bool success = false;
        try
        {
            success = await _directConnectionService.StartDirectClientAsync(
                address,
                port,
                protocolMode,
                onProtocolAttempt: attemptingWs =>
                {
                    if (this == null) return;
                    string protoLabel = attemptingWs ? "WS/TCP" : "UDP";
                    _loadingOverlay?.SetLoadingState(true, $"直接接続中 ({protoLabel})...\n{address}:{port}", immediate: true);
                });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Debug.LogError($"[LobbyUIManager] 直接接続中にエラーが発生しました: {ex.Message}");
            success = false;
        }

        if (this == null) return;

        if (success)
        {
            CloseAllLobbyMenusForDirectPlay();
        }
        else
        {
            TransitionTo(LobbyUIState.Discover);
            if (_confirmDialogUI != null)
            {
                await _confirmDialogUI.ShowAsync($"サーバー ({address}:{port}) へ接続できませんでした。\nIPアドレス・ポート・プロトコル設定を確認してください。", showNoButton: false, yesButtonText: "OK");
            }
        }
    }

    private void CloseAllLobbyMenusForDirectPlay()
    {
        _isMenuOpen = false;
        _isHamburgerOpen = false;
        if (DirectLobbyReadySync.IsDirectReadyActive ||
            (_directConnectionService != null && _directConnectionService.IsDirectConnectionMode))
        {
            TransitionTo(LobbyUIState.InRoom, immediate: true);
            UpdateRoomUI();
            return;
        }
        TransitionTo(LobbyUIState.Discover, immediate: true);
    }

    private void HandleDirectReadyStateChanged()
    {
        if (this == null) return;

        if (DirectLobbyReadySync.IsDirectReadyActive)
        {
            if (_currentState != LobbyUIState.InRoom && _currentState != LobbyUIState.Connecting)
            {
                TransitionTo(LobbyUIState.InRoom, immediate: !_isMenuOpen);
            }
            UpdateRoomUI();
        }
        else if (_currentState == LobbyUIState.InRoom &&
                 _sessionService?.CurrentSession == null &&
                 (_directConnectionService == null || !_directConnectionService.IsDirectConnectionMode))
        {
            TransitionTo(LobbyUIState.Discover, immediate: !_isMenuOpen);
            RefreshHudVisuals();
        }
        else if (_currentState == LobbyUIState.InRoom)
        {
            UpdateRoomUI();
        }
    }
    private void HandleLeaveRoomRequested() => RunBusyOperationAsync(LeaveRoomCoreAsync).Forget();
    private void HandleToggleReadyRequested() => ToggleReadyStateAsync().Forget();
    private void HandleGameModeChangeRequested(string gameModeId) => ChangeGameModeAsync(gameModeId).Forget();
    private void HandleFriendlyFireChangeRequested(bool enabled) => ChangeFriendlyFireAsync(enabled).Forget();

    private async UniTask RefreshRoomListCoreAsync()
    {
        if (_sessionService == null) return;

        _loadingOverlay?.SetLoadingState(true, "更新中...");
        try
        {
            var sessions = await _sessionService.SearchRoomSessionsAsync();
            if (this == null) return;

            _discoverUI?.UpdateRoomList(sessions);
        }
        finally
        {
            if (this != null)
            {
                _loadingOverlay?.SetLoadingState(false);
                if (_isMenuOpen && _currentState == LobbyUIState.Discover)
                {
                    FocusCurrentViewDefaultElementDelayed().Forget();
                }
            }
        }
    }

    private async UniTask OpenCreateRoomDialogCoreAsync()
    {
        if (_createRoomDialogUI == null || _sessionService == null) return;

        var result = await _createRoomDialogUI.ShowAsync();
        if (this == null) return;

        if (result.IsCanceled)
        {
            FocusCurrentViewDefaultElementDelayed().Forget();
            return;
        }

        while (string.IsNullOrWhiteSpace(result.RoomName))
        {
            bool retry = _confirmDialogUI != null && await _confirmDialogUI.ShowAsync("ルーム名を正しく入力してください");
            if (this == null) return;

            if (!retry)
            {
                FocusCurrentViewDefaultElementDelayed().Forget();
                return;
            }

            result = await _createRoomDialogUI.ShowAsync();
            if (this == null) return;

            if (result.IsCanceled)
            {
                FocusCurrentViewDefaultElementDelayed().Forget();
                return;
            }
        }

        await ExecuteSessionConnectionAsync(
            () => _sessionService.CreateRoomSessionAsync(result.RoomName, result.MaxPlayers, result.Protocol, result.GameModeId),
            failureDialogMessage: "ルームの作成に失敗しました。",
            errorLogPrefix: "ルーム作成中");
    }

    private async UniTask JoinRoomCoreAsync(ISessionInfo sessionInfo)
    {
        if (_sessionService == null) return;

        if (_confirmDialogUI != null)
        {
            bool confirmed = await _confirmDialogUI.ShowAsync($"{sessionInfo.Name}に参加しますか？");
            if (this == null) return;

            if (!confirmed)
            {
                FocusCurrentViewDefaultElementDelayed().Forget();
                return;
            }
        }

        await ExecuteSessionConnectionAsync(
            () => _sessionService.JoinRoomSessionAsync(sessionInfo),
            failureDialogMessage: "ルームへの参加に失敗しました。",
            errorLogPrefix: "ルーム参加中");
    }

    private async UniTask ExecuteSessionConnectionAsync(
        Func<UniTask<bool>> connectAction,
        string failureDialogMessage,
        string errorLogPrefix)
    {
        TransitionTo(LobbyUIState.Connecting);
        try
        {
            bool success = await connectAction();
            if (this == null) return;

            if (success)
            {
                TransitionTo(LobbyUIState.InRoom);
                UpdateRoomUI();
            }
            else
            {
                TransitionTo(LobbyUIState.Discover);
                if (_confirmDialogUI != null)
                {
                    await _confirmDialogUI.ShowAsync(failureDialogMessage);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Debug.LogError($"[LobbyUIManager] {errorLogPrefix}にエラーが発生しました: {ex.Message}");
            if (this != null)
            {
                TransitionTo(LobbyUIState.Discover);
            }
        }
    }

    private async UniTask LeaveRoomCoreAsync()
    {
        bool isDirectRoom = _sessionService?.CurrentSession == null &&
                            (DirectLobbyReadySync.IsDirectReadyActive ||
                             (_directConnectionService != null && _directConnectionService.IsDirectConnectionMode));
        if (!isDirectRoom && _sessionService == null) return;

        if (_confirmDialogUI != null)
        {
            string confirmMsg = isDirectRoom ? "サーバーから退出しますか？" : "退出しますか？";
            bool confirmed = await _confirmDialogUI.ShowAsync(confirmMsg);
            if (this == null) return;

            if (!confirmed)
            {
                FocusCurrentViewDefaultElementDelayed().Forget();
                return;
            }
        }

        if (isDirectRoom)
        {
            TransitionTo(LobbyUIState.Connecting);
            try
            {
                if (_directConnectionService != null)
                {
                    await _directConnectionService.LeaveDirectConnectionAsync();
                }
                else if (_sessionManager != null)
                {
                    await _sessionManager.LeaveDirectConnectionAsync();
                }
            }
            finally
            {
                if (this != null)
                {
                    TransitionTo(LobbyUIState.Discover);
                }
            }
            return;
        }

        bool leftSuccessfully = false;
        TransitionTo(LobbyUIState.Connecting);
        try
        {
            await _sessionService.LeaveRoomSessionAsync();
            if (this == null) return;

            TransitionTo(LobbyUIState.Discover);
            leftSuccessfully = true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Debug.LogError($"[LobbyUIManager] ルーム退出中にエラーが発生しました: {ex.Message}");
            if (this != null)
            {
                TransitionTo(LobbyUIState.Discover);
            }
        }

        if (leftSuccessfully && this != null)
        {
            await RefreshRoomListCoreAsync();
        }
    }

    private void UpdateRoomUI()
    {
        if (_currentState == LobbyUIState.InRoom)
        {
            if (DirectLobbyReadySync.IsDirectReadyActive)
            {
                _roomUI?.RefreshDirect(
                    DirectLobbyReadySync.RoomName,
                    DirectLobbyReadySync.MaxPlayers,
                    DirectLobbyReadySync.GameModeId,
                    DirectLobbyReadySync.Members,
                    DirectLobbyReadySync.IsLocalReady,
                    DirectLobbyReadySync.CountdownSeconds,
                    showReadyButton: true);
            }
            else if (_sessionService?.CurrentSession != null)
            {
                _roomUI?.Refresh(_sessionService.CurrentSession);
            }
            else if (_directConnectionService != null && _directConnectionService.IsDirectConnectionMode)
            {
                string endpointTitle = string.IsNullOrWhiteSpace(_directConnectionService.DirectEndpointLabel)
                    ? "Direct Server"
                    : $"Direct ({_directConnectionService.DirectEndpointLabel})";
                _roomUI?.RefreshDirect(
                    endpointTitle,
                    maxPlayers: 0,
                    GameModeRuntimeContext.CurrentModeId,
                    members: null,
                    localIsReady: false,
                    countdownSeconds: -1f,
                    showReadyButton: false);
            }
        }
        RefreshHudVisuals();
    }

    private async UniTaskVoid ToggleReadyStateAsync()
    {
        if (_isUpdatingReady || _isBusyOperation || _isStartingGame) return;

        if (DirectLobbyReadySync.IsDirectReadyActive)
        {
            DirectLobbyReadySync.ToggleLocalReadyClient();
            return;
        }

        var session = _sessionService?.CurrentSession;
        if (session?.CurrentPlayer == null) return;
        // Relay公開専用サーバーでは DirectLobbyReadySync 側で Ready を管理するため、非稼働時は UGS 側へ送信しない
        if (SessionPlayerPropertyHelper.IsDedicatedServerSession(session)) return;

        _isUpdatingReady = true;
        try
        {
            bool isReady = SessionPlayerPropertyHelper.IsPlayerReady(session.CurrentPlayer);
            await _sessionService.SetReadyStatusAsync(!isReady);
        }
        finally
        {
            _isUpdatingReady = false;
        }
    }

    private async UniTaskVoid ChangeGameModeAsync(string gameModeId)
    {
        if (_isUpdatingGameMode || _isBusyOperation || _isStartingGame) return;

        var session = _sessionService?.CurrentSession;
        if (session == null || !session.IsHost) return;

        _isUpdatingGameMode = true;
        try
        {
            await _sessionService.UpdateSessionGameModeAsync(gameModeId);
        }
        finally
        {
            _isUpdatingGameMode = false;
        }
    }

    private async UniTaskVoid ChangeFriendlyFireAsync(bool enabled)
    {
        if (_isUpdatingFriendlyFire || _isBusyOperation || _isStartingGame) return;

        var session = _sessionService?.CurrentSession;
        if (session == null || !session.IsHost) return;

        _isUpdatingFriendlyFire = true;
        try
        {
            await _sessionService.UpdateSessionFriendlyFireAsync(enabled);
        }
        finally
        {
            _isUpdatingFriendlyFire = false;
            if (this != null)
            {
                UpdateRoomUI();
            }
        }
    }

    private void StartGame()
    {
        if (_isStartingGame) return;
        if (_sessionManager == null)
        {
            Debug.LogError("[LobbyUIManager] MultiplayerSessionManager が見つからないためゲームを開始できません。");
            return;
        }

        _isStartingGame = true;
        StartGameAsync().Forget();
    }

    private async UniTaskVoid StartGameAsync()
    {
        try
        {
            // EventSystem のクリックイベントループを抜けてからシーン遷移を開始する
            await UniTask.Yield(PlayerLoopTiming.Update);
            if (this == null) return;

            if (_sessionManager == null)
            {
                _isStartingGame = false;
                return;
            }

            TransitionTo(LobbyUIState.Connecting, immediate: true);
            _sessionManager.StartMultiplayGame();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Debug.LogError($"[LobbyUIManager] ゲーム開始処理でエラーが発生しました: {ex.Message}");
            _isStartingGame = false;
            if (this != null)
            {
                TransitionTo(LobbyUIState.InRoom);
            }
        }
    }

    private void ShowGameStarting() => ShowGameStartingAsync().Forget();

    private async UniTaskVoid ShowGameStartingAsync()
    {
        await UniTask.Yield(PlayerLoopTiming.Update);
        if (this == null) return;

        TransitionTo(LobbyUIState.Connecting, immediate: true);
    }

    #endregion
}
