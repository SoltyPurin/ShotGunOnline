using System;
using System.Collections.Generic;
using DG.Tweening;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.DualShock;
using UnityEngine.UI;

/// <summary>
/// レベルアップ時に表示される3択強化選択パネル。
/// キーボード [1][2][3]・マウスクリック・コントローラー十字キー（左/上/右）で選択でき、
/// スペースキーによる誤決定を防ぐため UI Navigation / Submit フォーカスを無効化している。
/// </summary>
public class SurvivalUpgradePanelUI : MonoBehaviour
{
    private static readonly string[] SlotKeyHints =
    {
        "[1] / じゅうじ ひだり",
        "[2] / じゅうじ うえ",
        "[3] / じゅうじ みぎ",
    };

    [Serializable]
    public struct ChoiceSlot
    {
        public Button CardButton;
        public Outline CardOutline;
        public Image AccentSpine;
        public TMP_Text TagText;
        public TMP_Text TitleText;
        public TMP_Text DescriptionText;
        public TMP_Text KeyHintText;
        public Image KeyboardHintIcon;
        public Image GamepadHintIcon;
    }

    private struct PresentedChoice
    {
        public int CatalogIndex;
        public string Tag;
        public string Title;
        public string Description;
        public Color AccentColor;
    }

    [Header("最前面フルパネル")]
    [SerializeField] private GameObject _panelRoot;
    [SerializeField] private TMP_Text _headerTitleText;
    [SerializeField] private TMP_Text _countdownText;
    [SerializeField] private TMP_Text _waitingNoticeText;
    [SerializeField] private ChoiceSlot[] _choiceSlots = new ChoiceSlot[3];

    [Header("上部コンパクトバー")]
    [SerializeField] private GameObject _compactPanelRoot;
    [SerializeField] private TMP_Text _compactPendingText;
    [SerializeField] private ChoiceSlot[] _compactChoiceSlots = new ChoiceSlot[3];
    [SerializeField] private GameObject _compactDetailHintRoot;
    [SerializeField] private TMP_Text _compactDetailHintText;
    [SerializeField] private Image _compactDetailKeyboardHintIcon;
    [SerializeField] private Image _compactDetailGamepadHintIcon;
    [SerializeField] private string _compactDetailHintWithIcons = "ながおし で せつめい";
    [SerializeField] private string _compactDetailHintFallback = "[Tab] / タッチパッド ながおし で せつめい";

    [Header("出現・切り替えアニメーション (DOTween)")]
    [SerializeField] private float _popInStartScale = 0.88f;
    [SerializeField] private float _popInDuration = 0.22f;
    [SerializeField] private Ease _popInEase = Ease.OutBack;
    [SerializeField] private float _frontHoldDuration = 0.95f;
    [SerializeField] private float _fullExitOffsetY = 120f;
    [SerializeField] private float _fullExitScale = 0.92f;
    [SerializeField] private float _fullExitDuration = 0.26f;
    [SerializeField] private Ease _fullExitEase = Ease.InCubic;
    [SerializeField] private float _compactEnterDelay = 0.08f;
    [SerializeField] private float _compactEnterOffsetY = -36f;
    [SerializeField] private float _compactEnterDuration = 0.32f;
    [SerializeField] private Ease _compactEnterEase = Ease.OutCubic;
    [SerializeField] private bool _useUnscaledTime = true;

    [Header("マウス誤爆防止")]
    [Tooltip("パネル表示・切替直後にマウスクリックを受け付けない猶予時間（秒）")]
    [Min(0f)] [SerializeField] private float _mouseClickGuardSeconds = 0.45f;
    [Tooltip("有効時はマウスクリック1回目で確認選択、2回目で決定する（キーボード/パッドは1回で即決定）")]
    [SerializeField] private bool _requireDoubleClickConfirm = true;
    [SerializeField] private Color _mouseArmedOutlineColor = Color.white;

    private readonly List<PresentedChoice> _currentChoices = new List<PresentedChoice>(3);
    private Action<int> _onSelectedIndexCallback;
    private bool _hasSelected;
    private bool _isShowing;
    private bool _isCompactView;
    private bool _isManualExpanded;
    private float _mouseClickUnlockTime;
    private int _armedMouseSlotIndex = -1;
    private string _defaultCountdownMessage;

