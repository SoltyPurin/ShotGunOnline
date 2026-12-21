using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

/// <summary>
/// サバイバルモードの「画面下部中央クールダウンアイコンバー」および
/// 「Tab / タッチパッド長押しで開く取得済み能力一覧（ビルド履歴）パネル」を管理する HUD コントローラー。
/// すべての UI 要素は MP_SurvivalMode シーン上に直接配置され、SerializeField 参照で値を反映する。
/// </summary>
public class SurvivalBuildHudUI : MonoBehaviour
{
    [Serializable]
    public class CooldownSlotView
    {
        public GameObject Root;
        public Image BackgroundImage;
        public Image IconImage;
        public Image AccentBarImage;
        public Image CooldownOverlayImage;
        public TMP_Text LabelText;
        public TMP_Text LevelText;
        public TMP_Text TimerText;
        public Outline BorderOutline;
    }

    [Serializable]
    public class HistorySlotView
    {
        public GameObject Root;
        public Image AccentBarImage;
        public TMP_Text TitleText;
        public TMP_Text TagText;
        public TMP_Text DescText;
    }

    [Header("連携参照")]
    [SerializeField] private SurvivalUpgradePanelUI _upgradePanel;

    [Header("下部中央クールダウンアイコンバー")]
    [SerializeField] private GameObject _cooldownBarRoot;
    [SerializeField] private CooldownSlotView[] _cooldownSlots = new CooldownSlotView[6];

    [Header("取得履歴ヒントバー（下部）")]
    [SerializeField] private GameObject _historyHintRoot;
    [SerializeField] private TMP_Text _historyHintText;

    [Header("取得済み能力一覧パネル（Tab / タッチパッド長押し）")]
    [SerializeField] private GameObject _historyPanelRoot;
    [SerializeField] private TMP_Text _historyHeaderText;
    [SerializeField] private TMP_Text _historyEmptyText;
    [SerializeField] private HistorySlotView[] _historySlots = new HistorySlotView[12];

    private struct OwnedUpgradeEntry
    {
        public SurvivalUpgradeEffectSO Effect;
        public int Stacks;
    }

    private readonly List<OwnedUpgradeEntry> _ownedBuffer = new List<OwnedUpgradeEntry>(16);
    private readonly List<OwnedUpgradeEntry> _cooldownBuffer = new List<OwnedUpgradeEntry>(8);
    private bool _isHistoryVisible;

    private void Awake()
    {
        if (_cooldownBarRoot != null)
        {
            _cooldownBarRoot.SetActive(false);
        }
        if (_historyHintRoot != null)
        {
            _historyHintRoot.SetActive(false);
        }
        if (_historyPanelRoot != null)
        {
            _historyPanelRoot.SetActive(false);
        }
    }

    private void Update()
    {
        var manager = SurvivalModeManager.Instance;
        if (manager == null || !manager.IsGameActive)
        {
            HideAll();
            return;
        }

        var localState = manager.GetLocalPlayerState();
        var catalog = manager.UpgradeCatalog;
        if (localState == null || catalog == null)
        {
            HideAll();
            return;
        }

        CollectOwnedUpgrades(localState, catalog);
        RefreshCooldownBar(localState);

        bool upgradePanelOpen = _upgradePanel != null && _upgradePanel.IsShowing;
        bool wantHistory = !upgradePanelOpen && IsHistoryHoldActive();

        if (wantHistory != _isHistoryVisible)
        {
            _isHistoryVisible = wantHistory;
            if (_historyPanelRoot != null)
            {
                _historyPanelRoot.SetActive(_isHistoryVisible);
            }
        }

        if (_isHistoryVisible)
        {
            RefreshHistoryPanel(localState);
        }

        if (_historyHintRoot != null)
        {
            bool showHint = !upgradePanelOpen && !_isHistoryVisible && _ownedBuffer.Count > 0;
            _historyHintRoot.SetActive(showHint);
            if (showHint && _historyHintText != null)
            {
                _historyHintText.text = $"[Tab] / タッチパッド ながおし：のうりょく ({_ownedBuffer.Count})";
            }
        }
    }

