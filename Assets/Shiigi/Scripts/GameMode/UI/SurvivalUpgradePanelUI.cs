using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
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

    [SerializeField] private GameObject _panelRoot;
    [SerializeField] private TMP_Text _headerTitleText;
    [SerializeField] private TMP_Text _countdownText;
    [SerializeField] private TMP_Text _waitingNoticeText;
    [SerializeField] private ChoiceSlot[] _choiceSlots = new ChoiceSlot[3];

    private readonly List<PresentedChoice> _currentChoices = new List<PresentedChoice>(3);
    private Action<int> _onSelectedIndexCallback;
    private bool _hasSelected;
    private bool _isShowing;

    public bool IsShowing => _isShowing;

    private void Awake()
    {
        for (int i = 0; i < _choiceSlots.Length; i++)
        {
            int index = i;
            var btn = _choiceSlots[i].CardButton;
            if (btn != null)
            {
                btn.onClick.AddListener(() => SelectChoice(index));
            }
        }

        if (_panelRoot != null)
        {
            _panelRoot.SetActive(false);
        }
    }

    public void ShowChoices(
        int reachedLevel,
        int pendingCount,
        SurvivalUpgradeCatalogConfig catalog,
        Dictionary<int, int> currentStacks,
        Action<int> onSelectedIndex)
    {
        _onSelectedIndexCallback = onSelectedIndex;
        _hasSelected = false;
        _isShowing = true;
        _currentChoices.Clear();

        if (catalog != null && catalog.Upgrades != null && catalog.Upgrades.Count > 0)
        {
            int[] picked = catalog.PickRandomIndices(_choiceSlots.Length, currentStacks);
            for (int i = 0; i < picked.Length; i++)
            {
                var effect = catalog.FindByIndex(picked[i]);
                if (effect == null) continue;
                _currentChoices.Add(new PresentedChoice
                {
                    CatalogIndex = picked[i],
                    Tag = effect.Tag,
                    Title = effect.Title,
                    Description = effect.Description,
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
            _headerTitleText.text = $"LEVEL {reachedLevel:00} UP!  のうりょくをえらぶ";
        }
        if (_countdownText != null)
        {
            _countdownText.text = pendingCount > 1
                ? $"キー [1][2][3] / クリック / パッド じゅうじキー（のこり {pendingCount} かい）"
                : "キー [1][2][3] / クリック / パッド じゅうじキー でえらぶ";
        }
        if (_waitingNoticeText != null)
        {
            _waitingNoticeText.gameObject.SetActive(false);
        }

        for (int i = 0; i < _choiceSlots.Length; i++)
        {
            var slot = _choiceSlots[i];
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
                if (slot.DescriptionText != null) slot.DescriptionText.text = choice.Description;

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

        if (_panelRoot != null)
        {
            _panelRoot.SetActive(true);
        }

        ClearCardSelectionFocus();
    }

    public void Hide()
    {
        _isShowing = false;
        _onSelectedIndexCallback = null;
        if (_panelRoot != null)
        {
            _panelRoot.SetActive(false);
        }
        ClearCardSelectionFocus();
    }

    private void Update()
    {
        if (!_isShowing || _hasSelected) return;

        // クリック直後やフォーカス復帰で Space が反応しないよう常にフォーカスを外す
        ClearCardSelectionFocus();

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

        for (int i = 0; i < _choiceSlots.Length; i++)
        {
            if (_choiceSlots[i].CardButton != null &&
                es.currentSelectedGameObject == _choiceSlots[i].CardButton.gameObject)
            {
                es.SetSelectedGameObject(null);
                return;
            }
        }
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