    private RectTransform _panelRect;
    private CanvasGroup _panelCanvasGroup;
    private Vector2 _initialAnchoredPosition;
    private Vector3 _initialLocalScale = Vector3.one;

    private RectTransform _compactPanelRect;
    private CanvasGroup _compactCanvasGroup;
    private Vector2 _compactInitialAnchoredPosition;
    private Vector3 _compactInitialLocalScale = Vector3.one;

    private bool _hasCachedInitialTransform;
    private Sequence _panelSequence;

    public bool IsShowing => _isShowing;

    private void Awake()
    {
        CacheInitialPanelTransform();
        RegisterSlotClickListeners(_choiceSlots);
        RegisterSlotClickListeners(_compactChoiceSlots);

        if (_panelRoot != null)
        {
            _panelRoot.SetActive(false);
        }
        if (_compactPanelRoot != null)
        {
            _compactPanelRoot.SetActive(false);
        }
    }

    private void RegisterSlotClickListeners(ChoiceSlot[] slots)
    {
        if (slots == null) return;
        for (int i = 0; i < slots.Length; i++)
        {
            int index = i;
            var btn = slots[i].CardButton;
            if (btn != null)
            {
                btn.onClick.AddListener(() => OnCardMouseClicked(index));
            }
        }
    }

    private void OnCardMouseClicked(int index)
    {
        if (!_isShowing || _hasSelected) return;
        if (index < 0 || index >= _currentChoices.Count) return;

        // パネル表示・展開直後の射撃クリック誤爆を防ぐ
        if (Time.unscaledTime < _mouseClickUnlockTime)
        {
            ClearCardSelectionFocus();
            return;
        }

        if (_requireDoubleClickConfirm)
        {
            if (_armedMouseSlotIndex != index)
            {
                _armedMouseSlotIndex = index;
                RefreshArmedSlotVisuals();
                UISound.Play(UISoundType.Enter);
                ClearCardSelectionFocus();
                return;
            }
        }

        SelectChoice(index);
    }

    private void ResetMouseClickGuard()
    {
        _mouseClickUnlockTime = Time.unscaledTime + Mathf.Max(0f, _mouseClickGuardSeconds);
        _armedMouseSlotIndex = -1;
        RefreshArmedSlotVisuals();
    }

    private void RefreshArmedSlotVisuals()
    {
        UpdateArmedVisualsForSlots(_choiceSlots);
        UpdateArmedVisualsForSlots(_compactChoiceSlots);

        if (_countdownText != null && !string.IsNullOrEmpty(_defaultCountdownMessage))
        {
            if (_armedMouseSlotIndex >= 0 && _armedMouseSlotIndex < _currentChoices.Count)
            {
                var armed = _currentChoices[_armedMouseSlotIndex];
                _countdownText.text = $"<color=#FFE066><b>[{armed.Title}]</b></color> をせんたくちゅう — もういちど クリックで けってい！";
            }
            else
            {
                _countdownText.text = _defaultCountdownMessage;
            }
        }
    }

    private void UpdateArmedVisualsForSlots(ChoiceSlot[] slots)
    {
        if (slots == null) return;
        for (int i = 0; i < slots.Length && i < _currentChoices.Count; i++)
        {
            var slot = slots[i];
            bool isArmed = i == _armedMouseSlotIndex;
            if (slot.CardOutline != null)
            {
                slot.CardOutline.effectColor = isArmed ? _mouseArmedOutlineColor : _currentChoices[i].AccentColor;
            }
        }
    }

    private void OnDisable()
    {
        KillPanelSequence();
    }

    private void OnDestroy()
    {
        KillPanelSequence();
    }