    private void HideAll()
    {
        _isHistoryVisible = false;
        if (_cooldownBarRoot != null && _cooldownBarRoot.activeSelf)
        {
            _cooldownBarRoot.SetActive(false);
        }
        if (_historyHintRoot != null && _historyHintRoot.activeSelf)
        {
            _historyHintRoot.SetActive(false);
        }
        if (_historyPanelRoot != null && _historyPanelRoot.activeSelf)
        {
            _historyPanelRoot.SetActive(false);
        }
    }

    private void CollectOwnedUpgrades(SurvivalPlayerState state, SurvivalUpgradeCatalogConfig catalog)
    {
        _ownedBuffer.Clear();
        _cooldownBuffer.Clear();

        var stacksMap = state.OwnedUpgradeStacks;
        if (stacksMap == null || stacksMap.Count == 0) return;

        // カタログ定義順で安定した並びに揃える
        int totalCount = catalog.Upgrades != null ? catalog.Upgrades.Count : 0;
        for (int i = 0; i < totalCount; i++)
        {
            if (!stacksMap.TryGetValue(i, out int stacks) || stacks <= 0) continue;
            var effect = catalog.FindByIndex(i) as SurvivalUpgradeEffectSO;
            if (effect == null) continue;
            if (SurvivalUpgradeEffectSO.IsSupersededByOwnedEvolution(effect, stacksMap, catalog))
            {
                continue;
            }

            var entry = new OwnedUpgradeEntry { Effect = effect, Stacks = stacks };
            _ownedBuffer.Add(entry);
            if (effect.HasSkillCooldown)
            {
                _cooldownBuffer.Add(entry);
            }
        }
    }

    private void RefreshCooldownBar(SurvivalPlayerState state)
    {
        if (_cooldownBarRoot == null || _cooldownSlots == null) return;

        bool hasAny = _cooldownBuffer.Count > 0;
        if (_cooldownBarRoot.activeSelf != hasAny)
        {
            _cooldownBarRoot.SetActive(hasAny);
        }
        if (!hasAny) return;

        for (int i = 0; i < _cooldownSlots.Length; i++)
        {
            var slot = _cooldownSlots[i];
            if (slot == null || slot.Root == null) continue;

            if (i >= _cooldownBuffer.Count)
            {
                if (slot.Root.activeSelf) slot.Root.SetActive(false);
                continue;
            }

            if (!slot.Root.activeSelf) slot.Root.SetActive(true);
            var entry = _cooldownBuffer[i];
            var effect = entry.Effect;

            bool onCooldown = state.TryGetLocalSkillCooldown(effect.Id, out float remaining, out float total);
            float ratio = onCooldown && total > 0.01f ? Mathf.Clamp01(remaining / total) : 0f;

            if (slot.AccentBarImage != null)
            {
                slot.AccentBarImage.color = effect.AccentColor;
            }
            if (slot.IconImage != null)
            {
                bool hasIcon = effect.Icon != null;
                slot.IconImage.enabled = hasIcon;
                if (hasIcon)
                {
                    slot.IconImage.sprite = effect.Icon;
                    slot.IconImage.color = onCooldown
                        ? new Color(0.55f, 0.55f, 0.6f, 1f)
                        : Color.white;
                }
            }
            if (slot.CooldownOverlayImage != null)
            {
                slot.CooldownOverlayImage.fillAmount = ratio;
                slot.CooldownOverlayImage.enabled = onCooldown;
            }
            if (slot.LabelText != null)
            {
                // アイコンがある場合は文字ラベルを隠し、アイコン未設定時のみフォールバック表示
                bool showFallbackLabel = effect.Icon == null;
                slot.LabelText.gameObject.SetActive(showFallbackLabel);
                if (showFallbackLabel)
                {
                    slot.LabelText.text = effect.CooldownShortLabel;
                    slot.LabelText.color = onCooldown
                        ? new Color(0.68f, 0.68f, 0.72f, 1f)
                        : Color.white;
                }
            }
            if (slot.LevelText != null)
            {
                bool isMax = effect.MaxStacks > 0 && entry.Stacks >= effect.MaxStacks;
                slot.LevelText.text = effect.IsEvolution
                    ? (isMax ? "★MAX" : $"★Lv.{entry.Stacks}")
                    : (isMax ? "MAX" : $"Lv.{entry.Stacks}");
            }
            if (slot.TimerText != null)
            {
                // 待機中（READY）はアイコンを見やすくするためタイマーを隠し、クールダウン中のみ残り秒数を表示
                slot.TimerText.gameObject.SetActive(onCooldown);
                if (onCooldown)
                {
                    slot.TimerText.text = $"{remaining:0.0}";
                    slot.TimerText.color = new Color(1.0f, 0.90f, 0.42f, 1f);
                }
            }
            if (slot.BorderOutline != null)
            {
                Color c = effect.AccentColor;
                c.a = onCooldown ? 0.30f : 0.95f;
                slot.BorderOutline.effectColor = c;
            }
        }
    }

