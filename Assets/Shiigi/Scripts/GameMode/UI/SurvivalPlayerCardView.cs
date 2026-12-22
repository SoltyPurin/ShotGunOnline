using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// サバイバルモード下部HP HUDの1人分のカードビュー（ロビーUIの遺跡・真鍮デザイン準拠）。
/// MP_SurvivalMode シーン上に実体として配置され、すべてのUI要素参照をインスペクターで保持する。
/// </summary>
public class SurvivalPlayerCardView : MonoBehaviour
{
    // ロビーUI（PlayerCard / RoomCard / DeploymentPanel）と統一したカラーパレット
    private static readonly Color CardBgAliveColor = new Color(0.137f, 0.106f, 0.075f, 0.96f);
    private static readonly Color CardBgLocalAliveColor = new Color(0.195f, 0.148f, 0.092f, 0.98f);
    private static readonly Color CardBgDeadColor = new Color(0.068f, 0.052f, 0.038f, 0.88f);

    private static readonly Color BrassOutlineColor = new Color(0.867f, 0.655f, 0.212f, 0.72f);
    private static readonly Color LocalGoldOutlineColor = new Color(0.988f, 0.867f, 0.502f, 1.00f);
    private static readonly Color DeadOutlineColor = new Color(0.420f, 0.320f, 0.180f, 0.45f);

    private static readonly Color CreamNameColor = new Color(0.984f, 0.953f, 0.886f, 1.00f);
    private static readonly Color LocalNameColor = new Color(1.000f, 0.965f, 0.820f, 1.00f);
    private static readonly Color DeadTextColor = new Color(0.550f, 0.500f, 0.440f, 0.85f);
    private static readonly Color BrassLabelColor = new Color(0.780f, 0.686f, 0.514f, 0.95f);
    private static readonly Color HostGoldTagColor = new Color(0.976f, 0.827f, 0.427f, 1.00f);

    // ロビーのステータス色（翡翠ターコイズ / 琥珀ゴールド / 緋色クリムゾン）に合わせたHP色
    private static readonly Color HpHighColor = new Color(0.361f, 0.918f, 0.800f, 1.00f);
    private static readonly Color HpMidColor = new Color(0.976f, 0.780f, 0.340f, 1.00f);
    private static readonly Color HpLowColor = new Color(0.940f, 0.400f, 0.320f, 1.00f);

    private static readonly Color PortraitAliveTint = Color.white;
    private static readonly Color PortraitDeadTint = new Color(0.42f, 0.38f, 0.35f, 0.72f);

    [Header("レイアウト・フレーム参照")]
    [SerializeField] private RectTransform _rootRect;
    [SerializeField] private LayoutElement _layoutElement;
    [SerializeField] private RectTransform _shakeRect;
    [SerializeField] private Image _backgroundImage;
    [SerializeField] private Outline _cardOutline;
    [SerializeField] private Image _leftSpineImage;
    [SerializeField] private Image _slotGemImage;
    [SerializeField] private Image _badgeBgImage;

    [Header("ポートレート参照（ロビーPlayerCard準拠）")]
    [SerializeField] private Outline _portraitFrameOutline;
    [SerializeField] private Image _portraitImage;
    [SerializeField] private Sprite[] _skinPortraits;

    [Header("テキスト参照")]
    [SerializeField] private TMP_Text _slotLabelText;
    [SerializeField] private TMP_Text _roleTagText;
    [SerializeField] private TMP_Text _playerNameText;
    [SerializeField] private TMP_Text _levelText;
    [SerializeField] private TMP_Text _currentHpText;
    [SerializeField] private TMP_Text _maxHpText;

    [Header("HPゲージ・演出参照")]
    [SerializeField] private RectTransform _hpFillRect;
    [SerializeField] private Image _hpFillImage;
    [SerializeField] private RectTransform _trailFillRect;
    [SerializeField] private Image _flashOverlayImage;
    [SerializeField] private GameObject _koOverlay;
    [SerializeField] private TMP_Text _koLabelText;

