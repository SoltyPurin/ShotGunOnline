using Cysharp.Threading.Tasks;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// 直接接続クライアントのトランスポートプロトコル選択モード。
/// </summary>
public enum DirectConnectionProtocolMode
{
    /// <summary>短時間 UDP で試行し、繋がらなければ自動で WS/TCP へフォールバックする。</summary>
    Auto = 0,
    /// <summary>UDP のみで接続を試行する。</summary>
    Udp = 1,
    /// <summary>WS/TCP のみで接続を試行する。</summary>
    Tcp = 2
}

/// <summary>
/// キーボード／マウス操作時に直接テキスト入力（IME対応）を行うモーダルダイアログ。
/// </summary>
public class LobbyTextInputDialogUI : LobbyModalDialogBase<(bool Confirmed, string Text)>
{
    private const int DefaultMaxLength = 20;

    private static readonly Color ProtocolSelectedBgColor = new Color(0.776f, 0.537f, 0.137f, 1f);
    private static readonly Color ProtocolUnselectedBgColor = new Color(0.16f, 0.125f, 0.09f, 0.96f);
    private static readonly Color ProtocolSelectedTextColor = new Color(0.1f, 0.07f, 0.04f, 1f);
    private static readonly Color ProtocolUnselectedTextColor = new Color(0.9f, 0.84f, 0.72f, 1f);

    [SerializeField] private TMP_Text _titleText;
    [SerializeField] private Text _counterText;
    [SerializeField] private InputField _inputField;
    [SerializeField] private Button _confirmButton;
    [SerializeField] private Button _cancelButton;
    [Header("直接接続用プロトコル選択（プレハブ配置）")]
    [SerializeField] private GameObject _protocolSelectorRoot;
    [SerializeField] private Button _protocolAutoButton;
    [SerializeField] private Button _protocolUdpButton;
    [SerializeField] private Button _protocolTcpButton;
    [SerializeField] private Color _blockerColor = new Color(0.02f, 0.013f, 0.007f, 0.78f);

    private int _maxLength = DefaultMaxLength;
    private bool _isBound;
    private bool _isProtocolSelectorVisible;
    private DirectConnectionProtocolMode _selectedProtocolMode = DirectConnectionProtocolMode.Auto;

    public DirectConnectionProtocolMode SelectedProtocolMode => _selectedProtocolMode;

    public static async UniTask<(bool Confirmed, string Text)> OpenAsync(
        Canvas parentCanvas,
        string initialText = "",
        string title = "テキストを入力",
        int maxLength = DefaultMaxLength,
        LobbyTextInputDialogUI prefab = null)
    {
        var result = await OpenWithProtocolAsync(
            parentCanvas,
            initialText,
            title,
            maxLength,
            prefab,
            showProtocolSelector: false,
            initialProtocolMode: DirectConnectionProtocolMode.Auto);
        return (result.Confirmed, result.Text);
    }

    public static async UniTask<(bool Confirmed, string Text, DirectConnectionProtocolMode ProtocolMode)> OpenWithProtocolAsync(
        Canvas parentCanvas,
        string initialText = "",
        string title = "テキストを入力",
        int maxLength = DefaultMaxLength,
        LobbyTextInputDialogUI prefab = null,
        bool showProtocolSelector = true,
        DirectConnectionProtocolMode initialProtocolMode = DirectConnectionProtocolMode.Auto)
    {
        if (parentCanvas == null)
        {
            Debug.LogError("[LobbyTextInputDialogUI] parentCanvas が null のため入力ダイアログを開けません。");
            return (false, initialText ?? string.Empty, initialProtocolMode);
        }

        LobbyTextInputDialogUI instance = parentCanvas.GetComponentInChildren<LobbyTextInputDialogUI>(true);
        if (instance == null)
        {
            if (prefab == null)
            {
                Debug.LogError("[LobbyTextInputDialogUI] 入力ダイアログのプレハブが設定されていません。");
                return (false, initialText ?? string.Empty, initialProtocolMode);
            }

            instance = Instantiate(prefab, parentCanvas.transform, false);
            instance.name = prefab.name;
        }

        var (confirmed, text) = await instance.OpenDialogAsync(initialText, title, maxLength, showProtocolSelector, initialProtocolMode);
        return (confirmed, text, instance.SelectedProtocolMode);
    }

    protected override void Awake()
    {
        base.Awake();
        BindButtonsIfNeeded();
    }