    private void RefreshHistoryPanel(SurvivalPlayerState state)
    {
        if (_historyHeaderText != null)
        {
            int totalStacks = 0;
            for (int i = 0; i < _ownedBuffer.Count; i++) totalStacks += _ownedBuffer[i].Stacks;
            _historyHeaderText.text = $"しゅとく のうりょく いちらん  (Lv.{state.Level} / ごうけい {totalStacks})";
        }

        if (_historyEmptyText != null)
        {
            _historyEmptyText.gameObject.SetActive(_ownedBuffer.Count == 0);
        }

        if (_historySlots == null) return;

        for (int i = 0; i < _historySlots.Length; i++)
        {
            var slot = _historySlots[i];
            if (slot == null || slot.Root == null) continue;

            if (i >= _ownedBuffer.Count)
            {
                if (slot.Root.activeSelf) slot.Root.SetActive(false);
                continue;
            }

            if (!slot.Root.activeSelf) slot.Root.SetActive(true);
            var entry = _ownedBuffer[i];
            var effect = entry.Effect;

            if (slot.AccentBarImage != null)
            {
                slot.AccentBarImage.color = effect.AccentColor;
            }
            if (slot.TitleText != null)
            {
                bool isMax = effect.MaxStacks > 0 && entry.Stacks >= effect.MaxStacks;
                string prefix = effect.IsEvolution ? "★" : string.Empty;
                string lvSuffix = isMax ? "MAX" : $"Lv.{entry.Stacks}";
                slot.TitleText.text = $"{prefix}{effect.Title}  {lvSuffix}";
            }
            if (slot.TagText != null)
            {
                slot.TagText.text = effect.Tag;
                slot.TagText.color = effect.AccentColor;
            }
            if (slot.DescText != null)
            {
                slot.DescText.richText = true;
                slot.DescText.text = SurvivalUpgradeDescriptionFormatter.Format(
                    effect.GetDisplayDescription(Mathf.Max(0, entry.Stacks - 1)),
                    effect.AccentColor);
            }
        }
    }

    private static bool IsHistoryHoldActive()
    {
        if (Keyboard.current != null && Keyboard.current.tabKey.isPressed)
        {
            return true;
        }

        var gamepad = Gamepad.current;
        if (gamepad != null)
        {
            if (gamepad.selectButton != null && gamepad.selectButton.isPressed)
            {
                return true;
            }
            var touchpad = gamepad.TryGetChildControl<UnityEngine.InputSystem.Controls.ButtonControl>("touchpadButton");
            if (touchpad != null && touchpad.isPressed)
            {
                return true;
            }
        }

        return false;
    }
}