    public void ShowChoices(
        int reachedLevel,
        int pendingCount,
        SurvivalUpgradeCatalogConfig catalog,
        IReadOnlyDictionary<int, int> currentStacks,
        Action<int> onSelectedIndex,
        SurvivalPlayerState localPlayerState = null,
        SurvivalUpgradeRarity minRarity = SurvivalUpgradeRarity.Common,
        bool bossChestOnly = false)
    {
        _onSelectedIndexCallback = onSelectedIndex;
        _hasSelected = false;
        _isShowing = true;
        _isCompactView = false;
        _isManualExpanded = false;
        _currentChoices.Clear();

        if (catalog != null && catalog.Upgrades != null && catalog.Upgrades.Count > 0)
        {
            int[] picked = catalog.PickRandomIndices(_choiceSlots.Length, currentStacks, localPlayerState, minRarity, null, bossChestOnly);
            for (int i = 0; i < picked.Length; i++)
            {
                var effect = catalog.FindByIndex(picked[i]);
                if (effect == null) continue;
                int ownedStacks = 0;
                if (currentStacks != null)
                {
                    currentStacks.TryGetValue(picked[i], out ownedStacks);
                }
                _currentChoices.Add(new PresentedChoice
                {
                    CatalogIndex = picked[i],
                    Tag = effect.Tag,
                    Title = effect.GetDisplayTitle(ownedStacks),
                    Description = effect.GetDisplayDescription(ownedStacks),
                    AccentColor = effect.AccentColor,
                });
            }
        }
        else
        {
            var fallback = new List<SurvivalUpgradeDefinition>(3);
            SurvivalUpgradeCatalog.SampleThreeChoices(fallback);
            for (int i = 0; i < fallback.Count; i++)
            {
                var def = fallback[i];
                _currentChoices.Add(new PresentedChoice
                {
                    CatalogIndex = (int)def.Kind,
                    Tag = def.Tag,
                    Title = def.Title,
                    Description = def.Description,
                    AccentColor = def.AccentColor,
                });
            }
        }

        if (_headerTitleText != null)
        {
            _headerTitleText.text = bossChestOnly
                ? "BOSS CHEST!  レアのうりょくをえらぶ"
                : $"LEVEL {reachedLevel:00} UP!  のうりょくをえらぶ";
        }
        if (_countdownText != null)
        {
            _countdownText.richText = true;
            string clickLabel = _requireDoubleClickConfirm ? "2かいクリック" : "クリック";
            _defaultCountdownMessage = pendingCount > 1
                ? $"キー [1][2][3] / {clickLabel} / パッド じゅうじキー（のこり {pendingCount} かい）"
                : $"キー [1][2][3] / {clickLabel} / パッド じゅうじキー でえらぶ";
            _countdownText.text = _defaultCountdownMessage;
        }
        if (_waitingNoticeText != null)
        {
            _waitingNoticeText.gameObject.SetActive(false);
        }
        if (_compactPendingText != null)
        {
            bool showPending = pendingCount > 1;
            _compactPendingText.gameObject.SetActive(showPending);
            if (showPending)
            {
                _compactPendingText.text = $"のこり {pendingCount} かい";
            }
        }

        ApplyCompactDetailHint();
        ApplyChoicesToSlots(_choiceSlots);
        ApplyChoicesToSlots(_compactChoiceSlots);

        if (_panelRoot != null)
        {
            _panelRoot.SetActive(true);
        }
        if (_compactPanelRoot != null)
        {
            _compactPanelRoot.SetActive(false);
        }

        PlayShowAnimation();
        ResetMouseClickGuard();
        ClearCardSelectionFocus();
    }

    private void ApplyCompactDetailHint()
    {
        bool hasKeyboardIcon = _compactDetailKeyboardHintIcon != null && _compactDetailKeyboardHintIcon.sprite != null;
        bool hasGamepadIcon = _compactDetailGamepadHintIcon != null && _compactDetailGamepadHintIcon.sprite != null;

        if (_compactDetailKeyboardHintIcon != null)
        {
            _compactDetailKeyboardHintIcon.gameObject.SetActive(hasKeyboardIcon);
        }
        if (_compactDetailGamepadHintIcon != null)
        {
            _compactDetailGamepadHintIcon.gameObject.SetActive(hasGamepadIcon);
        }
        if (_compactDetailHintText != null)
        {
            _compactDetailHintText.text = (hasKeyboardIcon || hasGamepadIcon)
                ? _compactDetailHintWithIcons
                : _compactDetailHintFallback;
        }
        if (_compactDetailHintRoot != null)
        {
            _compactDetailHintRoot.SetActive(true);
        }
    }

