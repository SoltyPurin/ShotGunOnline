using Cysharp.Threading.Tasks;
using System;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;

/// <summary>
/// マルチプレイゲーム中（MP_GameScene / MP_SurvivalMode 等）に ESC / Tab / Start で開閉する
/// ゲーム中用ハンバーガーメニュー（ロビー集会所メニューのインゲーム版）を管理する。
/// 通信中の進行（Time.timeScale）は止めず、ローカルプレイヤーの操作のみブロックする。
/// </summary>
public class InGameMenuController : MonoBehaviour
{
    public static InGameMenuController Instance { get; private set; }

    [Header("UI 参照")]
    [SerializeField] private LobbyHamburgerMenuUI _hamburgerMenuUI;
    [SerializeField] private ConfirmDialogUI _confirmDialogUI;
    [SerializeField] private LobbySurvivalSkillListUI _survivalSkillListUI;

    [Header("遷移設定")]
    [SerializeField] private string _titleSceneName = "Title";
    [SerializeField] private string _returnToTitleConfirmMessage = "通信を切断してタイトル画面に戻りますか？";

    private bool _isMenuOpen;
    private bool _isReturningToTitle;

    public bool IsMenuOpen => _isMenuOpen;

    private bool IsConfirmDialogOpen =>
        _confirmDialogUI != null && _confirmDialogUI.gameObject.activeInHierarchy;

    private bool IsSkillListOpen =>
        _survivalSkillListUI != null && _survivalSkillListUI.gameObject.activeInHierarchy;

    private void Awake()
    {
        if (DedicatedServerBootstrap.IsDedicatedServerMode)
        {
            gameObject.SetActive(false);
            return;
        }

        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }
        Instance = this;

        if (_hamburgerMenuUI == null)
        {
            _hamburgerMenuUI = GetComponentInChildren<LobbyHamburgerMenuUI>(true);
        }
        if (_confirmDialogUI == null)
        {
            _confirmDialogUI = GetComponentInChildren<ConfirmDialogUI>(true);
        }
        if (_survivalSkillListUI == null)
        {
            _survivalSkillListUI = GetComponentInChildren<LobbySurvivalSkillListUI>(true);
        }

        if (_hamburgerMenuUI != null)
        {
            _hamburgerMenuUI.OnMatchingMenuRequested += HandleResumeRequested;
            _hamburgerMenuUI.OnSurvivalSkillListRequested += HandleSurvivalSkillListRequested;
            _hamburgerMenuUI.OnReturnToTitleRequested += HandleReturnToTitleRequested;
            _hamburgerMenuUI.OnCloseRequested += HandleCloseRequested;
            _hamburgerMenuUI.SetOpen(false, immediate: true);
        }

        if (_confirmDialogUI != null)
        {
            _confirmDialogUI.gameObject.SetActive(false);
        }
        if (_survivalSkillListUI != null)
        {
            _survivalSkillListUI.gameObject.SetActive(false);
        }

