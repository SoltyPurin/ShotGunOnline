using System;
using System.Collections.Generic;
using TMPro;
using Unity.Services.Multiplayer;
using UnityEngine;
using UnityEngine.UI;

public class LobbyRoomUI : LobbyViewBase
{
    [Header("ルーム情報")]
    [SerializeField] private Text _roomNameText;
    [SerializeField] private Text _playerCountText;
    [SerializeField] private Transform _playerContainer;
    [SerializeField] private LobbyPlayerEntryUI _playerEntryPrefab;

    [Header("操作")]
    [SerializeField] private Button _readyButton;
    [SerializeField] private Text _readyButtonText;
    [SerializeField] private Button _startButton;
    [SerializeField] private Button _leaveButton;

    [Header("ゲームモード表示・切替（シーン上でアサイン）")]
    [SerializeField] private TMP_Text _gameModeNameText;
    [SerializeField] private TMP_Text _gameModeDescriptionText;
    [SerializeField] private Button _prevGameModeButton;
    [SerializeField] private Button _nextGameModeButton;
    [SerializeField] private Button _survivalSkillListButton;
    [SerializeField] private LobbySurvivalSkillListUI _survivalSkillListUI;

    [Header("フレンドリーファイア表示・切替（シーン上でアサイン）")]
    [SerializeField] private Button _friendlyFireToggleButton;
    [SerializeField] private TMP_Text _friendlyFireValueText;
    [SerializeField] private Image _friendlyFireToggleBackground;
    [SerializeField] private Color _friendlyFireOnTextColor = new Color(1.0f, 0.56f, 0.36f, 1.0f);
    [SerializeField] private Color _friendlyFireOffTextColor = new Color(0.84f, 0.78f, 0.66f, 1.0f);
    [SerializeField] private Color _friendlyFireOnBgColor = new Color(0.42f, 0.16f, 0.10f, 0.96f);
    [SerializeField] private Color _friendlyFireOffBgColor = new Color(0.20f, 0.15f, 0.10f, 0.95f);

    public event Action OnLeaveRequested;
    public event Action OnReadyToggleRequested;
    public event Action OnStartGameRequested;
    public event Action<string> OnGameModeChangeRequested;
    public event Action<bool> OnFriendlyFireChangeRequested;

    private readonly List<LobbyPlayerEntryUI> _spawnedEntries = new();
    private bool _localIsReady;
    private bool _isLocalHost;
    private bool _canHostStartGame;
    private bool _isStartRequested;
    private string _currentGameModeId;
    private bool _currentFriendlyFireEnabled;

    protected override void Awake()
    {
        _viewType = UIViewType.DefaultWindow;
        base.Awake();

        if (_roomNameText != null)
        {
            _roomNameText.supportRichText = false;
        }

        if (_leaveButton != null)
        {
            _leaveButton.onClick.AddListener(() => OnLeaveRequested?.Invoke());
            UIButtonSound.ConfigureButton(_leaveButton, UIButtonType.Cancel);
        }
        if (_readyButton != null)
        {
            _readyButton.onClick.AddListener(() => OnReadyToggleRequested?.Invoke());
            UIButtonSound.ConfigureButton(_readyButton, UIButtonType.Default);
        }
        if (_startButton != null)
        {
            _startButton.onClick.AddListener(() =>
            {
                if (_isStartRequested) return;
                _isStartRequested = true;
                if (_startButton != null)
                {
                    _startButton.interactable = false;
                }
                OnStartGameRequested?.Invoke();
            });
            UIButtonSound.ConfigureButton(_startButton, UIButtonType.Default);
        }
        if (_prevGameModeButton != null)
        {
            _prevGameModeButton.onClick.AddListener(() => RequestStepGameMode(-1));
            UIButtonSound.ConfigureButton(_prevGameModeButton, UIButtonType.SubAction);
        }
        if (_nextGameModeButton != null)
        {
            _nextGameModeButton.onClick.AddListener(() => RequestStepGameMode(1));
            UIButtonSound.ConfigureButton(_nextGameModeButton, UIButtonType.SubAction);
        }
        if (_survivalSkillListButton != null)
        {
            _survivalSkillListButton.onClick.AddListener(() => _survivalSkillListUI?.Open());
            UIButtonSound.ConfigureButton(_survivalSkillListButton, UIButtonType.SubAction);
        }
        if (_friendlyFireToggleButton != null)
        {
            _friendlyFireToggleButton.onClick.AddListener(RequestToggleFriendlyFire);
            UIButtonSound.ConfigureButton(_friendlyFireToggleButton, UIButtonType.SubAction);
        }
    }

