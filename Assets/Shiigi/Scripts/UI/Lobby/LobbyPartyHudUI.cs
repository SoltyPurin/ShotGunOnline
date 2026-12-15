using System.Collections.Generic;
using Unity.Services.Multiplayer;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// ロビーでメニューを閉じている間に画面右上へ表示する簡易パーティHUD。
/// シーン上に配置されたヘッダー・最大8人分のスロット・準備完了キーヒントを制御する。
/// </summary>
public class LobbyPartyHudUI : MonoBehaviour
{
    [Header("ヘッダー")]
    [SerializeField] private Text _roomNameText;
    [SerializeField] private Text _playerCountText;

    [Header("参加者スロット（シーン上に配置）")]
    [SerializeField] private LobbyPartyHudEntryUI[] _memberEntries;

    [Header("準備完了キーヒント（シーン上で配置・画像設定）")]
    [SerializeField] private GameObject _readyHintRoot;
    [SerializeField] private Image _readyHintIconImage;
    [SerializeField] private GameObject _readyHintFallbackBadge;
    [SerializeField] private Text _readyHintFallbackText;
    [SerializeField] private Text _readyHintActionText;
    [Tooltip("キーボード操作時（Rキー）に表示するヒントアイコン画像")]
    [SerializeField] private Sprite _keyboardReadyHintSprite;
    [Tooltip("コントローラー操作時（R2ボタン）に表示するヒントアイコン画像")]
    [SerializeField] private Sprite _gamepadReadyHintSprite;

    private bool _showReadyHint;
    private bool _isLocalReady;
    private float _countdownSeconds = -1f;

    private void Awake()
    {
        if (_roomNameText != null)
        {
            _roomNameText.supportRichText = false;
        }

        gameObject.SetActive(false);
    }

    private void OnEnable()
    {
        LobbyInputDeviceTracker.EnsureInitialized();
        LobbyInputDeviceTracker.OnInputModeChanged -= HandleInputModeChanged;
        LobbyInputDeviceTracker.OnInputModeChanged += HandleInputModeChanged;
        RefreshReadyHintVisuals();
    }

    private void OnDisable()
    {
        LobbyInputDeviceTracker.OnInputModeChanged -= HandleInputModeChanged;
    }

    /// <summary>
    /// 現在のセッション状態と表示可否に応じて簡易パーティHUDを更新する。
    /// </summary>
    public void Refresh(bool visible, ISession session)
    {
        bool shouldShow = visible && session != null;
        if (gameObject.activeSelf != shouldShow)
        {
            gameObject.SetActive(shouldShow);
        }

        if (!shouldShow) return;

        if (_roomNameText != null)
        {
            _roomNameText.text = string.IsNullOrWhiteSpace(session.Name) ? "ルーム" : session.Name;
        }

        bool isDedicated = SessionPlayerPropertyHelper.IsDedicatedServerSession(session);
        var players = session.Players;
        int displayPlayerCount = SessionPlayerPropertyHelper.GetCurrentPlayerCount(session);
        int displayMaxPlayers = SessionPlayerPropertyHelper.GetDisplayMaxPlayers(session);

        if (_playerCountText != null)
        {
            _playerCountText.text = $"{displayPlayerCount} / {displayMaxPlayers}";
        }

        if (_memberEntries != null)
        {
            int slotIndex = 0;
            if (players != null)
            {
                for (int i = 0; i < players.Count && slotIndex < _memberEntries.Length; i++)
                {
                    var player = players[i];
                    if (player == null) continue;

                    bool isHost = session.Host == player.Id;
                    if (isDedicated && isHost) continue;

                    var entry = _memberEntries[slotIndex];
                    if (entry != null)
                    {
                        if (!entry.gameObject.activeSelf)
                        {
                            entry.gameObject.SetActive(true);
                        }

                        int fallbackSkinId = isHost ? 0 : slotIndex;
                        entry.Refresh(player, isHost, fallbackSkinId);
                    }
                    slotIndex++;
                }
            }

            for (int i = slotIndex; i < _memberEntries.Length; i++)
            {
                var entry = _memberEntries[i];
                if (entry != null && entry.gameObject.activeSelf)
                {
                    entry.gameObject.SetActive(false);
                }
            }
        }

        _showReadyHint = !isDedicated && !session.IsHost && session.CurrentPlayer != null;
        _isLocalReady = _showReadyHint && SessionPlayerPropertyHelper.IsPlayerReady(session.CurrentPlayer);
        _countdownSeconds = -1f;
        RefreshReadyHintVisuals();
    }