    private void ApplyChoicesToSlots(ChoiceSlot[] slots)
    {
        if (slots == null) return;

        for (int i = 0; i < slots.Length; i++)
        {
            var slot = slots[i];
            if (i < _currentChoices.Count)
            {
                var choice = _currentChoices[i];
                if (slot.CardButton != null)
                {
                    slot.CardButton.gameObject.SetActive(true);
                    slot.CardButton.interactable = true;
                }
                if (slot.AccentSpine != null) slot.AccentSpine.color = choice.AccentColor;
                if (slot.CardOutline != null) slot.CardOutline.effectColor = choice.AccentColor;
                if (slot.TagText != null)
                {
                    slot.TagText.text = choice.Tag;
                    slot.TagText.color = choice.AccentColor;
                }
                if (slot.TitleText != null) slot.TitleText.text = choice.Title;
                if (slot.DescriptionText != null)
                {
                    slot.DescriptionText.richText = true;
                    slot.DescriptionText.text = SurvivalUpgradeDescriptionFormatter.Format(choice.Description, choice.AccentColor);
                }

                bool hasKeyboardIcon = slot.KeyboardHintIcon != null && slot.KeyboardHintIcon.sprite != null;
                bool hasGamepadIcon = slot.GamepadHintIcon != null && slot.GamepadHintIcon.sprite != null;
                if (slot.KeyboardHintIcon != null)
                {
                    slot.KeyboardHintIcon.gameObject.SetActive(hasKeyboardIcon);
                }
                if (slot.GamepadHintIcon != null)
                {
                    slot.GamepadHintIcon.gameObject.SetActive(hasGamepadIcon);
                }
                if (slot.KeyHintText != null)
                {
                    slot.KeyHintText.gameObject.SetActive(!hasKeyboardIcon && !hasGamepadIcon);
                    slot.KeyHintText.text = i < SlotKeyHints.Length ? SlotKeyHints[i] : $"[{i + 1}]";
                }
            }
            else if (slot.CardButton != null)
            {
                slot.CardButton.gameObject.SetActive(false);
            }
        }
    }

    public void Hide()
    {
        _isShowing = false;
        _isCompactView = false;
        _isManualExpanded = false;
        _onSelectedIndexCallback = null;
        KillPanelSequence();
        ResetPanelTransform();
        if (_panelRoot != null)
        {
            _panelRoot.SetActive(false);
        }
        if (_compactPanelRoot != null)
        {
            _compactPanelRoot.SetActive(false);
        }
        ClearCardSelectionFocus();
    }

    private void CacheInitialPanelTransform()
    {
        if (_hasCachedInitialTransform) return;

        if (_panelRoot != null)
        {
            _panelRect = _panelRoot.GetComponent<RectTransform>();
            _panelCanvasGroup = _panelRoot.GetComponent<CanvasGroup>();
            if (_panelRect != null)
            {
                _initialAnchoredPosition = _panelRect.anchoredPosition;
                _initialLocalScale = _panelRect.localScale;
            }
        }

        if (_compactPanelRoot != null)
        {
            _compactPanelRect = _compactPanelRoot.GetComponent<RectTransform>();
            _compactCanvasGroup = _compactPanelRoot.GetComponent<CanvasGroup>();
            if (_compactPanelRect != null)
            {
                _compactInitialAnchoredPosition = _compactPanelRect.anchoredPosition;
                _compactInitialLocalScale = _compactPanelRect.localScale;
            }
        }

        _hasCachedInitialTransform = true;
    }

    private void ResetPanelTransform()
    {
        if (!_hasCachedInitialTransform) return;

        if (_panelRect != null)
        {
            _panelRect.anchoredPosition = _initialAnchoredPosition;
            _panelRect.localScale = _initialLocalScale;
        }
        if (_panelCanvasGroup != null)
        {
            _panelCanvasGroup.alpha = 1f;
            _panelCanvasGroup.interactable = true;
            _panelCanvasGroup.blocksRaycasts = true;
        }

        if (_compactPanelRect != null)
        {
            _compactPanelRect.anchoredPosition = _compactInitialAnchoredPosition;
            _compactPanelRect.localScale = _compactInitialLocalScale;
        }
        if (_compactCanvasGroup != null)
        {
            _compactCanvasGroup.alpha = 1f;
            _compactCanvasGroup.interactable = true;
            _compactCanvasGroup.blocksRaycasts = true;
        }
    }