    private void OnDisable()
    {
        _isStartRequested = false;
    }

    public override void SetVisibleInstant(bool visible)
    {
        if (!visible)
        {
            _isStartRequested = false;
        }
        base.SetVisibleInstant(visible);
    }

    protected override void OnShowStarted()
    {
        _isStartRequested = false;
    }

    protected override void OnHideCompleted()
    {
        _isStartRequested = false;
    }

    public void Refresh(ISession session)
    {
        if (session == null) return;

        bool isDedicated = SessionPlayerPropertyHelper.IsDedicatedServerSession(session);
        if (_roomNameText != null) _roomNameText.text = session.Name;
        if (_playerCountText != null)
        {
            int currentCount = SessionPlayerPropertyHelper.GetCurrentPlayerCount(session);
            int maxPlayers = SessionPlayerPropertyHelper.GetDisplayMaxPlayers(session);
            _playerCountText.text = $"{currentCount} / {maxPlayers}";
        }

        ClearPlayerList();
        if (_playerEntryPrefab != null && _playerContainer != null)
        {
            var players = session.Players;
            for (int i = 0; i < players.Count; i++)
            {
                var player = players[i];
                bool isHost = session.Host == player.Id;
                if (isDedicated && isHost) continue;

                var entry = Instantiate(_playerEntryPrefab, _playerContainer);
                int fallbackSkinId = isHost ? 0 : i;

                entry.Setup(player, isHost, fallbackSkinId);
                _spawnedEntries.Add(entry);
            }
        }

        _isLocalHost = !isDedicated && session.IsHost;
        bool showReadyButton = !_isLocalHost && (!isDedicated || DirectLobbyReadySync.IsDirectReadyActive);
        if (_startButton != null) _startButton.gameObject.SetActive(_isLocalHost);
        if (_readyButton != null) _readyButton.gameObject.SetActive(showReadyButton);

        RefreshGameModeUI(session, _isLocalHost);
        RefreshFriendlyFireUI(SessionPlayerPropertyHelper.IsSessionFriendlyFireEnabled(session), _isLocalHost);

        if (_isLocalHost)
        {
            _canHostStartGame = SessionPlayerPropertyHelper.CanHostStartGame(session);
            if (_startButton != null)
            {
                _startButton.interactable = !_isStartRequested && _canHostStartGame && (_canvasGroup == null || _canvasGroup.interactable);
            }
        }
        else
        {
            _canHostStartGame = false;
            _localIsReady = SessionPlayerPropertyHelper.IsPlayerReady(session.CurrentPlayer);
            if (_readyButtonText != null)
            {
                _readyButtonText.text = _localIsReady ? "取り消し" : "準備完了";
            }
        }

        RebuildControllerNavigation(_isLocalHost);
    }

