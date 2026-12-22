using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

/// <summary>
/// マッチロビー（ルーム画面）からサバイバルモードのアップグレードスキル一覧を閲覧するモーダルUI。
/// SurvivalUpgradeCatalogConfig の全スキルをレアリティ/進化順に色強調付きで表示する。
/// </summary>
public class LobbySurvivalSkillListUI : LobbyViewBase
{
    [Header("データ参照")]
    [SerializeField] private SurvivalUpgradeCatalogConfig _upgradeCatalog;

    [Header("UI 参照（シーン上で配置）")]
    [SerializeField] private TMP_Text _headerTitleText;
    [SerializeField] private TMP_Text _countText;
    [SerializeField] private Button _closeButton;
    [SerializeField] private Button _dimmerButton;
    [SerializeField] private ScrollRect _scrollRect;
    [SerializeField] private Transform _contentContainer;
    [SerializeField] private LobbySurvivalSkillEntryUI _skillEntryPrefab;
    [SerializeField] private float _gamepadScrollSpeed = 1.6f;

    private readonly List<LobbySurvivalSkillEntryUI> _spawnedEntries = new List<LobbySurvivalSkillEntryUI>(32);
    private readonly List<SurvivalUpgradeEffectSO> _builtEffects = new List<SurvivalUpgradeEffectSO>(32);
    private GameObject _previousSelectedObject;

    protected override void Awake()
    {
        _viewType = UIViewType.ModalDialog;
        base.Awake();

        if (_closeButton != null)
        {
            _closeButton.onClick.AddListener(Close);
            UIButtonSound.ConfigureButton(_closeButton, UIButtonType.Cancel);
        }
        if (_dimmerButton != null)
        {
            _dimmerButton.onClick.AddListener(Close);
        }
    }

    public void Open()
    {
        if (IsVisible && gameObject.activeInHierarchy) return;

        _previousSelectedObject = EventSystem.current != null ? EventSystem.current.currentSelectedGameObject : null;
        if (!gameObject.activeSelf)
        {
            gameObject.SetActive(true);
        }
        BuildListIfNeeded();
        RebuildScrollLayout();

        if (_scrollRect != null)
        {
            _scrollRect.verticalNormalizedPosition = 1f;
        }

        transform.SetAsLastSibling();
        ShowAsync().Forget();
    }

    public void Close()
    {
        if (!IsVisible && !gameObject.activeSelf) return;
        HideAsync().Forget();
    }

    protected override void OnShowCompleted()
    {
        RebuildScrollLayout();
        if (_scrollRect != null)
        {
            _scrollRect.verticalNormalizedPosition = 1f;
        }
        FocusDefaultElement();
    }

    private void RebuildScrollLayout()
    {
        if (_contentContainer is RectTransform contentRect)
        {
            Canvas.ForceUpdateCanvases();
            LayoutRebuilder.ForceRebuildLayoutImmediate(contentRect);
            Canvas.ForceUpdateCanvases();
        }
    }

    protected override void OnHideCompleted()
    {
        if (EventSystem.current != null &&
            _previousSelectedObject != null &&
            _previousSelectedObject.activeInHierarchy)
        {
            EventSystem.current.SetSelectedGameObject(_previousSelectedObject);
        }
        _previousSelectedObject = null;
    }

    public override GameObject GetDefaultFocusTarget()
    {
        return _closeButton != null && _closeButton.gameObject.activeInHierarchy
            ? _closeButton.gameObject
            : null;
    }

    protected override void Update()
    {
        base.Update();
        if (!IsVisible || !gameObject.activeInHierarchy || !IsTopActiveView) return;

        if (LobbyUIInputHelper.WasCancelPressedThisFrame())
        {
            UISound.Play(UISoundType.Cancel);
            Close();
            return;
        }

        HandleScrollInput();
    }