    private void PlayShowAnimation()
    {
        CacheInitialPanelTransform();
        KillPanelSequence();

        if (_panelRect == null) return;

        _panelRect.anchoredPosition = _initialAnchoredPosition;
        _panelRect.localScale = _initialLocalScale * _popInStartScale;
        if (_panelCanvasGroup != null)
        {
            _panelCanvasGroup.alpha = _popInDuration > 0f ? 0f : 1f;
            _panelCanvasGroup.interactable = true;
            _panelCanvasGroup.blocksRaycasts = true;
        }

        _panelSequence = DOTween.Sequence()
            .SetUpdate(_useUnscaledTime)
            .SetLink(gameObject);

        if (_popInDuration > 0f)
        {
            _panelSequence.Append(
                _panelRect.DOScale(_initialLocalScale, _popInDuration).SetEase(_popInEase));

            if (_panelCanvasGroup != null)
            {
                _panelSequence.Join(_panelCanvasGroup.DOFade(1f, _popInDuration));
            }
        }
        else
        {
            _panelRect.localScale = _initialLocalScale;
        }

        if (_compactPanelRoot == null || _compactPanelRect == null)
        {
            _panelSequence.OnComplete(() => _panelSequence = null);
            return;
        }

        if (_frontHoldDuration > 0f)
        {
            _panelSequence.AppendInterval(_frontHoldDuration);
        }

        float transitionStart = _panelSequence.Duration();

        // 最前面フルパネルを上方向へスライドしつつフェードアウト
        Vector2 fullExitPos = _initialAnchoredPosition + new Vector2(0f, _fullExitOffsetY);
        Vector3 fullExitScale = _initialLocalScale * _fullExitScale;

        _panelSequence.InsertCallback(transitionStart, () =>
        {
            if (_panelCanvasGroup != null)
            {
                _panelCanvasGroup.interactable = false;
                _panelCanvasGroup.blocksRaycasts = false;
            }
        });

        if (_fullExitDuration > 0f)
        {
            _panelSequence.Insert(transitionStart,
                _panelRect.DOAnchorPos(fullExitPos, _fullExitDuration).SetEase(_fullExitEase));
            _panelSequence.Insert(transitionStart,
                _panelRect.DOScale(fullExitScale, _fullExitDuration).SetEase(_fullExitEase));

            if (_panelCanvasGroup != null)
            {
                _panelSequence.Insert(transitionStart,
                    _panelCanvasGroup.DOFade(0f, _fullExitDuration).SetEase(Ease.InQuad));
            }
        }

        _panelSequence.InsertCallback(transitionStart + Mathf.Max(0f, _fullExitDuration), () =>
        {
            if (_panelRoot != null)
            {
                _panelRoot.SetActive(false);
            }
        });

        // 上部コンパクトバーを少し下から目標位置へスライドイン＋フェードイン
        float compactStart = transitionStart + Mathf.Max(0f, _compactEnterDelay);
        Vector2 compactStartPos = _compactInitialAnchoredPosition + new Vector2(0f, _compactEnterOffsetY);

        // トゥイーン開始時の現在値キャプチャを確実にするため事前に開始状態へセット
        _compactPanelRect.anchoredPosition = compactStartPos;
        _compactPanelRect.localScale = _compactInitialLocalScale;
        if (_compactCanvasGroup != null)
        {
            _compactCanvasGroup.alpha = _compactEnterDuration > 0f ? 0f : 1f;
            _compactCanvasGroup.interactable = true;
            _compactCanvasGroup.blocksRaycasts = true;
        }

        _panelSequence.InsertCallback(compactStart, () =>
        {
            _isCompactView = true;
            if (_compactPanelRoot != null)
            {
                _compactPanelRoot.SetActive(true);
            }
        });

        if (_compactEnterDuration > 0f)
        {
            _panelSequence.Insert(compactStart,
                _compactPanelRect.DOAnchorPos(_compactInitialAnchoredPosition, _compactEnterDuration).SetEase(_compactEnterEase));

            if (_compactCanvasGroup != null)
            {
                _panelSequence.Insert(compactStart,
                    _compactCanvasGroup.DOFade(1f, _compactEnterDuration).SetEase(Ease.OutQuad));
            }
        }
        else
        {
            _panelSequence.InsertCallback(compactStart, () =>
            {
                if (_compactPanelRect != null)
                {
                    _compactPanelRect.anchoredPosition = _compactInitialAnchoredPosition;
                }
                if (_compactCanvasGroup != null)
                {
                    _compactCanvasGroup.alpha = 1f;
                }
            });
        }

        _panelSequence.OnComplete(() => _panelSequence = null);
    }

    private void KillPanelSequence()
    {
        if (_panelSequence != null)
        {
            _panelSequence.Kill(false);
            _panelSequence = null;
        }
    }