    /// <summary>
    /// Dedicated Server（直接接続・ISession 不在）時のルーム情報を表示更新する。
    /// </summary>
    public void RefreshDirect(
        string roomTitle,
        int maxPlayers,
        string gameModeId,
        IReadOnlyList<DirectLobbyReadySync.DirectLobbyMember> members,
        bool localIsReady,
        float countdownSeconds,
        bool showReadyButton = true)
    {
        string baseTitle = string.IsNullOrWhiteSpace(roomTitle) ? "Dedicated Server" : roomTitle;
        if (_roomNameText != null)
        {
            _roomNameText.text = countdownSeconds >= 0f
                ? $"{baseTitle} (開始まで {Mathf.CeilToInt(countdownSeconds)}秒)"
                : baseTitle;
        }

        int memberCount = members != null ? members.Count : 0;
        if (_playerCountText != null)
        {
            _playerCountText.text = maxPlayers > 0
                ? $"{memberCount} / {Mathf.Max(1, maxPlayers)}"
                : "接続中";
        }

        ClearPlayerList();
        if (_playerEntryPrefab != null && _playerContainer != null && members != null)
        {
            for (int i = 0; i < members.Count; i++)
            {
                var member = members[i];
                var entry = Instantiate(_playerEntryPrefab, _playerContainer);
                entry.SetupDirect(member.PlayerName, member.SkinId, member.IsReady);
                _spawnedEntries.Add(entry);
            }
        }

        _isLocalHost = false;
        _canHostStartGame = false;
        if (_startButton != null) _startButton.gameObject.SetActive(false);
        if (_readyButton != null) _readyButton.gameObject.SetActive(showReadyButton);

        RefreshGameModeUIById(gameModeId, isLocalHost: false);
        RefreshFriendlyFireUI(GameModeRuntimeContext.IsFriendlyFireEnabled, isLocalHost: false);

        _localIsReady = localIsReady;
        if (_readyButtonText != null)
        {
            _readyButtonText.text = _localIsReady ? "取り消し" : "準備完了";
        }

        RebuildControllerNavigation(isLocalHost: false);
    }

    protected override void OnShowCompleted()
    {
        RebuildControllerNavigation(_isLocalHost);
    }

    protected override void OnActiveInteractableChanged(bool interactable)
    {
        if (_leaveButton != null) _leaveButton.interactable = interactable;
        if (_readyButton != null) _readyButton.interactable = interactable;
        if (_startButton != null) _startButton.interactable = interactable && _canHostStartGame && !_isStartRequested;
        bool canSwitchMode = interactable && _isLocalHost && !_isStartRequested && GameModeCatalogSO.Instance.Modes.Count > 1;
        if (_prevGameModeButton != null) _prevGameModeButton.interactable = canSwitchMode;
        if (_nextGameModeButton != null) _nextGameModeButton.interactable = canSwitchMode;
        if (_survivalSkillListButton != null) _survivalSkillListButton.interactable = interactable && !_isStartRequested;
        if (_friendlyFireToggleButton != null) _friendlyFireToggleButton.interactable = interactable && _isLocalHost && !_isStartRequested;
        if (interactable)
        {
            RebuildControllerNavigation(_isLocalHost);
        }
    }

    public override GameObject GetDefaultFocusTarget()
    {
        if (_startButton != null && _startButton.gameObject.activeInHierarchy && _startButton.IsInteractable())
        {
            return _startButton.gameObject;
        }
        if (_prevGameModeButton != null && _prevGameModeButton.gameObject.activeInHierarchy && _prevGameModeButton.IsInteractable())
        {
            return _prevGameModeButton.gameObject;
        }
        if (_readyButton != null && _readyButton.gameObject.activeInHierarchy && _readyButton.IsInteractable())
        {
            return _readyButton.gameObject;
        }
        if (_leaveButton != null && _leaveButton.gameObject.activeInHierarchy && _leaveButton.IsInteractable())
        {
            return _leaveButton.gameObject;
        }
        return null;
    }