    private SurvivalPlayerAgent _target;
    private PlayerMove _playerMove;
    private PlayerSkinSync _skinSync;
    private Color _slotAccentColor = HostGoldTagColor;
    private int _slotIndex;
    private int _lastHp = -1;
    private int _lastLevel = -1;
    private int _lastSkinId = -999;
    private float _displayedFill = 1f;
    private float _trailFill = 1f;
    private float _shakeTimer;
    private float _flashAlpha;

    public SurvivalPlayerAgent Target => _target;

    public void BindPlayer(SurvivalPlayerAgent player, int slotIndex, Color accentColor)
    {
        bool targetChanged = _target != player;
        _target = player;
        _slotIndex = slotIndex;
        _slotAccentColor = accentColor;
        _playerMove = player != null ? player.PlayerMove : null;
        _skinSync = player != null ? player.GetComponentInChildren<PlayerSkinSync>(true) : null;

        if (targetChanged)
        {
            _lastHp = -1;
            _lastLevel = -1;
            _lastSkinId = -999;
            _shakeTimer = 0f;
            _flashAlpha = 0f;
            if (_shakeRect != null) _shakeRect.anchoredPosition = Vector2.zero;
            if (_flashOverlayImage != null)
            {
                var c = _flashOverlayImage.color;
                c.a = 0f;
                _flashOverlayImage.color = c;
            }
        }

        if (_slotLabelText != null)
        {
            _slotLabelText.text = $"P{slotIndex + 1}";
        }

        bool isLocal = IsLocalPlayer();
        RefreshRoleTag(isLocal);
        RefreshPlayerName(slotIndex, isLocal, isDead: false);
        RefreshLevel(isDead: false, force: true);
        RefreshPortrait(slotIndex, force: true);
        RefreshHealthImmediate(triggerDamageEffect: false);
    }

    public void Unbind()
    {
        _target = null;
        _playerMove = null;
        _skinSync = null;
        _lastHp = -1;
        _lastLevel = -1;
        _lastSkinId = -999;
    }

    public void ApplyCardSize(float width, float height)
    {
        if (_layoutElement != null)
        {
            _layoutElement.preferredWidth = width;
            _layoutElement.preferredHeight = height;
        }
        if (_rootRect != null)
        {
            _rootRect.sizeDelta = new Vector2(width, height);
        }
    }

    public void RefreshHealthImmediate(bool triggerDamageEffect)
    {
        if (_target == null) return;
        var state = _target.State;

        int maxHp = state != null ? Mathf.Max(1, state.MaxHp) : 100;
        int currentHp = state != null ? Mathf.Clamp(state.CurrentHp, 0, maxHp) : maxHp;
        bool isDead = state != null && state.IsDead;
        bool isDowned = !isDead && state != null && state.IsDowned;
        bool isLocal = IsLocalPlayer();

        bool tookDamage = triggerDamageEffect && _lastHp >= 0 && currentHp < _lastHp;
        _lastHp = currentHp;

        float ratio = (float)currentHp / maxHp;
        Color hpColor = EvaluateHpColor(ratio);

        if (_currentHpText != null)
        {
            _currentHpText.text = currentHp.ToString();
            _currentHpText.color = (isDead || isDowned) ? DeadTextColor : hpColor;
        }
        if (_maxHpText != null)
        {
            _maxHpText.text = $"/{maxHp}";
            _maxHpText.color = (isDead || isDowned) ? DeadTextColor : BrassLabelColor;
        }
        if (_hpFillImage != null)
        {
            _hpFillImage.color = hpColor;
        }

        ApplyFrameVisuals(isLocal, isDead || isDowned);
        RefreshRoleTag(isLocal);
        RefreshPlayerName(_slotIndex, isLocal, isDead || isDowned);
        RefreshLevel(isDead || isDowned, force: false);

        if (_portraitImage != null)
        {
            _portraitImage.color = (isDead || isDowned) ? PortraitDeadTint : PortraitAliveTint;
        }
        RefreshKoOverlay(isDead, isDowned);

        if (!triggerDamageEffect)
        {
            _displayedFill = ratio;
            _trailFill = ratio;
            SetFillBarRatio(_hpFillRect, ratio);
            SetFillBarRatio(_trailFillRect, ratio);
        }
        else if (tookDamage)
        {
            _shakeTimer = 0.24f;
            _flashAlpha = 0.42f;
        }
    }

