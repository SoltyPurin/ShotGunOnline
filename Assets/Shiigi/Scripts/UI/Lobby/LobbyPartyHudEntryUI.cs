using Unity.Services.Multiplayer;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// ロビー簡易パーティHUDの1プレイヤー分の表示行。
/// シーン上に配置された UI コンポーネントに実行時の値・状態を反映する。
/// </summary>
public class LobbyPartyHudEntryUI : MonoBehaviour
{
    [SerializeField] private Graphic _leftAccentBar;
    [SerializeField] private Image _portraitImage;
    [SerializeField] private Text _playerNameText;
    [SerializeField] private Outline _statusBadgeOutline;
    [SerializeField] private Text _statusLabelText;
    [SerializeField] private Sprite[] _skinPortraits;

    [Header("ステータス色設定")]
    [SerializeField] private Color _hostColor = new Color(0.976f, 0.827f, 0.427f, 1f);
    [SerializeField] private Color _readyColor = new Color(0.361f, 0.918f, 0.800f, 1f);
    [SerializeField] private Color _waitingColor = new Color(0.830f, 0.620f, 0.360f, 1f);

    private void Awake()
    {
        if (_playerNameText != null)
        {
            _playerNameText.supportRichText = false;
        }
    }

    public void Refresh(IReadOnlyPlayer player, bool isHost, int fallbackSkinId = 0)
    {
        if (player == null) return;

        int skinId = SessionPlayerPropertyHelper.GetPlayerSkinId(player, fallbackSkinId);
        ApplyPortraitSprite(skinId);

        bool isRelayConnected = SessionPlayerPropertyHelper.IsPlayerRelayConnected(player, isHost);
        if (!isRelayConnected)
        {
            if (_playerNameText != null)
            {
                _playerNameText.text = "接続中...";
            }
            ApplyStatusVisual("接続中", _waitingColor);
            return;
        }

        if (_playerNameText != null)
        {
            _playerNameText.text = SessionPlayerPropertyHelper.GetPlayerName(player);
        }

        if (isHost)
        {
            ApplyStatusVisual("ホスト", _hostColor);
        }
        else if (SessionPlayerPropertyHelper.IsPlayerReady(player))
        {
            ApplyStatusVisual("準備完了", _readyColor);
        }
        else
        {
            ApplyStatusVisual("準備中", _waitingColor);
        }
    }

    public void RefreshDirect(string playerName, int skinId, bool isReady)
    {
        ApplyPortraitSprite(skinId);

        if (_playerNameText != null)
        {
            _playerNameText.text = string.IsNullOrWhiteSpace(playerName) ? "Player" : playerName;
        }

        if (isReady)
        {
            ApplyStatusVisual("準備完了", _readyColor);
        }
        else
        {
            ApplyStatusVisual("準備中", _waitingColor);
        }
    }

    private void ApplyPortraitSprite(int skinId)
    {
        if (_portraitImage == null) return;
        Sprite portrait = LobbyUIInputHelper.SelectCyclicSprite(_skinPortraits, skinId);
        if (portrait != null)
        {
            _portraitImage.sprite = portrait;
        }
    }

    private void ApplyStatusVisual(string label, Color color)
    {
        if (_leftAccentBar != null)
        {
            _leftAccentBar.color = color;
        }
        if (_statusBadgeOutline != null)
        {
            _statusBadgeOutline.effectColor = new Color(color.r, color.g, color.b, 0.72f);
        }
        if (_statusLabelText != null)
        {
            _statusLabelText.text = label;
            _statusLabelText.color = color;
        }
    }
}