    private void RebuildControllerNavigation(bool isLocalHost)
    {
        Button primary = isLocalHost ? _startButton : _readyButton;
        if (_leaveButton == null) return;
        if (primary == null || !primary.gameObject.activeInHierarchy)
        {
            _leaveButton.navigation = new Navigation { mode = Navigation.Mode.None };
            return;
        }

        bool hasModeControls = isLocalHost &&
                               _prevGameModeButton != null && _prevGameModeButton.gameObject.activeInHierarchy &&
                               _nextGameModeButton != null && _nextGameModeButton.gameObject.activeInHierarchy;
        bool hasSkillListButton = _survivalSkillListButton != null && _survivalSkillListButton.gameObject.activeInHierarchy;
        bool hasFriendlyFireButton = isLocalHost &&
                                     _friendlyFireToggleButton != null &&
                                     _friendlyFireToggleButton.gameObject.activeInHierarchy;

        Selectable downFromPrimary = hasModeControls
            ? (Selectable)_prevGameModeButton
            : (hasSkillListButton
                ? (Selectable)_survivalSkillListButton
                : (hasFriendlyFireButton ? (Selectable)_friendlyFireToggleButton : _leaveButton));
        Selectable upFromLeave = hasFriendlyFireButton
            ? (Selectable)_friendlyFireToggleButton
            : (hasSkillListButton
                ? (Selectable)_survivalSkillListButton
                : (hasModeControls ? (Selectable)_prevGameModeButton : primary));

        if (hasModeControls)
        {
            Selectable downFromMode = hasSkillListButton
                ? (Selectable)_survivalSkillListButton
                : (hasFriendlyFireButton ? (Selectable)_friendlyFireToggleButton : _leaveButton);

            _prevGameModeButton.navigation = new Navigation
            {
                mode = Navigation.Mode.Explicit,
                selectOnUp = primary,
                selectOnDown = downFromMode,
                selectOnLeft = _nextGameModeButton,
                selectOnRight = _nextGameModeButton
            };

            _nextGameModeButton.navigation = new Navigation
            {
                mode = Navigation.Mode.Explicit,
                selectOnUp = primary,
                selectOnDown = downFromMode,
                selectOnLeft = _prevGameModeButton,
                selectOnRight = _prevGameModeButton
            };
        }

        if (hasSkillListButton)
        {
            _survivalSkillListButton.navigation = new Navigation
            {
                mode = Navigation.Mode.Explicit,
                selectOnUp = hasModeControls ? (Selectable)_prevGameModeButton : primary,
                selectOnDown = hasFriendlyFireButton ? (Selectable)_friendlyFireToggleButton : _leaveButton,
                selectOnLeft = primary,
                selectOnRight = primary
            };
        }

        if (hasFriendlyFireButton)
        {
            _friendlyFireToggleButton.navigation = new Navigation
            {
                mode = Navigation.Mode.Explicit,
                selectOnUp = hasSkillListButton
                    ? (Selectable)_survivalSkillListButton
                    : (hasModeControls ? (Selectable)_prevGameModeButton : primary),
                selectOnDown = _leaveButton,
                selectOnLeft = primary,
                selectOnRight = primary
            };
        }

        primary.navigation = new Navigation
        {
            mode = Navigation.Mode.Explicit,
            selectOnUp = _leaveButton,
            selectOnDown = downFromPrimary,
            selectOnLeft = _leaveButton,
            selectOnRight = _leaveButton
        };

        _leaveButton.navigation = new Navigation
        {
            mode = Navigation.Mode.Explicit,
            selectOnUp = upFromLeave,
            selectOnDown = primary,
            selectOnLeft = primary,
            selectOnRight = primary
        };
    }

    private void RefreshGameModeUI(ISession session, bool isLocalHost)
    {
        var mode = SessionPlayerPropertyHelper.GetSessionGameMode(session);
        ApplyGameModeEntry(mode, isLocalHost);
    }

    private void RefreshGameModeUIById(string gameModeId, bool isLocalHost)
    {
        var mode = GameModeCatalogSO.Instance.GetModeById(gameModeId);
        ApplyGameModeEntry(mode, isLocalHost);
    }