    private void UpdateDetailHoldState()
    {
        if (_compactPanelRoot == null || _compactPanelRect == null || _panelRoot == null || _panelRect == null) return;

        bool isHolding = IsDetailHoldActive();
        if (isHolding)
        {
            if (!_isManualExpanded)
            {
                ExpandToFullPanel();
            }
        }
        else
        {
            if (_isManualExpanded)
            {
                CollapseToCompactPanel();
            }
        }
    }

    private void ExpandToFullPanel()
    {
        CacheInitialPanelTransform();
        bool wasAlreadyFullVisible = _panelRoot != null && _panelRoot.activeSelf && !_isCompactView;
        KillPanelSequence();

        _isCompactView = false;
        _isManualExpanded = true;
        ResetMouseClickGuard();

        if (_compactCanvasGroup != null)
        {
            _compactCanvasGroup.interactable = false;
            _compactCanvasGroup.blocksRaycasts = false;
        }
        if (_compactPanelRoot != null)
        {
            _compactPanelRoot.SetActive(false);
        }

        _panelRoot.SetActive(true);
        _panelRect.anchoredPosition = _initialAnchoredPosition;
        if (_panelCanvasGroup != null)
        {
            _panelCanvasGroup.interactable = true;
            _panelCanvasGroup.blocksRaycasts = true;
        }

        if (wasAlreadyFullVisible)
        {
            _panelRect.localScale = _initialLocalScale;
            if (_panelCanvasGroup != null)
            {
                _panelCanvasGroup.alpha = 1f;
            }
            ClearCardSelectionFocus();
            return;
        }

        _panelRect.localScale = _initialLocalScale * _popInStartScale;
        if (_panelCanvasGroup != null)
        {
            _panelCanvasGroup.alpha = _popInDuration > 0f ? 0f : 1f;
        }

        _panelSequence = DOTween.Sequence()
            .SetUpdate(_useUnscaledTime)
            .SetLink(gameObject);

        if (_popInDuration > 0f)
        {
            _panelSequence.Append(
                _panelRect.DOScale(_initialLocalScale, _popInDuration).SetEase(_popInEase));
            if (_panelCanvasGroup != null)
            {
                _panelSequence.Join(_panelCanvasGroup.DOFade(1f, _popInDuration));
            }
        }
        else
        {
            _panelRect.localScale = _initialLocalScale;
        }

        _panelSequence.OnComplete(() => _panelSequence = null);
        ClearCardSelectionFocus();
    }

    private void CollapseToCompactPanel()
    {
        CacheInitialPanelTransform();
        KillPanelSequence();

        _isCompactView = true;
        _isManualExpanded = false;
        ResetMouseClickGuard();

        if (_panelCanvasGroup != null)
        {
            _panelCanvasGroup.interactable = false;
            _panelCanvasGroup.blocksRaycasts = false;
        }

        Vector2 fullExitPos = _initialAnchoredPosition + new Vector2(0f, _fullExitOffsetY);
        Vector3 fullExitScale = _initialLocalScale * _fullExitScale;
        Vector2 compactStartPos = _compactInitialAnchoredPosition + new Vector2(0f, _compactEnterOffsetY);

        _compactPanelRect.anchoredPosition = compactStartPos;
        _compactPanelRect.localScale = _compactInitialLocalScale;
        if (_compactCanvasGroup != null)
        {
            _compactCanvasGroup.alpha = _compactEnterDuration > 0f ? 0f : 1f;
            _compactCanvasGroup.interactable = true;
            _compactCanvasGroup.blocksRaycasts = true;
        }

        _panelSequence = DOTween.Sequence()
            .SetUpdate(_useUnscaledTime)
            .SetLink(gameObject);

        if (_fullExitDuration > 0f && _panelRoot.activeSelf)
        {
            _panelSequence.Insert(0f,
                _panelRect.DOAnchorPos(fullExitPos, _fullExitDuration).SetEase(_fullExitEase));
            _panelSequence.Insert(0f,
                _panelRect.DOScale(fullExitScale, _fullExitDuration).SetEase(_fullExitEase));
            if (_panelCanvasGroup != null)
            {
                _panelSequence.Insert(0f,
                    _panelCanvasGroup.DOFade(0f, _fullExitDuration).SetEase(Ease.InQuad));
            }
        }

        _panelSequence.InsertCallback(Mathf.Max(0f, _fullExitDuration), () =>
        {
            if (_panelRoot != null)
            {
                _panelRoot.SetActive(false);
            }
        });

        float compactStart = Mathf.Max(0f, _compactEnterDelay);
        _panelSequence.InsertCallback(compactStart, () =>
        {
            if (_compactPanelRoot != null)
            {
                _compactPanelRoot.SetActive(true);
            }
        });

        if (_compactEnterDuration > 0f)
        {
            _panelSequence.Insert(compactStart,
                _compactPanelRect.DOAnchorPos(_compactInitialAnchoredPosition, _compactEnterDuration).SetEase(_compactEnterEase));
            if (_compactCanvasGroup != null)
            {
                _panelSequence.Insert(compactStart,
                    _compactCanvasGroup.DOFade(1f, _compactEnterDuration).SetEase(Ease.OutQuad));
            }
        }
        else
        {
            _panelSequence.InsertCallback(compactStart, () =>
            {
                if (_compactPanelRect != null)
                {
                    _compactPanelRect.anchoredPosition = _compactInitialAnchoredPosition;
                }
                if (_compactCanvasGroup != null)
                {
                    _compactCanvasGroup.alpha = 1f;
                }
            });
        }

        _panelSequence.OnComplete(() => _panelSequence = null);
        ClearCardSelectionFocus();
    }