    private void HandleScrollInput()
    {
        if (_scrollRect == null || _scrollRect.content == null || _scrollRect.viewport == null) return;

        float scrollableHeight = _scrollRect.content.rect.height - _scrollRect.viewport.rect.height;
        if (scrollableHeight <= 1f) return;

        // マウスホイール入力を直接処理（InputSystem設定差異でも確実にスクロールさせる）
        var mouse = Mouse.current;
        if (mouse != null)
        {
            float wheelY = mouse.scroll.ReadValue().y;
            if (Mathf.Abs(wheelY) > 0.01f)
            {
                float stepPixels = Mathf.Sign(wheelY) * 140f;
                float deltaNorm = stepPixels / scrollableHeight;
                _scrollRect.verticalNormalizedPosition = Mathf.Clamp01(_scrollRect.verticalNormalizedPosition + deltaNorm);
                return;
            }
        }

        float scrollAxis = 0f;
        var pad = Gamepad.current;
        if (pad != null)
        {
            float stickY = pad.rightStick.y.ReadValue();
            if (Mathf.Abs(stickY) < 0.2f)
            {
                stickY = pad.leftStick.y.ReadValue();
            }
            if (Mathf.Abs(stickY) >= 0.2f)
            {
                scrollAxis = stickY;
            }
            else if (pad.dpad.up.isPressed)
            {
                scrollAxis = 1f;
            }
            else if (pad.dpad.down.isPressed)
            {
                scrollAxis = -1f;
            }
        }

        var kb = Keyboard.current;
        if (Mathf.Approximately(scrollAxis, 0f) && kb != null)
        {
            if (kb.upArrowKey.isPressed || kb.wKey.isPressed) scrollAxis = 1f;
            else if (kb.downArrowKey.isPressed || kb.sKey.isPressed) scrollAxis = -1f;
        }

        if (!Mathf.Approximately(scrollAxis, 0f))
        {
            float pixelsPerSec = 950f * Mathf.Max(0.2f, _gamepadScrollSpeed);
            float deltaNorm = (scrollAxis * pixelsPerSec * Time.unscaledDeltaTime) / scrollableHeight;
            _scrollRect.verticalNormalizedPosition = Mathf.Clamp01(_scrollRect.verticalNormalizedPosition + deltaNorm);
        }
    }

    private void BuildListIfNeeded()
    {
        var catalog = _upgradeCatalog != null ? _upgradeCatalog : SurvivalModeManager.Instance?.UpgradeCatalog;
        if (catalog == null || _skillEntryPrefab == null || _contentContainer == null)
        {
            return;
        }

        var upgrades = catalog.Upgrades;
        var sorted = new List<SurvivalUpgradeEffectSO>(upgrades.Count);
        for (int i = 0; i < upgrades.Count; i++)
        {
            var eff = upgrades[i];
            if (eff != null && eff.Enabled)
            {
                sorted.Add(eff);
            }
        }

        // 通常スキル（Common→Rare→Epic→Legendary / ボス宝箱限定）のあとに進化スキルを並べて見やすく整理
        sorted.Sort((a, b) =>
        {
            int evoCmp = a.IsEvolution.CompareTo(b.IsEvolution);
            if (evoCmp != 0) return evoCmp;
            int bossCmp = a.BossChestOnly.CompareTo(b.BossChestOnly);
            if (bossCmp != 0) return bossCmp;
            int rarityCmp = a.Rarity.CompareTo(b.Rarity);
            if (rarityCmp != 0) return rarityCmp;
            return string.CompareOrdinal(a.Title, b.Title);
        });

        if (IsSameEffectList(_builtEffects, sorted))
        {
            return;
        }

        for (int i = 0; i < _spawnedEntries.Count; i++)
        {
            if (_spawnedEntries[i] != null)
            {
                Destroy(_spawnedEntries[i].gameObject);
            }
        }
        _spawnedEntries.Clear();
        _builtEffects.Clear();
        _builtEffects.AddRange(sorted);

        for (int i = 0; i < sorted.Count; i++)
        {
            var entry = Instantiate(_skillEntryPrefab, _contentContainer);
            entry.gameObject.SetActive(true);
            entry.Setup(sorted[i]);
            _spawnedEntries.Add(entry);
        }

        if (_countText != null)
        {
            _countText.text = $"ぜん {sorted.Count} しゅるい";
        }
    }

    private static bool IsSameEffectList(List<SurvivalUpgradeEffectSO> a, List<SurvivalUpgradeEffectSO> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
        {
            if (a[i] != b[i]) return false;
        }
        return true;
    }
}