    protected override void OnDestroy()
    {
        if (_isBound)
        {
            if (_inputField != null)
            {
                _inputField.onValueChanged.RemoveListener(HandleValueChanged);
            }
            if (_confirmButton != null)
            {
                _confirmButton.onClick.RemoveListener(ConfirmInput);
            }
            if (_cancelButton != null)
            {
                _cancelButton.onClick.RemoveListener(CancelInput);
            }
            if (_protocolAutoButton != null)
            {
                _protocolAutoButton.onClick.RemoveListener(SelectAutoProtocol);
            }
            if (_protocolUdpButton != null)
            {
                _protocolUdpButton.onClick.RemoveListener(SelectUdpProtocol);
            }
            if (_protocolTcpButton != null)
            {
                _protocolTcpButton.onClick.RemoveListener(SelectTcpProtocol);
            }
            _isBound = false;
        }

        base.OnDestroy();
    }

    private void BindButtonsIfNeeded()
    {
        if (_isBound) return;
        _isBound = true;

        if (_inputField != null)
        {
            if (_inputField.textComponent != null)
            {
                _inputField.textComponent.supportRichText = false;
            }
            _inputField.onValueChanged.AddListener(HandleValueChanged);
        }

        if (_confirmButton != null)
        {
            _confirmButton.onClick.AddListener(ConfirmInput);
            UIButtonSound.ConfigureButton(_confirmButton, UIButtonType.Default);
        }

        if (_cancelButton != null)
        {
            _cancelButton.onClick.AddListener(CancelInput);
            UIButtonSound.ConfigureButton(_cancelButton, UIButtonType.Cancel);
        }

        if (_protocolAutoButton != null)
        {
            _protocolAutoButton.onClick.AddListener(SelectAutoProtocol);
            UIButtonSound.ConfigureButton(_protocolAutoButton, UIButtonType.SubAction);
        }
        if (_protocolUdpButton != null)
        {
            _protocolUdpButton.onClick.AddListener(SelectUdpProtocol);
            UIButtonSound.ConfigureButton(_protocolUdpButton, UIButtonType.SubAction);
        }
        if (_protocolTcpButton != null)
        {
            _protocolTcpButton.onClick.AddListener(SelectTcpProtocol);
            UIButtonSound.ConfigureButton(_protocolTcpButton, UIButtonType.SubAction);
        }
    }

    public async UniTask<(bool Confirmed, string Text)> OpenDialogAsync(
        string initialText = "",
        string title = "テキストを入力",
        int maxLength = DefaultMaxLength,
        bool showProtocolSelector = false,
        DirectConnectionProtocolMode initialProtocolMode = DirectConnectionProtocolMode.Auto)
    {
        BindButtonsIfNeeded();

        _maxLength = Mathf.Max(1, maxLength);
        string safeInitial = TrimToMaxLength(initialText ?? string.Empty);

        _isProtocolSelectorVisible = showProtocolSelector;
        _selectedProtocolMode = initialProtocolMode;
        if (_protocolSelectorRoot != null)
        {
            _protocolSelectorRoot.SetActive(_isProtocolSelectorVisible);
        }
        RefreshProtocolButtonVisuals();

        if (_titleText != null && !string.IsNullOrEmpty(title))
        {
            _titleText.text = title;
        }

        if (_inputField != null)
        {
            _inputField.characterLimit = _maxLength;
            _inputField.readOnly = false;
            _inputField.shouldActivateOnSelect = true;
            _inputField.SetTextWithoutNotify(safeInitial);
        }

        UpdateCounter(safeInitial);

        transform.SetAsLastSibling();
        EnsureModalBlocker(_blockerColor);

        var utcs = BeginResultWait();
        await ShowModalAnimatedSafelyAsync();

        FocusInputField();
        return await utcs.Task;
    }

    public override GameObject GetDefaultFocusTarget()
    {
        if (_inputField != null && _inputField.gameObject.activeInHierarchy)
        {
            return _inputField.gameObject;
        }
        return _confirmButton != null ? _confirmButton.gameObject : null;
    }

    protected override void Update()
    {
        base.Update();
        if (!CanProcessModalInput) return;

        if (LobbyUIInputHelper.WasCancelPressedThisFrame())
        {
            UISound.Play(UISoundType.Cancel);
            CancelInput();
            return;
        }

        if (LobbyUIInputHelper.WasImeSafeEnterPressedThisFrame())
        {
            bool isCancelFocused = EventSystem.current != null &&
                                   _cancelButton != null &&
                                   EventSystem.current.currentSelectedGameObject == _cancelButton.gameObject;
            if (!isCancelFocused)
            {
                UISound.Play(UISoundType.Enter);
                ConfirmInput();
            }
        }
    }