    private static bool IsDetailHoldActive()
    {
        if (Keyboard.current != null && Keyboard.current.tabKey.isPressed)
        {
            return true;
        }

        var gamepad = Gamepad.current;
        if (gamepad == null) return false;

        if (gamepad is DualShockGamepad dualShock &&
            dualShock.touchpadButton != null &&
            dualShock.touchpadButton.isPressed)
        {
            return true;
        }

        var touchpadControl = gamepad.TryGetChildControl<ButtonControl>("touchpadButton");
        return touchpadControl != null && touchpadControl.isPressed;
    }

    private void Update()
    {
        if (!_isShowing || _hasSelected) return;

        // クリック直後やフォーカス復帰で Space が反応しないよう常にフォーカスを外す
        ClearCardSelectionFocus();

        UpdateDetailHoldState();

        if (Keyboard.current != null)
        {
            if (Keyboard.current.digit1Key.wasPressedThisFrame || Keyboard.current.numpad1Key.wasPressedThisFrame)
            {
                SelectChoice(0);
                return;
            }
            if (Keyboard.current.digit2Key.wasPressedThisFrame || Keyboard.current.numpad2Key.wasPressedThisFrame)
            {
                SelectChoice(1);
                return;
            }
            if (Keyboard.current.digit3Key.wasPressedThisFrame || Keyboard.current.numpad3Key.wasPressedThisFrame)
            {
                SelectChoice(2);
                return;
            }
        }

        if (Gamepad.current != null)
        {
            if (Gamepad.current.dpad.left.wasPressedThisFrame)
            {
                SelectChoice(0);
            }
            else if (Gamepad.current.dpad.up.wasPressedThisFrame)
            {
                SelectChoice(1);
            }
            else if (Gamepad.current.dpad.right.wasPressedThisFrame)
            {
                SelectChoice(2);
            }
        }
    }

    private void ClearCardSelectionFocus()
    {
        var es = EventSystem.current;
        if (es == null || es.currentSelectedGameObject == null) return;

        if (ContainsSelectedSlot(_choiceSlots, es.currentSelectedGameObject) ||
            ContainsSelectedSlot(_compactChoiceSlots, es.currentSelectedGameObject))
        {
            es.SetSelectedGameObject(null);
        }
    }

    private static bool ContainsSelectedSlot(ChoiceSlot[] slots, GameObject selected)
    {
        if (slots == null) return false;
        for (int i = 0; i < slots.Length; i++)
        {
            if (slots[i].CardButton != null && selected == slots[i].CardButton.gameObject)
            {
                return true;
            }
        }
        return false;
    }

    private void SelectChoice(int index)
    {
        if (!_isShowing || _hasSelected || index < 0 || index >= _currentChoices.Count) return;

        _hasSelected = true;
        int chosenCatalogIndex = _currentChoices[index].CatalogIndex;
        var cb = _onSelectedIndexCallback;
        Hide();
        cb?.Invoke(chosenCatalogIndex);
    }
}