    public void TickAnimation(float dt, int slotIndex)
    {
        if (_target == null) return;
        var state = _target.State;

        _slotIndex = slotIndex;
        bool isLocal = IsLocalPlayer();
        bool isDead = state != null && state.IsDead;
        bool isDowned = !isDead && state != null && state.IsDowned;

        RefreshPlayerName(slotIndex, isLocal, isDead || isDowned);
        RefreshRoleTag(isLocal);
        RefreshLevel(isDead || isDowned, force: false);
        RefreshPortrait(slotIndex, force: false);
        RefreshKoOverlay(isDead, isDowned);

        int maxHp = state != null ? Mathf.Max(1, state.MaxHp) : 100;
        int currentHp = state != null ? Mathf.Clamp(state.CurrentHp, 0, maxHp) : maxHp;
        float targetFill = Mathf.Clamp01((float)currentHp / maxHp);

        _displayedFill = Mathf.MoveTowards(_displayedFill, targetFill, dt * 3.5f);
        if (_trailFill > _displayedFill)
        {
            _trailFill = Mathf.MoveTowards(_trailFill, _displayedFill, dt * 0.9f);
        }
        else
        {
            _trailFill = _displayedFill;
        }

        SetFillBarRatio(_hpFillRect, _displayedFill);
        SetFillBarRatio(_trailFillRect, _trailFill);

        if (_shakeTimer > 0f && _shakeRect != null)
        {
            _shakeTimer = Mathf.Max(0f, _shakeTimer - dt);
            float intensity = (_shakeTimer / 0.24f) * 8f;
            float offsetX = Mathf.Sin(Time.unscaledTime * 85f) * intensity;
            float offsetY = Mathf.Cos(Time.unscaledTime * 72f) * intensity * 0.55f;
            _shakeRect.anchoredPosition = new Vector2(offsetX, offsetY);
            if (_shakeTimer <= 0f)
            {
                _shakeRect.anchoredPosition = Vector2.zero;
            }
        }

        if (_flashAlpha > 0f && _flashOverlayImage != null)
        {
            _flashAlpha = Mathf.Max(0f, _flashAlpha - dt * 2.8f);
            var c = _flashOverlayImage.color;
            c.a = _flashAlpha;
            _flashOverlayImage.color = c;
        }
    }

    private bool IsLocalPlayer()
    {
        return _target != null && _target.IsLocalPlayer;
    }

    private void ApplyFrameVisuals(bool isLocal, bool isDead)
    {
        if (_backgroundImage != null)
        {
            if (isDead)
            {
                _backgroundImage.color = CardBgDeadColor;
            }
            else
            {
                _backgroundImage.color = isLocal ? CardBgLocalAliveColor : CardBgAliveColor;
            }
        }

        if (_cardOutline != null)
        {
            if (isDead)
            {
                _cardOutline.effectColor = DeadOutlineColor;
                _cardOutline.effectDistance = new Vector2(2f, -2f);
            }
            else if (isLocal)
            {
                _cardOutline.effectColor = LocalGoldOutlineColor;
                _cardOutline.effectDistance = new Vector2(2.5f, -2.5f);
            }
            else
            {
                _cardOutline.effectColor = BrassOutlineColor;
                _cardOutline.effectDistance = new Vector2(2f, -2f);
            }
        }

        Color spineColor = isDead
            ? new Color(_slotAccentColor.r * 0.45f, _slotAccentColor.g * 0.45f, _slotAccentColor.b * 0.45f, 0.65f)
            : _slotAccentColor;

        if (_leftSpineImage != null) _leftSpineImage.color = spineColor;
        if (_slotGemImage != null) _slotGemImage.color = spineColor;
        if (_badgeBgImage != null) _badgeBgImage.color = spineColor;

        if (_portraitFrameOutline != null)
        {
            _portraitFrameOutline.effectColor = isLocal && !isDead
                ? LocalGoldOutlineColor
                : new Color(0.867f, 0.655f, 0.212f, isDead ? 0.35f : 0.82f);
        }
    }