        PlayerSkinSync.OnLocalPlayerSkinChanged += HandleLocalPlayerSkinChanged;
    }

    private void OnDestroy()
    {
        PlayerSkinSync.OnLocalPlayerSkinChanged -= HandleLocalPlayerSkinChanged;

        if (_hamburgerMenuUI != null)
        {
            _hamburgerMenuUI.OnMatchingMenuRequested -= HandleResumeRequested;
            _hamburgerMenuUI.OnSurvivalSkillListRequested -= HandleSurvivalSkillListRequested;
            _hamburgerMenuUI.OnReturnToTitleRequested -= HandleReturnToTitleRequested;
            _hamburgerMenuUI.OnCloseRequested -= HandleCloseRequested;
        }

        if (_isMenuOpen || _isReturningToTitle)
        {
            LobbyMovement.IsInputBlocked = false;
        }

        if (Instance == this)
        {
            Instance = null;
        }
    }

    private void Update()
    {
        if (_isReturningToTitle || IsConfirmDialogOpen || IsSkillListOpen)
        {
            return;
        }

        if (LobbyUIInputHelper.WasInGameMenuTogglePressedThisFrame())
        {
            if (CanToggleMenu())
            {
                SetMenuOpen(!_isMenuOpen);
            }
            return;
        }

        if (!_isMenuOpen)
        {
            return;
        }

        var pad = Gamepad.current;
        if (pad != null && pad.buttonEast.wasPressedThisFrame)
        {
            SetMenuOpen(false);
            return;
        }

        if (EventSystem.current != null &&
            !LobbyUIInputHelper.IsCurrentSelectionValid() &&
            LobbyUIInputHelper.WasNavigationInputPressedThisFrame())
        {
            _hamburgerMenuUI?.FocusDefaultButton();
        }
    }

    /// <summary>
    /// 通信切断エラー時などにメニューを強制的に閉じて無効化する。
    /// </summary>
    public void ForceCloseAndDisable()
    {
        _isMenuOpen = false;
        _hamburgerMenuUI?.SetOpen(false, immediate: true);
        if (_confirmDialogUI != null && _confirmDialogUI.gameObject.activeSelf)
        {
            _confirmDialogUI.gameObject.SetActive(false);
        }
        if (_survivalSkillListUI != null && _survivalSkillListUI.gameObject.activeSelf)
        {
            _survivalSkillListUI.gameObject.SetActive(false);
        }
        LobbyMovement.IsInputBlocked = false;
        enabled = false;
    }

    private bool CanToggleMenu()
    {
        if (_hamburgerMenuUI == null || _isReturningToTitle || IsConfirmDialogOpen)
        {
            return false;
        }

        if (LobbyViewBase.IsModalOpen)
        {
            return false;
        }

        var gameManager = MP_GameManager.Instance;
        if (gameManager != null)
        {
            var state = gameManager.CurrentState;
            if (state == MP_GameManager.GameState.WaitingForPlayers ||
                state == MP_GameManager.GameState.OpeningMovie)
            {
                return false;
            }

            if (gameManager.StarterCanvas != null && gameManager.StarterCanvas.activeInHierarchy)
            {
                return false;
            }
        }

        return true;
    }

    private void SetMenuOpen(bool open)
    {
        if (_hamburgerMenuUI == null || _isMenuOpen == open)
        {
            return;
        }

        _isMenuOpen = open;
        LobbyMovement.IsInputBlocked = open;
        UISound.Play(open ? UISoundType.Enter : UISoundType.Cancel);

        if (open)
        {
            RefreshMenuState();
        }

        _hamburgerMenuUI.SetOpen(open, immediate: false);

        if (!open && EventSystem.current != null)
        {
            EventSystem.current.SetSelectedGameObject(null);
        }
    }

    private void RefreshMenuState()
    {
        if (_hamburgerMenuUI == null) return;

        var nm = NetworkManager.Singleton;
        bool isOnline = nm != null && (nm.IsListening || nm.IsClient || nm.IsServer);
        string modeName = GameModeRuntimeContext.CurrentMode?.DisplayName;
        string statusLabel = string.IsNullOrWhiteSpace(modeName)
            ? (isOnline ? "プレイ中" : "オフライン")
            : $"{modeName} プレイ中";

        _hamburgerMenuUI.RefreshInGameState(statusLabel, PlayerSkinSync.LocalPlayerSkinId, isOnline);

        bool isSurvival = SurvivalModeManager.Instance != null ||
                          GameModeRuntimeContext.CurrentModeKind == GameModeKind.Survival;
        _hamburgerMenuUI.SetSurvivalSkillListButtonVisible(isSurvival);
    }

    private void HandleSurvivalSkillListRequested()
    {
        if (_isReturningToTitle || IsConfirmDialogOpen || IsSkillListOpen) return;
        _survivalSkillListUI?.Open();
    }

    private void HandleLocalPlayerSkinChanged(int skinId)
    {
        if (_isMenuOpen)
        {
            _hamburgerMenuUI?.RefreshPlayerSkin(skinId);
        }
    }

    private void HandleResumeRequested() => SetMenuOpen(false);
    private void HandleCloseRequested() => SetMenuOpen(false);

    private void HandleReturnToTitleRequested()
    {
        if (_isReturningToTitle || IsConfirmDialogOpen) return;
        ReturnToTitleAsync().Forget();
    }

    private async UniTaskVoid ReturnToTitleAsync()
    {
        if (_confirmDialogUI != null)
        {
            _hamburgerMenuUI?.SetInteractable(false);
            bool confirmed = false;
            try
            {
                confirmed = await _confirmDialogUI.ShowAsync(_returnToTitleConfirmMessage);
            }
            catch (OperationCanceledException)
            {
                confirmed = false;
            }

            if (this == null) return;

            if (!confirmed)
            {
                if (_isMenuOpen)
                {
                    _hamburgerMenuUI?.SetInteractable(true);
                    _hamburgerMenuUI?.FocusDefaultButton();
                }
                return;
            }
        }

        _isReturningToTitle = true;
        _isMenuOpen = false;
        LobbyMovement.IsInputBlocked = true;
        _hamburgerMenuUI?.SetOpen(false, immediate: true);
        Time.timeScale = 1f;

        try
        {
            if (MultiplayerSessionManager.Instance != null)
            {
                await MultiplayerSessionManager.Instance.DisconnectAndCleanupAsync();
            }
            else if (NetworkManager.Singleton != null)
            {
                var nm = NetworkManager.Singleton;
                if (nm.IsListening || nm.IsServer || nm.IsClient)
                {
                    nm.Shutdown();
                    await UniTask.Yield(PlayerLoopTiming.Update);
                }
                if (nm != null)
                {
                    Destroy(nm.gameObject);
                }
            }
        }
        catch (Exception ex)
        {
            Debug.LogError($"[InGameMenuController] 切断処理中にエラーが発生しました: {ex.Message}");
        }

        if (this == null) return;

        LobbyMovement.IsInputBlocked = false;
        string targetScene = string.IsNullOrEmpty(_titleSceneName) ? "Title" : _titleSceneName;
        SceneManager.LoadScene(targetScene);
    }
}