    private void ApplyGameModeEntry(GameModeEntry mode, bool isLocalHost)
    {
        _currentGameModeId = mode != null ? mode.ModeId : GameModeCatalogSO.DefaultWaveModeId;

        if (_gameModeNameText != null)
        {
            _gameModeNameText.text = mode != null ? mode.DisplayName : "通常モード";
            if (mode != null)
            {
                _gameModeNameText.color = mode.AccentColor;
            }
        }

        if (_gameModeDescriptionText != null)
        {
            _gameModeDescriptionText.text = mode != null ? mode.Description : string.Empty;
        }

        bool hasMultipleModes = GameModeCatalogSO.Instance.Modes.Count > 1;
        bool showArrows = isLocalHost && hasMultipleModes;
        bool canInteract = showArrows && !_isStartRequested && (_canvasGroup == null || _canvasGroup.interactable);

        if (_prevGameModeButton != null)
        {
            _prevGameModeButton.gameObject.SetActive(showArrows);
            _prevGameModeButton.interactable = canInteract;
        }
        if (_nextGameModeButton != null)
        {
            _nextGameModeButton.gameObject.SetActive(showArrows);
            _nextGameModeButton.interactable = canInteract;
        }

        if (_survivalSkillListButton != null)
        {
            // ホスト・クライアント問わず、ルーム画面からいつでもサバイバルスキル一覧を確認できるように表示する
            _survivalSkillListButton.gameObject.SetActive(true);
            _survivalSkillListButton.interactable = !_isStartRequested && (_canvasGroup == null || _canvasGroup.interactable);
        }
    }

    private void RequestStepGameMode(int step)
    {
        if (!_isLocalHost || _isStartRequested) return;
        var next = GameModeCatalogSO.Instance.GetNextMode(_currentGameModeId, step);
        if (next == null || string.Equals(next.ModeId, _currentGameModeId, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _currentGameModeId = next.ModeId;
        if (_gameModeNameText != null)
        {
            _gameModeNameText.text = next.DisplayName;
            _gameModeNameText.color = next.AccentColor;
        }
        if (_gameModeDescriptionText != null)
        {
            _gameModeDescriptionText.text = next.Description;
        }

        if (_survivalSkillListButton != null)
        {
            _survivalSkillListButton.gameObject.SetActive(true);
            _survivalSkillListButton.interactable = !_isStartRequested && (_canvasGroup == null || _canvasGroup.interactable);
        }
        RebuildControllerNavigation(_isLocalHost);

        OnGameModeChangeRequested?.Invoke(next.ModeId);
    }

    private void RefreshFriendlyFireUI(bool enabled, bool isLocalHost)
    {
        _currentFriendlyFireEnabled = enabled;

        if (_friendlyFireValueText != null)
        {
            _friendlyFireValueText.text = enabled ? "ON" : "OFF";
            _friendlyFireValueText.color = enabled ? _friendlyFireOnTextColor : _friendlyFireOffTextColor;
        }

        if (_friendlyFireToggleBackground != null)
        {
            _friendlyFireToggleBackground.color = enabled ? _friendlyFireOnBgColor : _friendlyFireOffBgColor;
        }

        if (_friendlyFireToggleButton != null)
        {
            _friendlyFireToggleButton.interactable = isLocalHost && !_isStartRequested && (_canvasGroup == null || _canvasGroup.interactable);
        }
    }

    private void RequestToggleFriendlyFire()
    {
        if (!_isLocalHost || _isStartRequested) return;

        bool nextEnabled = !_currentFriendlyFireEnabled;
        RefreshFriendlyFireUI(nextEnabled, _isLocalHost);
        OnFriendlyFireChangeRequested?.Invoke(nextEnabled);
    }

    private void ClearPlayerList()
    {
        for (int i = 0; i < _spawnedEntries.Count; i++)
        {
            if (_spawnedEntries[i] != null)
            {
                Destroy(_spawnedEntries[i].gameObject);
            }
        }
        _spawnedEntries.Clear();
    }
}