    private void RefreshLevel(bool isDead, bool force)
    {
        if (_levelText == null) return;
        var state = _target != null ? _target.State : null;
        int level = state != null ? Mathf.Max(1, state.Level) : 1;
        if (force || level != _lastLevel)
        {
            _lastLevel = level;
            _levelText.text = $"Lv.{level}";
        }
        _levelText.color = isDead ? DeadTextColor : HostGoldTagColor;
    }

    private void RefreshRoleTag(bool isLocal)
    {
        if (_roleTagText == null) return;
        var state = _target != null ? _target.State : null;
        int kills = state != null ? state.Stats.Kills : 0;
        if (isLocal)
        {
            _roleTagText.text = kills > 0 ? $"YOU {kills}" : "YOU";
            _roleTagText.color = HostGoldTagColor;
        }
        else
        {
            _roleTagText.text = kills > 0 ? $"K:{kills}" : "HP";
            _roleTagText.color = BrassLabelColor;
        }
    }

    private void RefreshKoOverlay(bool isDead, bool isDowned)
    {
        if (_koOverlay == null) return;
        bool show = isDead || isDowned;
        if (_koOverlay.activeSelf != show)
        {
            _koOverlay.SetActive(show);
        }
        if (!show || _koLabelText == null || _target == null) return;

        if (isDead)
        {
            _koLabelText.text = "DEAD";
            _koLabelText.color = HpLowColor;
        }
        else
        {
            var state = _target.State;
            float progress = state != null ? state.ReviveProgress : 0f;
            if (progress > 0.01f)
            {
                _koLabelText.text = $"REV {Mathf.RoundToInt(progress * 100f)}%";
                _koLabelText.color = HpHighColor;
            }
            else
            {
                float bleedout = state != null ? state.BleedoutRemaining : 0f;
                int sec = Mathf.CeilToInt(Mathf.Max(0f, bleedout));
                _koLabelText.text = $"DOWN {sec}s";
                _koLabelText.color = HpMidColor;
            }
        }
    }

    private void RefreshPortrait(int slotIndex, bool force)
    {
        if (_portraitImage == null || _skinPortraits == null || _skinPortraits.Length == 0) return;

        int skinId = _skinSync != null ? _skinSync.SkinId : slotIndex;
        if (!force && skinId == _lastSkinId) return;
        _lastSkinId = skinId;

        int safeIndex = ((skinId % _skinPortraits.Length) + _skinPortraits.Length) % _skinPortraits.Length;
        Sprite sprite = _skinPortraits[safeIndex];
        if (sprite != null)
        {
            _portraitImage.sprite = sprite;
        }
    }

    private void RefreshPlayerName(int slotIndex, bool isLocal, bool isDead)
    {
        if (_playerNameText == null) return;

        string displayName = _playerMove != null && !string.IsNullOrEmpty(_playerMove.PlayerName)
            ? _playerMove.PlayerName
            : $"Player {slotIndex + 1}";

        if (_playerNameText.text != displayName)
        {
            _playerNameText.text = displayName;
        }

        if (isDead)
        {
            _playerNameText.color = DeadTextColor;
        }
        else
        {
            _playerNameText.color = isLocal ? LocalNameColor : CreamNameColor;
        }
    }

    private static Color EvaluateHpColor(float ratio)
    {
        if (ratio > 0.55f)
        {
            return Color.Lerp(HpMidColor, HpHighColor, (ratio - 0.55f) / 0.45f);
        }
        if (ratio > 0.25f)
        {
            return Color.Lerp(HpLowColor, HpMidColor, (ratio - 0.25f) / 0.30f);
        }
        return HpLowColor;
    }

    private static void SetFillBarRatio(RectTransform rect, float ratio)
    {
        if (rect == null) return;
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = new Vector2(Mathf.Clamp01(ratio), 1f);
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;
    }
}
