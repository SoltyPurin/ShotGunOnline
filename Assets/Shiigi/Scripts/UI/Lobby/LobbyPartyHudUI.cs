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
    [Tooltip("コントローラー操作時（△ / Yボタン）に表示するヒントアイコン画像")]
    [SerializeField] private Sprite _gamepadReadyHintSprite;

    [Header("ホスト長押し開始ゲージ（シーン上で配置）")]
    [SerializeField] private Image _hostStartHoldFillImage;
    [SerializeField] private Image _hostStartHoldBarImage;
    [SerializeField] private Color _readyActionNormalColor = new Color(0.984f, 0.953f, 0.886f, 1f);
    [SerializeField] private Color _hostStartReadyColor = new Color(1f, 0.88f, 0.45f, 1f);
    [SerializeField] private Color _hostStartWaitingColor = new Color(0.72f, 0.68f, 0.60f, 0.75f);

    private bool _showReadyHint;
    private bool _isLocalReady;
    private bool _isLocalHost;
    private bool _canHostStartGame;
    private int _displayPlayerCount;
    private float _hostStartHoldProgress;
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

        _isLocalHost = !isDedicated && session.IsHost;
        _canHostStartGame = _isLocalHost && SessionPlayerPropertyHelper.CanHostStartGame(session);
        _displayPlayerCount = displayPlayerCount;
        _showReadyHint = !isDedicated && session.CurrentPlayer != null;
        _isLocalReady = !_isLocalHost && _showReadyHint && SessionPlayerPropertyHelper.IsPlayerReady(session.CurrentPlayer);
        _countdownSeconds = -1f;
        if (!_canHostStartGame)
        {
            _hostStartHoldProgress = 0f;
        }
        RefreshReadyHintVisuals();
        ApplyHostStartHoldProgressVisuals();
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

        _isLocalHost = false;
        _canHostStartGame = false;
        _displayPlayerCount = memberCount;
        _hostStartHoldProgress = 0f;
        _showReadyHint = true;
        _isLocalReady = localIsReady;
        _countdownSeconds = countdownSeconds;
        RefreshReadyHintVisuals();
        ApplyHostStartHoldProgressVisuals();
    }

    /// <summary>
    /// ホストの長押しゲーム開始ゲージの進捗（0.0〜1.0）を更新する。
    /// </summary>
    public void SetHostStartHoldProgress(float normalizedProgress)
    {
        float clamped = Mathf.Clamp01(normalizedProgress);
        if (Mathf.Approximately(_hostStartHoldProgress, clamped)) return;

        _hostStartHoldProgress = clamped;
        ApplyHostStartHoldProgressVisuals();
    }

    private void ApplyHostStartHoldProgressVisuals()
    {
        bool showGauge = _showReadyHint && _isLocalHost && _canHostStartGame && _hostStartHoldProgress > 0.001f;
        ApplyProgressToImage(_hostStartHoldFillImage, showGauge, _hostStartHoldProgress);
        ApplyProgressToImage(_hostStartHoldBarImage, showGauge, _hostStartHoldProgress);
    }

    private static void ApplyProgressToImage(Image image, bool visible, float progress)
    {
        if (image == null) return;

        if (image.gameObject.activeSelf != visible)
        {
            image.gameObject.SetActive(visible);
        }

        if (!visible) return;

        if (image.sprite != null && image.type == Image.Type.Filled)
        {
            image.fillAmount = progress;
        }
        else
        {
            var rt = image.rectTransform;
            rt.anchorMin = new Vector2(0f, rt.anchorMin.y);
            rt.anchorMax = new Vector2(progress, rt.anchorMax.y);
        }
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
        bool isHostWaiting = _isLocalHost && !_canHostStartGame;

        if (_readyHintIconImage != null)
        {
            _readyHintIconImage.gameObject.SetActive(hasSprite);
            if (hasSprite)
            {
                _readyHintIconImage.sprite = hintSprite;
                Color c = _readyHintIconImage.color;
                c.a = isHostWaiting ? 0.35f : 1f;
                _readyHintIconImage.color = c;
            }
        }

        if (_readyHintFallbackBadge != null)
        {
            _readyHintFallbackBadge.SetActive(!hasSprite);
        }

        if (_readyHintFallbackText != null)
        {
            _readyHintFallbackText.text = usingGamepad ? "△" : "R";
        }

        if (_readyHintActionText != null)
        {
            if (_isLocalHost)
            {
                if (_canHostStartGame)
                {
                    _readyHintActionText.text = "長押しでゲーム開始";
                    _readyHintActionText.color = _hostStartReadyColor;
                }
                else
                {
                    _readyHintActionText.text = _displayPlayerCount <= 1
                        ? "参加者を待機中..."
                        : "準備完了を待機中...";
                    _readyHintActionText.color = _hostStartWaitingColor;
                }
            }
            else
            {
                string baseLabel = _isLocalReady ? "準備を取り消す" : "準備完了";
                _readyHintActionText.text = _countdownSeconds >= 0f
                    ? $"{baseLabel} ({Mathf.CeilToInt(_countdownSeconds)}s)"
                    : baseLabel;
                _readyHintActionText.color = _readyActionNormalColor;
            }
        }
    }
}