    /// <summary>
    /// Dedicated Server（直接接続・ISession 不在）時の簡易パーティHUDを更新する。
    /// </summary>
    public void RefreshDirect(
        bool visible,
        string roomTitle,
        int maxPlayers,
        IReadOnlyList<DirectLobbyReadySync.DirectLobbyMember> members,
        bool localIsReady,
        float countdownSeconds)
    {
        bool shouldShow = visible;
        if (gameObject.activeSelf != shouldShow)
        {
            gameObject.SetActive(shouldShow);
        }

        if (!shouldShow) return;

        string baseTitle = string.IsNullOrWhiteSpace(roomTitle) ? "Dedicated Server" : roomTitle;
        if (_roomNameText != null)
        {
            _roomNameText.text = countdownSeconds >= 0f
                ? $"{baseTitle} ({Mathf.CeilToInt(countdownSeconds)}秒後開始)"
                : baseTitle;
        }

        int memberCount = members != null ? members.Count : 0;
        if (_playerCountText != null)
        {
            _playerCountText.text = $"{memberCount} / {Mathf.Max(1, maxPlayers)}";
        }

        if (_memberEntries != null)
        {
            for (int i = 0; i < _memberEntries.Length; i++)
            {
                var entry = _memberEntries[i];
                if (entry == null) continue;

                if (members != null && i < memberCount)
                {
                    if (!entry.gameObject.activeSelf)
                    {
                        entry.gameObject.SetActive(true);
                    }

                    var member = members[i];
                    entry.RefreshDirect(member.PlayerName, member.SkinId, member.IsReady);
                }
                else if (entry.gameObject.activeSelf)
                {
                    entry.gameObject.SetActive(false);
                }
            }
        }

        _showReadyHint = true;
        _isLocalReady = localIsReady;
        _countdownSeconds = countdownSeconds;
        RefreshReadyHintVisuals();
    }

    private void HandleInputModeChanged(bool _)
    {
        RefreshReadyHintVisuals();
    }

    private void RefreshReadyHintVisuals()
    {
        if (_readyHintRoot != null && _readyHintRoot.activeSelf != _showReadyHint)
        {
            _readyHintRoot.SetActive(_showReadyHint);
        }

        if (!_showReadyHint) return;

        bool usingGamepad = LobbyInputDeviceTracker.IsUsingGamepad;
        Sprite hintSprite = usingGamepad ? _gamepadReadyHintSprite : _keyboardReadyHintSprite;
        bool hasSprite = hintSprite != null;

        if (_readyHintIconImage != null)
        {
            _readyHintIconImage.gameObject.SetActive(hasSprite);
            if (hasSprite)
            {
                _readyHintIconImage.sprite = hintSprite;
            }
        }

        if (_readyHintFallbackBadge != null)
        {
            _readyHintFallbackBadge.SetActive(!hasSprite);
        }

        if (_readyHintFallbackText != null)
        {
            _readyHintFallbackText.text = usingGamepad ? "R2" : "R";
        }

        if (_readyHintActionText != null)
        {
            string baseLabel = _isLocalReady ? "準備を取り消す" : "準備完了";
            _readyHintActionText.text = _countdownSeconds >= 0f
                ? $"{baseLabel} ({Mathf.CeilToInt(_countdownSeconds)}s)"
                : baseLabel;
        }
    }
}