    private void FocusInputField()
    {
        if (_inputField == null || !_inputField.gameObject.activeInHierarchy) return;

        if (EventSystem.current != null)
        {
            EventSystem.current.SetSelectedGameObject(_inputField.gameObject);
        }
        _inputField.ActivateInputField();
        _inputField.MoveTextEnd(false);
    }

    private void HandleValueChanged(string value)
    {
        UpdateCounter(value);

        if (_isProtocolSelectorVisible && !string.IsNullOrWhiteSpace(value))
        {
            string trimmed = value.Trim();
            if (trimmed.StartsWith("ws://", System.StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("wss://", System.StringComparison.OrdinalIgnoreCase))
            {
                if (_selectedProtocolMode != DirectConnectionProtocolMode.Tcp)
                {
                    _selectedProtocolMode = DirectConnectionProtocolMode.Tcp;
                    RefreshProtocolButtonVisuals();
                }
            }
            else if (trimmed.StartsWith("udp://", System.StringComparison.OrdinalIgnoreCase))
            {
                if (_selectedProtocolMode != DirectConnectionProtocolMode.Udp)
                {
                    _selectedProtocolMode = DirectConnectionProtocolMode.Udp;
                    RefreshProtocolButtonVisuals();
                }
            }
        }
    }

    private void SelectAutoProtocol() => SetProtocolModeFromButton(DirectConnectionProtocolMode.Auto);
    private void SelectUdpProtocol() => SetProtocolModeFromButton(DirectConnectionProtocolMode.Udp);
    private void SelectTcpProtocol() => SetProtocolModeFromButton(DirectConnectionProtocolMode.Tcp);

    private void SetProtocolModeFromButton(DirectConnectionProtocolMode mode)
    {
        _selectedProtocolMode = mode;
        StripExplicitSchemeFromInputIfNeeded();
        RefreshProtocolButtonVisuals();
    }

    private void StripExplicitSchemeFromInputIfNeeded()
    {
        if (_inputField == null || string.IsNullOrWhiteSpace(_inputField.text)) return;

        string trimmed = _inputField.text.Trim();
        string stripped = null;
        if (trimmed.StartsWith("ws://", System.StringComparison.OrdinalIgnoreCase))
        {
            stripped = trimmed.Substring(5);
        }
        else if (trimmed.StartsWith("wss://", System.StringComparison.OrdinalIgnoreCase))
        {
            stripped = trimmed.Substring(6);
        }
        else if (trimmed.StartsWith("udp://", System.StringComparison.OrdinalIgnoreCase))
        {
            stripped = trimmed.Substring(6);
        }

        if (stripped != null)
        {
            _inputField.SetTextWithoutNotify(stripped);
            UpdateCounter(stripped);
        }
    }

    private void RefreshProtocolButtonVisuals()
    {
        ApplyProtocolButtonStyle(_protocolAutoButton, _selectedProtocolMode == DirectConnectionProtocolMode.Auto);
        ApplyProtocolButtonStyle(_protocolUdpButton, _selectedProtocolMode == DirectConnectionProtocolMode.Udp);
        ApplyProtocolButtonStyle(_protocolTcpButton, _selectedProtocolMode == DirectConnectionProtocolMode.Tcp);
    }

    private static void ApplyProtocolButtonStyle(Button button, bool selected)
    {
        if (button == null) return;

        if (button.targetGraphic is Image bg)
        {
            bg.color = selected ? ProtocolSelectedBgColor : ProtocolUnselectedBgColor;
        }

        var label = button.GetComponentInChildren<Text>(true);
        if (label != null)
        {
            label.color = selected ? ProtocolSelectedTextColor : ProtocolUnselectedTextColor;
        }
    }

    private void UpdateCounter(string value)
    {
        if (_counterText == null) return;
        int len = string.IsNullOrEmpty(value) ? 0 : value.Length;
        _counterText.text = $"{len} / {_maxLength}";
    }

    private void ConfirmInput()
    {
        string text = _inputField != null ? TrimToMaxLength(_inputField.text) : string.Empty;
        CloseDialog(confirmed: true, text);
    }

    private void CancelInput()
    {
        string text = _inputField != null ? _inputField.text : string.Empty;
        CloseDialog(confirmed: false, text);
    }

    private void CloseDialog(bool confirmed, string resultText)
    {
        CloseModalWithResultAsync(
            (confirmed, resultText ?? string.Empty),
            onBeforeHide: () => _inputField?.DeactivateInputField()).Forget();
    }

    private string TrimToMaxLength(string value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        return value.Length <= _maxLength ? value : value.Substring(0, _maxLength);
    }
}
